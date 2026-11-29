using System.Runtime.CompilerServices;
using SkiaSharp;

namespace VL.Skia.Renderer.CrossPlatform.Offscreen;

/// <summary>Tokens of readbacks: unique in the process, never 0.</summary>
internal static class ReadTokens
{
    static long s_last;
    public static long Next() => Interlocked.Increment(ref s_last);
}

/// <summary>Copies rows of 4-byte pixels between memory with different row pitches, swapping red and blue when
/// asked (RGBA from BGRA and back). No allocation.</summary>
internal static unsafe class PixelCopy
{
    public static bool IsSupported(SKColorType colorType) => colorType is SKColorType.Rgba8888 or SKColorType.Bgra8888;

    public static void CopyRows(byte* source, nint sourcePitch, byte* destination, nint destinationPitch, int width, int height, bool swapRedBlue)
    {
        var rowBytes = (nint)width * 4;
        if (!swapRedBlue)
        {
            if (sourcePitch == rowBytes && destinationPitch == rowBytes)
            {
                Buffer.MemoryCopy(source, destination, rowBytes * height, rowBytes * height);
                return;
            }
            for (int y = 0; y < height; y++)
                Buffer.MemoryCopy(source + y * sourcePitch, destination + y * destinationPitch, rowBytes, rowBytes);
            return;
        }
        for (int y = 0; y < height; y++)
        {
            var s = (uint*)(source + y * sourcePitch);
            var d = (uint*)(destination + y * destinationPitch);
            for (int x = 0; x < width; x++)
            {
                var p = s[x]; // little endian: byte 0 is the lowest
                d[x] = (p & 0xFF00FF00u) | ((p & 0x00FF0000u) >> 16) | ((p & 0x000000FFu) << 16);
            }
        }
    }
}

/// <summary>
/// A readback that a GPU copy fills and the readback thread (<see cref="ReadWorker"/>) completes: it waits for the
/// copy and copies the pixels into the caller's memory there, off the main thread. A target keeps a few of them and
/// reuses them: a frame allocates nothing. <see cref="State"/> is the only field both threads touch.
/// </summary>
internal abstract class WorkerReadSlot
{
    public const int Idle = 0, Queued = 1, Done = 2, Failed = 3;

    int _state;
    /// <summary>The token of the read in this slot (main thread).</summary>
    public long Token;
    /// <summary>The read failed whatever the copy says (its GPU context went meanwhile). Main thread.</summary>
    public bool Cancelled;
    /// <summary>Set by the main thread before queueing, read by the readback thread after.</summary>
    public IntPtr Destination;
    public int RowBytes, Width, Height;
    public SKColorType ColorType;
    /// <summary>Queued to free the readback thread's side, not to read (the slot is gone).</summary>
    public volatile bool Retired;

    public int State => Volatile.Read(ref _state);
    public void SetState(int state) => Volatile.Write(ref _state, state);

    readonly object _destinationLock = new();
    bool _abandoned;

    /// <summary>
    /// Readback thread: copies into <see cref="Destination"/> unless the slot was abandoned. The copy runs under a lock
    /// that <see cref="Abandon"/> takes too, so once Abandon returned nothing writes into the caller's memory any more.
    /// False: abandoned, nothing copied.
    /// </summary>
    public bool WriteDestination<TState>(TState state, Action<WorkerReadSlot, TState> copy)
    {
        lock (_destinationLock)
        {
            if (_abandoned)
                return false;
            copy(this, state);
            return true;
        }
    }

    /// <summary>Main thread, on dispose: no copy into <see cref="Destination"/> runs after this returns (one in
    /// progress is waited for; it takes milliseconds). The slot is not used again.</summary>
    public void Abandon()
    {
        lock (_destinationLock)
            _abandoned = true;
    }

    /// <summary>Whether <see cref="Abandon"/> was called (tests).</summary>
    internal bool IsAbandoned
    {
        get
        {
            lock (_destinationLock)
                return _abandoned;
        }
    }

    /// <summary>Readback thread: waits for the GPU copy and copies into <see cref="Destination"/>. False: no pixels.</summary>
    public abstract bool Complete();

    /// <summary>Readback thread: frees what the readback thread made for this slot (it is gone).</summary>
    public virtual void FreeWorkerSide() { }

    /// <summary>Main thread: where the read of <paramref name="token"/> stands; a finished one frees the slot.</summary>
    public static OffscreenReadStatus Poll(WorkerReadSlot[] slots, long token)
    {
        foreach (var slot in slots)
        {
            if (slot.Token != token || token == 0)
                continue;
            var state = slot.State;
            if (state == Queued)
                return OffscreenReadStatus.Pending;
            slot.Token = 0;
            slot.Destination = IntPtr.Zero;
            slot.SetState(Idle);
            return state == Done && !slot.Cancelled ? OffscreenReadStatus.Done : OffscreenReadStatus.Failed;
        }
        return OffscreenReadStatus.Failed;
    }

    /// <summary>A slot without a read in it, or null (all busy, or finished but not asked for yet).</summary>
    public static T? FindIdle<T>(T[] slots) where T : WorkerReadSlot
    {
        foreach (var slot in slots)
            if (slot.State == Idle && slot.Token == 0)
                return slot;
        return null;
    }
}

/// <summary>
/// The readback thread of the process: completes queued <see cref="WorkerReadSlot"/>s one after the other. A bounded
/// queue under a lock, no allocation per read. Background thread: it does not keep an app alive.
/// </summary>
internal static class ReadWorker
{
    static readonly object s_lock = new();
    static readonly Queue<WorkerReadSlot> s_queue = new(64);
    static Thread? s_thread;

    /// <summary>Reads completed on the readback thread so far, and the time spent there (Stopwatch ticks). Tests and measurements.</summary>
    public static long Reads, Ticks;

    public static void Enqueue(WorkerReadSlot slot)
    {
        lock (s_lock)
        {
            if (s_thread == null)
            {
                s_thread = new Thread(Run) { IsBackground = true, Name = "VL.Skia.Renderer.CrossPlatform readback" };
                s_thread.Start();
            }
            s_queue.Enqueue(slot);
            Monitor.Pulse(s_lock);
        }
    }

    static void Run()
    {
        while (true)
        {
            WorkerReadSlot slot;
            lock (s_lock)
            {
                while (s_queue.Count == 0)
                    Monitor.Wait(s_lock);
                slot = s_queue.Dequeue();
            }
            if (slot.Retired)
            {
                try { slot.FreeWorkerSide(); } catch (Exception) { }
                continue;
            }
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            bool ok;
            try
            {
                ok = slot.Complete();
            }
            catch (Exception)
            {
                ok = false;
            }
            Interlocked.Add(ref Ticks, System.Diagnostics.Stopwatch.GetTimestamp() - start);
            Interlocked.Increment(ref Reads);
            slot.SetState(ok ? WorkerReadSlot.Done : WorkerReadSlot.Failed);
        }
    }
}
