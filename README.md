# VL.Skia.CrossPlatform

Native, GPU-accelerated Skia windows for [vvvv gamma](https://visualprogramming.net) on macOS and Linux: the
node **Renderer (Cross-Platform)** in category Graphics.Skia shows a Layer in a native window, in the editor's patches
and in exported console apps. Spec: [docs/plan.md](docs/plan.md); what it has to match in VL.Skia:
[docs/vl-skia-survey.md](docs/vl-skia-survey.md). The spike that proved the approach is in [docs/spike/](docs/spike/README.md).

Status: milestone 1 (plan steps 1–4, macOS) works in a test host on Apple Silicon; not yet tried inside a vvvv export.

## Renderer (Cross-Platform)

| Pin | | |
|---|---|---|
| Bounds (Create) | in | Initial client bounds in DIP from the top left of the primary screen. Empty: 600×400, centered |
| Input | in | The Layer |
| Title | in | Window title, default "Skia" |
| Color, Clear | in | Clear color (default black) and whether to clear, as VL.Skia's Renderer |
| Space | in | Normalized (default), DIP, DIPTopLeft, PixelTopLeft, as VL.Skia's Renderer (WithinCommonSpace) |
| Show Cursor, VSync, Enabled | in | As VL.Skia's Renderer |
| Enable Keyboard Shortcuts | in | F11 or Alt+Enter toggle full screen (Ctrl+Cmd+F and the green button always do) |
| Background FPS (optional) | in | Frame rate of the whole app while it is in the background (app inactive, or the window minimized or covered), as vvvv beta's MainLoop had it. -1 (default): as in the foreground, i.e. MainLoop's Max FPS |
| Window | out | The window object (SkiaWindow: Title, Client Bounds, SetClientBounds, Full Screen, Show, Close, Scaling, Size In Pixels, Is Focused, Notifications) |
| Mouse, Keyboard | out | VL's Mouse and Keyboard devices of the window |
| Client Bounds | out | Client area in DIP |
| Is Open | out | False once the user closed the window |
| Log To Console (optional) | in | Log messages (Information and above) also go to stdout as "VL.Skia.CrossPlatform <level>: ..." lines, for exported apps; they always go to vvvv's log. Default on |
| Render Time | out | µs to draw and submit the frame |
| Info | out | RendererInfo: OS, windowing (AppKit), graphics (Metal) and GPU, drawable pixels, window size, scale, color format, VSync, display refresh rate, Skia version. A new object only when something changes; ToString is a readable summary |

Behaviour, as on Windows:

- Notifications (MouseDown/Up/Move/Wheel/HorizontalWheel, injected MouseClick, KeyDown/Up, KeyPress, Got/LostFocus,
  client area) go into the layer's Notify, in pixels of the client area, sender = the window (IProjectionSpace,
  IWorldSpace2d). So Camera (Orbit), Skia3D orbiting and ImGui get input as with VL.Skia's Renderer.
- Keys are VL Keys (Windows virtual keys). Letters follow the keyboard layout, everything else the key position.
  **Command counts as Control** (modifier and key code), so Ctrl shortcuts of Windows patches work with Cmd on a Mac;
  the physical Control key is Control too. Option is Alt.
- Trackpad and Magic Mouse scrolling is precise: 12 wheel units per point (one line of 10 points = one notch of 120),
  fractions carry over, a new gesture starts from zero; the user's scroll direction setting is respected; momentum
  scrolling arrives as wheel events too. Horizontal scrolling as MouseHorizontalWheel (positive = right).
- Closing the window hides it; Is Open goes false. An exported console app stays alive while a window is open and ends
  when the last one is closed. Cmd+Q closes all windows (the patch's Dispose runs as usual) instead of exit().
- Retina: the drawable is in pixels (2× on Retina), the layer gets Scaling = backingScaleFactor; scale changes (moving
  to another screen) are picked up each frame.
- One GPU context per app (Metal device, queue, GRContext), shared by all windows. One AppKit event pump for all
  windows, called from each renderer's Update on the main thread (vvvv's console export runs the mainloop there).
  It never waits for events.
- VSync: CAMetalLayer displaySyncEnabled. Two cases:
  - The mainloop's timer paces the frames (MainLoop Max FPS 60, the default, or 30 on a 60 Hz display): a frame never
    waits for a drawable. VL's timer schedules each tick an interval after the one before *fired*, so late ticks used
    to add up (59.8 fps on average) and beat against the display: a frame shown twice every few seconds, ticks blocked
    up to 16 ms in nextDrawable, 50–85 ms from Update to the screen. Now the renderer keeps the timer on an ideal
    schedule (a late tick is followed by a shorter interval, through the frame clock's DesiredTimeDifference; the
    patch's value comes back when the window closes) and locks its phase to the display (Update half a period after a
    vsync). When two frames still wait for the display (the compositor showed one late) the next one is skipped
    instead of waiting. Result: 25–30 ms to the screen, no waiting.
  - Max FPS 0 (or above the refresh rate): a frame waits for a free drawable when three are queued (as a swap chain),
    which paces the mainloop to the display, like VL.Skia on Windows.

  Occluded or minimized windows are not drawn (nextDrawable would wait for them).
- While the user resizes a window, AppKit runs its own loop and the mainloop stands still (as during a WinForms resize
  on Windows); the window then draws the last layer at each new size.
- No managed allocations per frame in the renderer itself (measured: 0 bytes/frame with an empty layer): drawable
  surfaces, render targets and CallerInfos are cached per drawable texture.
- On Windows the node opens its own Win32 window (no WinForms; per-monitor DPI aware) and draws with Skia on the app's
  VL.Skia render context (ANGLE on Direct3D 11, the one VL.Skia's renderers use: no second ANGLE, images go between
  them without a copy) through an EGL window surface. In a console export it pumps the window messages itself; while
  Windows moves or resizes the window or shows its system menu (DefWindowProc's modal loops) the frames keep running.
  Touch comes from WM_POINTER with the cancel rule below. `VL_SKIA_WINDOWS=vlskia` opens VL.Skia's own renderer window
  instead (WinForms + ANGLE, with Clear, Color and Space in front of the layer); without the variable that is still the
  default inside the vvvv editor (`VL_SKIA_WINDOWS=native` for ours there), console exports use ours.
- On Linux the node opens an SDL 3 window (X11, Wayland or KMS/DRM without a desktop) and draws with Skia on an
  OpenGL ES 3 context through EGL (desktop OpenGL 3.3 through EGL when a driver has no GLES), shared by all windows of
  the app. Info shows the GL renderer, so a software fallback (llvmpipe) is visible at once. Mouse, wheel, keys
  (letters and digits by layout, others by position), text and touch; every touch contact gets its TouchUp, also when
  the system cancels it, the window loses focus, hides or goes away. 0 bytes allocated per frame. libSDL3.so for
  linux-x64 and linux-arm64 ships in runtimes/ (`native/sdl3/build.sh`, glibc 2.27 and newer). Background FPS (the app
  is in the background when none of its windows has the focus, or the window is minimized or covered) and the timer
  catch-up as on the Mac; not yet the phase lock (EGL gives no presentation times).

### Linux in WSL2 (WSLg)

- Set `GALLIUM_DRIVER=d3d12` for the GPU, otherwise Mesa draws on the CPU. Check the Info line (or the "Window ...
  opened" log line): it should name the GPU ("... on D3D12 (NVIDIA ...)"), not "llvmpipe".
- `SDL_VIDEO_DRIVER=x11` or `SDL_VIDEO_DRIVER=wayland` picks the backend (SDL's default is X11 there). Under Wayland
  the window draws at full HiDPI resolution (1600 x 1200 px at scale 2 for an 800 x 600 window, display 60 Hz); X11
  draws at scale 1 (800 x 600 px, display 59.9 Hz).
- EGL warnings at start are harmless in WSL (there is no DRM device node): on X11 "libEGL warning: DRI3 error: Could
  not get DRI3 device", on Wayland "libEGL warning: failed to get driver name for fd -1" and "MESA-LOADER: failed to
  retrieve device information".
- Frame timing in WSLg is not representative (its own compositor, shown through RDP).

## Renderer (OffScreen Cross-Platform)

Draws a Layer into an image without a window: Layer, Width, Height, Color, Clear, Space, Mouse, Keyboard, Enabled →
Result, as VL.Skia's Renderer (OffScreen). On the GPU on macOS (Metal, on the GPU context the app's Renderer
(Cross-Platform) windows share) and on Windows (ANGLE on Direct3D 11, on VL.Skia's own render context of the app, the
one its Renderer and Renderer (OffScreen) use): Result is a GPU image, and drawing it in a renderer of the app copies
nothing. It stays valid until two frames later (a ring of two textures, so a layer may draw the previous Result:
feedback). A frame allocates nothing (VL.Skia's own Renderer (OffScreen) makes a new image per frame).

On Linux it draws with OpenGL ES on the GL context the app's windows share (the same ring, RGBA). Without a GPU it
draws on the CPU (`VL_SKIA_OFFSCREEN_CPU=1` forces that).

### Readback

Readback is an optional pin that defaults to Off. It is not needed as long as Result stays on the GPU, which is the
usual case: Result drawn in a renderer, used as an image or shader input in other layers, or fed back into the next
frame. With Readback off nothing is copied and it costs nothing.

It is needed when the pixels have to reach the CPU, for example to save images or image sequences, to encode video, to
stream (as VL.WebRenderer does) or to read pixels with Pipet or other analysis. Raster Image then holds a CPU copy.

- Off gives no Raster Image.
- Sync gives a copy of this frame, and the CPU waits for the GPU every frame.
- Async gives the newest frame the GPU has finished, usually one or two frames old, and nothing waits (Metal blits
  into a shared buffer, Windows reads into a pixel buffer with a fence).

VL.Skia's Renderer (OffScreen) has no such pin because VL.Skia reads its GPU images back implicitly whenever a node asks
for pixels, always synchronously and only on its own ANGLE render context. On macOS Result lives on this package's Metal
context, where that hidden readback cannot work, so the CPU copy has to come from the node itself. Async, a copy
without waiting, does not exist in VL.Skia, and it matters for video, for saving every frame and for analysis. On
Windows Result is on VL.Skia's own render context, so VL.Skia's nodes still read it back as usual and the pin is an
extra there.

Test scene (gradient, 400 circles, text), GPU time per frame:

| | 1920x1080 | 3840x2160 |
|---|---|---|
| Apple M1 (Metal) | 0.6–0.9 ms | 1.3–1.5 ms |
| RTX 4070 Ti SUPER (ANGLE, D3D11) | 0.3–0.5 ms | 1.3–1.6 ms (2.2 ms waiting for one frame) |
| RTX 4070 Ti SUPER (WSL2, Mesa D3D12, GLES) | 0.5–0.6 ms | 1.1–1.6 ms (WSL: not representative) |

Test host `--offscreen [PNG]` checks Result and the readbacks and measures it (on Windows without a window).

## Layout

```
VL.Skia.CrossPlatform.vl   the package document (references lib/net10.0/VL.Skia.CrossPlatform.dll)
help/                      HowTo_Skia3D.vl: a VL.Skia3d scene with Camera (Orbit) in Renderer (Cross-Platform)
tools/export/              FromSource.targets: exports of patches here build the node from src (no pack needed)
tools/winforms-standin/    stand-in System.Windows.Forms.dll for macOS/Linux exports (VL.Skia issue, as in VL.WebRenderer)
tools/MainThreadProbe/     VL's console export host with a probe: which thread the mainloop runs on (macOS, Linux)
tools/zip-mac.py           zips an export for the Mac with the executable bits kept (from Windows)
tools/frames.py            summary of a VL_SKIA_FRAME_LOG csv (fps, long frames, doubled frames, latency, GCs)
docs/spike/                the spike that proved the approach: findings and logs
src/                       VL.Skia.CrossPlatform.csproj -> lib/net10.0/VL.Skia.CrossPlatform.dll
  Common/                  platform independent
    RendererNode.cs        the node "Renderer (Cross-Platform)": pins, keep-alive, hands each frame to the platform renderer
    OffscreenRendererNode.cs  the node "Renderer (OffScreen Cross-Platform)"
    SkiaWindow.cs, RendererInfo.cs  the public window object and Info
    RendererPacing.cs      Background FPS (BackgroundPacer) and timer catch-up (TimerCatchUp) with optional phase lock
    FrameLog.cs            VL_SKIA_FRAME_LOG; Input/ (keys, text, touch cancel rule), Logging/, Offscreen/ (target base, raster)
  Gl/                      shared GL (Linux and the Windows ANGLE path): the off-screen ring GlTarget, the GLES calls
  Mac/                     MacRenderer (the frame), NSApplication + event pump, NSWindow + CAMetalLayer, Metal context,
                           Skia Metal, MetalTarget, ObjC runtime, AppKit coordinates
  Linux/                   LinuxRenderer (the frame), SDL 3 window and event pump, EGL/GLES context, LinuxGlTarget
  Windows/                 WindowsRenderer (the frame), Win32 window, message pump and modal loops, Win32 calls,
                           VLSkiaRenderer (VL.Skia's renderer window), AngleTarget (the GL ring on VL.Skia's context)
tests/                     xunit tests of the mapping, the input translator and the coordinates (dotnet test)
samples/TestHost/          the node under VL's own console export host, with a C# test layer
```

VL.Core, VL.Core.Skia (2026.8.0-0392) and SkiaSharp 2.88.8 are compile-only references (vvvv provides them);
SkiaSharp.NativeAssets.macOS and .Linux 2.88.8 are real dependencies so macOS and Linux exports get libSkiaSharp.

## Build and test on a Mac (.NET 10 SDK)

    dotnet build src
    dotnet test tests/VL.Skia.CrossPlatform.Tests
    dotnet run --project samples/TestHost -c Release

TestHost runs Program.Main of a vvvv console export (`VL.App.ConsoleHost.ConsoleAppHost`) with a C# patch that uses
Renderer (Cross-Platform) and a test layer: drag the square with the left mouse, rotate it with the right, scale it with
the wheel, type text; the last notifications are listed. Options:

| Option | |
|---|---|
| `--selftest` | posts synthetic AppKit mouse, key and scroll events and checks what the layer gets (exit code 1 on failure) |
| `--lifecycle` | SetClientBounds, full screen on and off, then the close button: the app must end by itself |
| `--modal simulated` | a deferred mouse-down runs a tracking loop like AppKit's live resize (2 s of synthetic drags, the window grows): frames must keep running (`resize`, `move`: the same on the real corner and title bar, but synthetic events do not start AppKit's resize or move) |
| `--offscreen [PNG]` | Renderer (OffScreen Cross-Platform): Result in the window, sync/async readback pixel checks, 0 allocations, GPU time at 1080p and 4K (Windows: the off-screen renderer alone, no window) |
| `--twowindows` | a second Renderer (Cross-Platform): one Metal GRContext for both, a click only in its own window, an off-screen image drawn in the second window, both at the display rate, pacing handed over when the first closes |
| `--deactivate N` | the app becomes inactive after N s (the window stays visible) |
| `--modal menu` | (Windows) opens the window's system menu: frames must keep running in DefWindowProc's menu loop at the patch's rate |
| `--empty` | draws nothing and logs the renderer's managed allocations per frame |
| `--screenshot PATH` | after 2 s: `screencapture` of the window (needs Screen Recording permission) and the drawable read back to `PATH-drawable.png` |
| `--space NAME`, `--bounds X,Y,W,H`, `--seconds N` | space, initial bounds, close after N seconds |

Set `VL_SKIA_DEBUG_EVENTS=1` to log every AppKit event the pump sees (stderr).

Frame timing: `VL_SKIA_FRAME_LOG=/path/frames.csv` writes per-frame timing of each window (mainloop interval, time in
Update, waiting for a drawable, drawing, presenting, when the display showed the frame, GC counts) when the window
closes, or after `VL_SKIA_FRAME_LOG_SECONDS` seconds. Works in exports too. On Linux "drawable" is making the GL
context current, "present" is SDL_GL_SwapWindow (where VSync waits) and there are no display times.
`python tools/frames.py frames.csv` summarizes a log. For comparisons: `VL_SKIA_CATCHUP=0` (no
timer catch-up), `VL_SKIA_PHASE=off` or a phase in ms after the vsync, `VL_SKIA_MAX_PENDING=N` (frames waiting for the
display before one is skipped, default 2).

Resizing or moving a window, or a menu open: AppKit runs its own loop until the mouse is released. The patch keeps
running meanwhile: a mouse-down reaches AppKit only after the frame, and while AppKit loops a run loop timer (common
modes) runs VL's waiting frames, each a whole frame, none nested. `VL_SKIA_MODAL_FRAMES=0`: the old behaviour (the
mainloop stands still, a resize redraws the last layer).

## Open

- Text input is per key (NSEvent characters): dead keys and input methods (accents via Option+e, CJK) do not compose
  yet; that needs NSTextInputClient.
- Trackpad gestures arrive as VL's GestureNotification, shaped after Windows' WM_GESTURE: pinch as GestureZoom (Arguments
  = finger distance, 1000 at the start, so the ratio of two values is the zoom), rotate as GestureRotate (Arguments as
  GID_ROTATE_ANGLE_TO_ARGUMENT of the angle since the start, counterclockwise positive), smart zoom (two-finger double
  tap) as GestureTwoFingerTap; each between a GestureBegin and a GestureEnd. Two-finger scrolling stays the mouse wheel.
- Cold start on macOS: Skia compiles a Metal pipeline the first time a primitive is drawn (60–300 ms each with an empty
  Metal cache, and Skia 2.88 gives up on one that takes over 300 ms: "Error compiling MSL shader ... Compilation took
  longer than 300 ms"). So the first window of an app draws typical primitives off-screen before it appears (shader
  warm-up, `VL_SKIA_WARMUP=0` turns it off): about 50 ms with a warm Metal cache, about 3–4 s once per machine with an
  empty one (Apple M1). First visible frame on the M1: 10–50 ms → 4–5 ms (warm cache), 840 ms → 40 ms (empty cache).
- Several screens for Bounds (a rectangle off all screens), Always On Top,
  Commands: later steps of the plan.

## Edit the help patch in vvvv (Windows)

    start.bat

builds `src`, makes `%LOCALAPPDATA%\VL.Skia.CrossPlatform\package-repository` (a junction to this repo) and starts the
latest vvvv gamma with `help\HowTo_Skia3D.vl` and that package repository (`start.bat nobuild other.vl` for another
patch). Close vvvv before building: it locks `lib
et10.0\VL.Skia.CrossPlatform.dll`. In the editor the node shows VL.Skia's renderer window unless vvvv runs with `VL_SKIA_WINDOWS=native`.

## Export a patch for macOS (from Windows)

Build `src` (Release), then point a package repository at this repo and export with vvvvc (vvvv 0392):

    vvvvc.exe <dir>\HowTo_Skia3D.vl --package-repositories <folder with a junction VL.Skia.CrossPlatform -> this repo>
              --rid osx-arm64 --output-type Exe --self-contained false --output-directory artifacts\export\osx-arm64

with a `HowTo_Skia3D.targets` next to the patch that imports `tools/export/FromSource.targets` (as `help/` has). Zip with
`python tools/zip-mac.py <app folder> <zip> <AppName>` so the executable bits survive, unzip on the Mac and run
`./HowTo_Skia3D` in the folder (framework-dependent: needs the .NET 10 runtime).

For Linux the same with `--rid linux-x64` (or `linux-arm64`): the export gets libSkiaSharp.so (SkiaSharp.NativeAssets.Linux)
and the package's libSDL3.so next to the app; run `./HowTo_Skia3D` (`chmod +x` after copying from Windows; needs the
.NET 10 runtime). Tested in WSLg (Ubuntu 24.04): in WSL set `GALLIUM_DRIVER=d3d12`, or Mesa draws on the CPU
(the Info line names the GPU, "llvmpipe" means software).

For Windows `--rid win-x64` (console: `--output-type Exe`): the node opens its own Win32 window in the export; ANGLE
comes with VL.Core.Skia.

## License

MIT, see [LICENSE](LICENSE). The package ships SDL 3 for Linux (zlib license), see [THIRD-PARTY-NOTICES](THIRD-PARTY-NOTICES.md).
