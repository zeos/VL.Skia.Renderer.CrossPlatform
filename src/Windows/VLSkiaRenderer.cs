using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.InteropServices;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Core;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;
using VL.Lib.Reactive;

namespace VL.Skia.CrossPlatform.Windows;

/// <summary>
/// Renderer (Cross-Platform) on Windows with VL_SKIA_WINDOWS=vlskia (default in the vvvv editor for now): VL.Skia's own renderer window (Graphics.Skia.SkiaRendererNode, the WinForms
/// + ANGLE window behind VL.Skia's Renderer node), so a patch shows the same in the vvvv editor on Windows as in a macOS
/// export. VL.Skia's Windows assembly is not referenced at compile time (this package is plain net10.0, for the macOS
/// exports): the node type is found at run time and its members are bound once to compiled delegates, so a frame
/// calls them without reflection and without allocations. Clear, Color and Space are a layer in front of the input,
/// as VL.Skia's Renderer patch does them on top of SkiaRendererNode.
/// </summary>
internal sealed class VLSkiaRenderer : IDisposable
{
    delegate void UpdateFn(object node, ILayer? input, string title, bool showCursor, bool vSync, bool enableKeyboardShortcuts, bool enabled, out float renderTime);

    sealed class Api
    {
        public required ConstructorInfo Constructor;
        public required UpdateFn Update;
        public required Func<object, object> Form;
        public required Func<object, System.Drawing.RectangleF> ClientBounds;
        public required Func<object, Mouse> Mouse;
        public required Func<object, Keyboard> Keyboard;
        public required Func<object, bool> Visible;
        public required Func<object, System.Drawing.Size> ClientSize;
        public required Func<object, int> DeviceDpi;
    }

    static Api? s_api;

    readonly object _node;
    readonly object _form;
    readonly Api _api;
    readonly ClearLayer _clearLayer = new();
    readonly IChannel<bool> _showPerfMeter = Channel.Create(false), _alwaysOnTop = Channel.Create(false), _extendIntoTitleBar = Channel.Create(false);
    RendererInfo _info = RendererInfo.None;
    readonly bool _pump;

    [StructLayout(LayoutKind.Sequential)]
    struct MSG { public IntPtr hwnd; public uint message; public UIntPtr wParam; public IntPtr lParam; public uint time; public int x, y; }
    [DllImport("user32.dll")] static extern bool PeekMessageW(out MSG msg, IntPtr hWnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] static extern bool TranslateMessage(in MSG msg);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(in MSG msg);

    public VLSkiaRenderer(NodeContext nodeContext, RectangleF bounds)
    {
        _api = s_api ??= Bind();
        var rect = bounds.Width > 0 && bounds.Height > 0
            ? new System.Drawing.Rectangle((int)bounds.X, (int)bounds.Y, (int)bounds.Width, (int)bounds.Height)
            : System.Drawing.Rectangle.Empty;
        // (nodeContext, bounds, saveBounds, boundToDocument, dialogIfDocumentChanged, showPerfMeter, alwaysOnTop, extendIntoTitleBar)
        _node = _api.Constructor.Invoke([nodeContext, rect, false, false, false, _showPerfMeter, _alwaysOnTop, _extendIntoTitleBar]);
        _form = _api.Form(_node);
        // The vvvv editor and a Windows (WinExe) export run a WinForms message loop; a console export does not, and the
        // window would hang ("Not Responding", no mouse): then this renderer pumps the thread's messages each frame
        _pump = SynchronizationContext.Current?.GetType().FullName != "System.Windows.Forms.WindowsFormsSynchronizationContext";
    }

    /// <summary>Whether this renderer pumps the Windows messages itself (console export).</summary>
    public bool PumpsMessages => _pump;

    static void PumpMessages()
    {
        while (PeekMessageW(out var msg, IntPtr.Zero, 0, 0, 1 /* PM_REMOVE */))
        {
            TranslateMessage(msg);
            DispatchMessageW(msg);
        }
    }

    public Mouse Mouse => _api.Mouse(_form);
    public Keyboard Keyboard => _api.Keyboard(_form);
    public RendererInfo Info => _info;

    public RectangleF ClientBounds
    {
        get
        {
            var r = _api.ClientBounds(_node);
            return new RectangleF(r.X, r.Y, r.Width, r.Height);
        }
    }

    public bool IsOpen => _api.Visible(_form);

    public void Update(ILayer? spacedInput, string title, Color4 color, bool clear, bool showCursor, bool vSync,
        bool enableKeyboardShortcuts, bool enabled, out bool isOpen, out float renderTime)
    {
        if (_pump)
            PumpMessages();
        _clearLayer.Input = spacedInput;
        _clearLayer.Color = new SKColor(ToByte(color.R), ToByte(color.G), ToByte(color.B), ToByte(color.A));
        _clearLayer.Clear = clear;
        _api.Update(_node, _clearLayer, title ?? "", showCursor, vSync, enableKeyboardShortcuts, enabled, out renderTime);
        isOpen = _api.Visible(_form);
        UpdateInfo(vSync);
    }

    // A new RendererInfo only when something it shows changed
    void UpdateInfo(bool vSync)
    {
        var size = _api.ClientSize(_form);
        var scale = _api.DeviceDpi(_form) / 96f;
        var pixels = new Int2(size.Width, size.Height);
        var i = _info;
        if (!ReferenceEquals(i, RendererInfo.None) && i.SizeInPixels == pixels && i.Scaling == scale && i.VSync == vSync)
            return;
        _info = new RendererInfo(RendererInfo.OperatingSystemName(), "WinForms", "ANGLE (Direct3D 11), VL.Skia's renderer", "",
            pixels, new Vector2(pixels.X / scale, pixels.Y / scale), scale, "RGBA 8 bit", "sRGB", vSync, 0, RendererInfo.SkiaVersions());
    }

    static byte ToByte(float v) => (byte)Math.Clamp(MathF.Round(v * 255f), 0f, 255f);

    public void Dispose() => (_node as IDisposable)?.Dispose();

    static Api Bind()
    {
        var nodeType = Type.GetType("Graphics.Skia.SkiaRendererNode, VL.Skia", throwOnError: false)
            ?? AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("Graphics.Skia.SkiaRendererNode", false)).FirstOrDefault(t => t != null)
            ?? throw new InvalidOperationException("VL.Skia's Graphics.Skia.SkiaRendererNode was not found (VL.Skia for Windows not loaded)");
        var constructor = nodeType.GetConstructors().Single(c => c.GetParameters().Length == 8);

        var update = nodeType.GetMethod("Update")!;
        var node = Expression.Parameter(typeof(object), "node");
        var input = Expression.Parameter(typeof(ILayer), "input");
        var title = Expression.Parameter(typeof(string), "title");
        var showCursor = Expression.Parameter(typeof(bool), "showCursor");
        var vSync = Expression.Parameter(typeof(bool), "vSync");
        var shortcuts = Expression.Parameter(typeof(bool), "enableKeyboardShortcuts");
        var enabled = Expression.Parameter(typeof(bool), "enabled");
        var renderTime = Expression.Parameter(typeof(float).MakeByRefType(), "renderTime");
        // Update(ILayer input, string title, bool showCursor, bool vSync, ICommandList commands, bool enableKeyboardShortcuts, bool enabled, out float renderTime)
        var ps = update.GetParameters();
        var call = Expression.Call(Expression.Convert(node, nodeType), update,
            input, title, showCursor, vSync, Expression.Constant(null, ps[4].ParameterType), shortcuts, enabled, renderTime);
        var updateFn = Expression.Lambda<UpdateFn>(call, node, input, title, showCursor, vSync, shortcuts, enabled, renderTime).Compile();

        var formProperty = nodeType.GetProperty("Form")!;
        var formType = formProperty.PropertyType;
        return new Api
        {
            Constructor = constructor,
            Update = updateFn,
            Form = Getter<object>(nodeType, formProperty),
            ClientBounds = Getter<System.Drawing.RectangleF>(nodeType, nodeType.GetProperty("ClientBounds")!),
            Mouse = Getter<Mouse>(formType, formType.GetProperty("Mouse")!),
            Keyboard = Getter<Keyboard>(formType, formType.GetProperty("Keyboard")!),
            Visible = Getter<bool>(formType, formType.GetProperty("Visible")!),
            ClientSize = Getter<System.Drawing.Size>(formType, formType.GetProperty("ClientSize")!),
            DeviceDpi = Getter<int>(formType, formType.GetProperty("DeviceDpi")!),
        };
    }

    static Func<object, T> Getter<T>(Type owner, PropertyInfo property)
    {
        var o = Expression.Parameter(typeof(object), "o");
        Expression body = Expression.Property(Expression.Convert(o, owner), property);
        if (body.Type != typeof(T))
            body = Expression.Convert(body, typeof(T));
        return Expression.Lambda<Func<object, T>>(body, o).Compile();
    }

    /// <summary>Clear and Color of the renderer, in front of the spaced input (VL.Skia's Renderer patch does the same).</summary>
    sealed class ClearLayer : ILayer
    {
        public ILayer? Input;
        public SKColor Color;
        public bool Clear;

        public void Render(CallerInfo caller)
        {
            if (Clear)
                caller.Canvas.Clear(Color);
            Input?.Render(caller);
        }

        public bool Notify(INotification notification, CallerInfo caller) => Input?.Notify(notification, caller) ?? false;

        public RectangleF? Bounds => Input?.Bounds;
    }
}
