# Development

## Use from source

Until the package is on NuGet, use it as a source package:

1. Clone https://github.com/zeos/VL.Skia.Renderer.CrossPlatform into a folder named `VL.Skia.Renderer.CrossPlatform`
   inside a folder of its own, for example `C:\vvvv-packages\VL.Skia.Renderer.CrossPlatform`.
2. Build it once: `dotnet build src -c Release`.
3. Start vvvv with the parent folder as a package repository: `vvvv.exe --package-repositories "C:\vvvv-packages"`.
   The help patches are then in the Help Browser (F1).

Exports of patches in this repository build the node from `src` (see "Exports from this repository" below). To export
a patch of your own this way, put a `<PatchName>.targets` next to it that imports this repository's
`build/FromSource.targets` (as `help/HowTo_Skia3D.targets` does); without it vvvv references the source package
without a version, which no feed can restore (NU1101).

## Layout

```
VL.Skia.Renderer.CrossPlatform.vl   the package document (references lib/net10.0/VL.Skia.Renderer.CrossPlatform.dll)
help/                      Demo_CrossPlatform.vl, HowTo_OffScreen.vl, HowTo_Skia3D.vl (+ .targets for exports from source)
src/                       VL.Skia.Renderer.CrossPlatform.csproj -> lib/net10.0/VL.Skia.Renderer.CrossPlatform.dll
  Common/                  platform independent: the two nodes, SkiaWindow, RendererInfo, RendererPacing
                           (Background FPS, timer catch-up, phase lock), FrameLog, Input/ (key mapping, input
                           translator with the touch cancel rule), Logging/, Offscreen/ (target base, CPU raster)
  Gl/                      shared GL for Linux and Windows: the off-screen ring GlTarget, the GLES calls
  Mac/                     MacRenderer (the frame), NSApplication and event pump, NSWindow + CAMetalLayer, Metal
                           context, Skia Metal interop, MetalTarget, AppKit modal loops, ObjC runtime
  Linux/                   LinuxRenderer, SDL 3 window and event pump, EGL/GLES context, LinuxGlTarget
  Windows/                 WindowsRenderer, Win32 window, message pump and modal loops, Win32 calls, AngleTarget
tests/VL.Skia.Renderer.CrossPlatform.Tests/   xunit tests (dotnet test)
tests/vvvv/                ImGui_Input.vl (input test patch), Two_Windows.vl (+ .targets): two windows in a console export
tests/TestHost/            the node under VL's console export host, with a C# test layer
native/sdl3/build.sh       builds libSDL3.so for linux-x64 and linux-arm64 into runtimes/
build/                     VL.Skia.Renderer.CrossPlatform.targets: what NuGet imports into every export (licenses, stand-in, SDL check)
build/FromSource.targets   exports of patches here build the node from src
build/winforms-standin/    stand-in System.Windows.Forms.dll for macOS/Linux exports (a VL.Skia issue)
build/find-vvvv.ps1        the newest installed vvvv gamma, for start.bat
tests/MainThreadProbe/     VL's console host with a probe: which thread the mainloop runs on
tests/frames.py            summary of a VL_SKIA_FRAME_LOG csv
tests/zip-mac.py           zips an export for the Mac with the executable bits kept
docs/                      development.md (this file), TODO.md (the VL.Skia parity checklist), images/ (README pictures, icon.svg and icon.png (512 px): the package icon)
```

VL.Core, VL.Core.Skia, SkiaSharp 2.88.8 and Microsoft.VisualStudio.Threading.Only are compile-only references (vvvv
and the export provide them).
The Skia4 package names Microsoft.VisualStudio.Threading.Only as a real dependency (0.1.17), since betty does not bring it.
SkiaSharp.NativeAssets.macOS and .Linux are real dependencies, so macOS and Linux exports get libSkiaSharp.

## Behaviour in detail

- Input goes into the layer as notifications, as with VL.Skia's Renderer. Keys are VL Keys; on macOS Command counts
  as Control. Trackpad scrolling is precise; trackpad pinch and rotate arrive as gesture notifications (macOS).
- Every touch contact gets its TouchUp, also when the system cancels it or the window loses focus, hides or closes.
  As with VL.Skia's Renderer, the first finger also moves and clicks the mouse (Windows, Linux).
- Closing the window hides it and Is Open goes false; the patch decides what happens. An export stays alive while a
  window is open and ends when the last one closes.
- HiDPI: the window draws at full resolution and the layer gets the screen's scale; a move to another screen is
  picked up.
- With VSync on and MainLoop's Max FPS at about the display rate, the renderer keeps the mainloop's timer in step with
  the display (phase lock), so frames are neither doubled nor waited for: measured on macOS (M1); on Windows the timings
  are to be remeasured; on Linux catch-up only. With Max FPS 0 the display paces the mainloop.
- Frames keep running while a window is moved or resized (Windows, macOS).
- A frame that cannot start (device removed, no window surface) is skipped, logged once and tried again next frame.
- No managed allocations per frame (TestHost `--empty`: 0 bytes per frame on macOS, 2026-11-29; before, the Ctrl+2
  screenshot's closure cost 48 bytes per frame on every system).
- Render Time: drawing the layer, sending it to the GPU and presenting, in µs.

## Build and test

    dotnet build src
    dotnet test tests/VL.Skia.Renderer.CrossPlatform.Tests
    dotnet run --project tests/TestHost -c Release -- [options]

The tests run on every system; platform tests return early elsewhere. On Windows they use hidden windows. On Linux
they use SDL's offscreen driver (`SDL_VIDEO_DRIVER=offscreen` for the test host without a display).

Edit the help patch in vvvv (Windows): close vvvv (it locks the DLL), then run `start.bat` (or
`start.bat nobuild other.vl`). It builds `src`, makes `%LOCALAPPDATA%\VL.Skia.Renderer.CrossPlatform\package-repository` (a
junction to this repo) and starts the latest vvvv gamma (or the vvvv.exe, or folder, in the `VVVV` environment
variable) with the patch and that package repository.

### Test host

TestHost runs Program.Main of a vvvv console export (`VL.App.ConsoleHost.ConsoleAppHost`) with a C# patch that uses
Renderer (Cross-Platform) and a test layer: drag the square with the left mouse, rotate with the right, scale with the
wheel, type text. An option this system's test patch does not have ends the host with exit code 2.

| Option | |
|---|---|
| `--seconds N` | close the window after N seconds |
| `--empty` | draw nothing and log the renderer's managed allocations per frame |
| `--offscreen [PNG]` | Renderer (OffScreen Cross-Platform): readback pixel checks, 0 allocations, GPU time at 1080p and 4K (Windows, Linux: headless) |
| `--screenshot PATH` | after 2 s, the drawable read back to PATH (macOS: to PATH-drawable.png, and `screencapture` of the window to PATH) |
| `--space NAME`, `--bounds X,Y,W,H`, `--maxfps N` | space, initial bounds, MainLoop's Max FPS |
| `--modal menu` | Windows: opens the system menu; frames must keep running in DefWindowProc's menu loop |
| `--selftest` | macOS: synthetic AppKit mouse, key and scroll events, checks what the layer gets; nothing autoreleased into the caller's pool |
| `--lifecycle` | macOS: bounds, full screen on and off, Cmd+H and unhide (the window stays open), Quit then opened again (stays open), close button; the app must end by itself |
| `--modal simulated` | macOS: a deferred mouse-down runs a tracking loop like a live resize; frames must keep running |
| `--twowindows` | macOS: a second window: shared GRContext, input per window (the mouse-up stays behind a deferred mouse-down), pacing handed over |
| `--deactivate N` | macOS: the app becomes inactive after N s; pacing must not change |
| `--fullscreen` | macOS: full screen from frame 30 until 3 s before `--seconds` ends (with VL_SKIA_FRAME_LOG: late frames in full screen) |
| `--shortcuts` | macOS: Cmd+2, Shift+Cmd+2 and F2 posted into the app's own queue; a PNG of the drawable's size on the pasteboard and in Pictures, the meter drawn (Metal, M1, 2026-11-29: passed) |
| `--modal resize\|move` | macOS: a synthetic drag on the window's corner or title bar; frames must keep running in AppKit's loop |
| `--title TEXT` | the Title pin ("Skia": the descriptive default title) |
| `--quit` | Windows, Linux: holds the app alive as a server would, then Quit at frame 60; the app must end |
| `--togglefullscreen N` | Windows, Linux: full screen on and off every N s |
| `--closeevent N` | Linux: after N s SDL gets a close request, as from the close button |
| `--slowexit N` | Windows, Linux: the patch takes N s to dispose |
| `--keepalive N` | Windows, Linux: something holds the app alive until N s after the window closed |

## Switches

| Variable | |
|---|---|
| `VL_SKIA_FRAME_LOG=path.csv` | per-frame timing of each window (interval, update, drawable, render, present, display time, GCs, and since 2026-11-29 the event pump and the pacing step), written when the window closes or after `VL_SKIA_FRAME_LOG_SECONDS`. `python tests/frames.py path.csv` summarizes it |
| `VL_SKIA_DEBUG_EVENTS=1` (Windows also: a file path) | macOS: every AppKit event the pump sees. Windows: keyboard, focus and activation messages as the loop takes them and as the window gets them |
| `VL_SKIA_CATCHUP=0` | no timer catch-up |
| `VL_SKIA_PHASE=off` or ms | no phase lock, or the phase in ms after the vsync (default half a period) |
| `VL_SKIA_MAX_PENDING=N` | macOS: frames waiting for the display before one is skipped (default 3, all the layer has) |
| `VL_SKIA_MODAL_FRAMES=0` | macOS: no frames during AppKit's resize and move loops |
| `VL_SKIA_RESIZE_TRANSACTION=0` | macOS: present as usual during a live resize |
| `VL_SKIA_WARMUP=0` | macOS: no shader warm-up when the first window opens |
| `VL_SKIA_OFFSCREEN_CPU=1` | Renderer (OffScreen Cross-Platform) draws on the CPU |
| `VL_SKIA_GL=es` | Linux: no fallback to desktop OpenGL |
| `VL_SKIA_DIP_SCALE=0` | macOS, Linux: leave VL's DIP factor at 1; Windows: leave a DPI-unaware process (console export) unaware (see ImGui scale below) |
| `VL_SKIA_IMGUI_FONTS=0` | no call into VL.ImGui.CrossPlatform's font swap (see ImGui font below) |
| `VL_SKIA_QUIT_TIMEOUT=s` | macOS export, Quit: seconds the clean shutdown may take before the process is ended (default 5, 0: never) |
| `VL_SKIA_READBACK_GL=1` | Windows: off-screen readback through GL on the main thread instead of the readback thread (for comparison) |

## Quit (macOS)

Cmd+Q (and Quit in the app menu or the Dock) closes the app's windows. In an export it also ends the app
(src/Common/AppQuit.cs): an exported app runs while anything holds its keep-alive (`AppHost.KeepAlive()`: our windows,
but also e.g. VL.WebRenderer's server), so closing the windows alone left such an app running. Quit sets the host's
keep-alive count (the private field `refCount` of VL.AppServices.AppHostBase) to 0, so the host's own loop ends after
the frame, disposes the patch (nodes, servers) and returns, as when the last window closes. A watchdog ends the
process after 5 s if that hangs (`VL_SKIA_QUIT_TIMEOUT`); without the field (another vvvv) only the watchdog quits.
In the editor only the windows close (vvvv keeps running). Windows and Linux are unchanged: the close button closes
the window, and the app ends when nothing else keeps it alive, as with VL.Skia's Renderer in an export. TestHost
`--quit` holds the app alive as a server would and quits at frame 60 (Windows and WSL: patch disposed, host ended,
exit 0, 2026-11-29).

## Window title

A Title pin left at VL.Skia's default "Skia" (or empty) shows "Skia.CrossPlatform (OS / accelerator / windowing)"
(src/Common/WindowTitle.cs): macOS "Metal / AppKit"; Windows "ANGLE D3D11 / Win32" ("ANGLE D3D11 software (WARP)" on
the Basic Render Driver); Linux the GL API ("OpenGL ES" or "OpenGL", "software (llvmpipe)" on Mesa's software
rasterizers) and SDL's video driver in use ("X11", also under XWayland, "Wayland", "KMS/DRM" where no title shows).
Made once per window (Windows: again once ANGLE's renderer string is known after the first frame), not per frame.
TestHost: `--title Skia` shows it. Seen 2026-11-29: Windows "Skia.CrossPlatform (Windows / ANGLE D3D11 / Win32)", WSLg
"Skia.CrossPlatform (Linux / OpenGL ES / X11)" and "... / Wayland)"; macOS not run yet.

## Off-screen API for libraries

`OffscreenSurface` (public, src/Common/OffscreenSurface.cs) is what Renderer (OffScreen Cross-Platform) is built on, for
code such as VL.WebRenderer's layer recording:

    using var s = OffscreenSurface.Create(appHost);            // CreateWithoutApp() for tests, CreateRaster() for the CPU
    using (s.MakeCurrent())
    {
        var canvas = s.Begin(width, height)!.Canvas;            // a ring of two surfaces per size
        layer.Render(...);
        var image = s.End();                                    // GPU image, valid two frames
        s.BeginRead(memory, rowBytes, SKColorType.Rgba8888, out var token);   // caller's memory, no waiting
    }
    // next frame
    switch (s.TryCompleteRead(token)) { case OffscreenReadStatus.Done: ... case Failed: ... case Pending: ... }

All surfaces of an app share its GPU context (Windows: VL.Skia's render context, so VL.Video and Stride images draw
into it and its images draw in VL.Skia's renderers). Colours: sRGB, on Windows linear sRGB when VL.Skia is set to it.
Readback, a few slots per surface (`MaxPendingReads`), no allocation per frame:

- Windows: a GL blit into a transfer texture (D3D11, shared with a keyed mutex, seen by ANGLE through an EGLImage); the
  readback thread opens it on a D3D11 device of its own on the same adapter, copies it to a staging texture, maps it
  and copies the rows. VL.Skia's device is never used off the main thread. Falls back to the GL readback when that
  cannot be set up.
- macOS: a Metal blit into a shared buffer; the readback thread waits for the command buffer and copies the rows.
- Linux (and the Windows fallback): glReadPixels into a pixel buffer with a fence; `TryCompleteRead` maps it once the
  fence signalled and copies on the main thread.
- CPU: copied at once.

A device loss makes reads in flight report Failed and `Current` -1 (the caller reads that frame another way).
Measured at 1080p, a read every frame (tests `A1080pReadback...`, RTX 4070 Ti SUPER, 2026-11-29): Windows main thread
+0.16 ms per frame (0.25 ms with drawing; VL.WebRenderer's own path 0.26 ms), the GL fallback +3.2 ms; WSL (Mesa on
D3D12) +0.59 ms; 0 bytes allocated on the main thread on both. macOS: not run yet.

## ImGui scale on macOS, Linux and in Windows console exports

VL.ImGui's Skia layer takes its font and UI scale and the size of its units from VL's DIP factor
(`VL.UI.Core.DIPHelpers.DIPFactor()`), not from the CallerInfo's Scaling. VL computes the factor once per process: on
Windows from the primary display's DPI, elsewhere 1. With Scaling 2 (Retina, Wayland at 200%) ImGui then lays out on
twice the window and draws twice as large. The package's `Initialization` (an AssemblyInitializer, before any node
exists) sets the factor on macOS and Linux to the scale the windows report: macOS the primary screen's backing scale
factor, Linux on Wayland the primary display's pixel density (what the windows get as Scaling) or its content
scale if larger, X11 and KMS/DRM 1 (no change). SDL starts there with the windows' own driver decision. WSLg reports
pixel density 2 and content scale 1 (2026-11-29): the content scale alone had left ImGui at 1 in windows of scale 2.
The log names the value and where it came from, e.g. "DIP factor 2 for VL.ImGui (SDL wayland, primary display:
pixel density 2, content scale 1)" or "DIP factor stays 1 for VL.ImGui (SDL x11: windows have a pixel density of 1)". It writes VL's private
static field `FDIPFactor` by reflection, only while VL has not computed it, and VL.ImGui's `ImGuiConversion` when that
is loaded already. A missing field (another vvvv version) is logged and ignored.

Windows keeps VL's own value, which is `Graphics.FromHwnd(0).DpiX / 96`. In a DPI-unaware process that is 1 on any
screen: a console export has no DPI setting (the editor calls SetHighDpiMode), while our windows run per-monitor aware
(thread DpiScope) at the real scale, so on a 200% screen ImGui came out half size (2026-11-30, win-x64 console export,
Remote Desktop at 200%: window scale 2, fonts at 18 px instead of 36). A probe in such a process: screen DC 96 DPI
unaware, 192 per-monitor aware. So `Initialization` makes a DPI-unaware process per-monitor aware (v2), as the editor
is, before VL computes the factor, and logs "Process made per-monitor DPI aware (v2) ...". VL.Skia's own windows in
such an export then also run at the real scale, as in the editor. An aware process (the editor, an export with its own
DPI setting) is left as it is. `VL_SKIA_DIP_SCALE=0` turns this off too.

A window on
a display whose scale differs from the primary's gets ImGui at the primary's scale, as with VL.Skia on Windows. The
proper fix is upstream: VL.ImGui.Skia using `caller.Scaling` (see Decisions and findings, Upstream).

## ImGui font on macOS and Linux

VL.ImGui finds fonts by family name through DirectWrite (Windows only); elsewhere it falls back to ImGui's built-in
ProggyClean at 13 px, not DIP-scaled. VL.ImGui.CrossPlatform (1.90.0.1-alpha.2 and later) has the fix,
`VL.ImGui.CrossPlatform.ImGuiFontSwap.Check(ILayer root)`: it finds VL.ImGui's layers in the tree and rebuilds a
fallback atlas from a system font at 16 x DIP px. Both renderers call it with their input layer after each rendered
frame (src/Common/ImGuiFontHook.cs), without a package dependency: the type is looked up by name in the loaded
assemblies (vvvv loads packages into load contexts of its own, and the package may load after the first frame), again
only after an assembly of that name was loaded and at most once a second, and bound once to an `Action<ILayer>` (only
`public static void Check(ILayer)` with this ILayer). Nothing happens while VL.ImGui.CrossPlatform is not loaded. A call
that throws is logged once and the hook stays off. When an assembly of that name is loaded but nothing binds (type
or method missing, another signature, or an ILayer from another load context) one warning says what was found, e.g.
"VL.ImGui.CrossPlatform 1.90.0.1 found, but ImGuiFontSwap.Check(ILayer) has a different signature (found: Void
Check(System.Object, System.Private.CoreLib 10.0.0.0, load context Default); expected: void Check(VL.Skia.ILayer,
VL.Skia ..., load context ...)); ImGui font swap off". No allocation per frame. `VL_SKIA_IMGUI_FONTS=0` turns it off.
Tests: ImGuiFontHookTests, against a stand-in assembly made at test time with the same name and signature.

## How it works

- **Main thread.** vvvv's console export runs the mainloop on the process main thread; the window node pumps the
  system's events from its Update without blocking. In the vvvv editor (Windows) WinForms runs the message loop.
- **Modal loops.** Moving or resizing a window runs the system's own loop (AppKit tracking, DefWindowProc). In a
  console export a frame is a message on VL's SingleThreadedSynchronizationContext: the event that starts such a loop
  goes to the system after the frame, and while the loop runs a timer (macOS run loop timer, Windows 1 ms waker
  thread) runs the waiting frames.
- **Windows keyboard in the editor.** WinForms hands keyboard messages of windows it does not know to
  IsDialogMessage. The window answers WM_GETDLGCODE with all keys, and a WH_GETMESSAGE hook hands WM_CHAR to it (the
  dialog code would swallow it).
- **Windows DPI.** Every Win32 or EGL call that sees sizes runs per-monitor DPI aware (v2) on the thread, since a
  console export is DPI unaware.
- **Pacing.** VL's timer schedules each tick an interval after the previous one fired, so late ticks add up and beat
  against the display. With VSync and Max FPS at about the refresh rate, RendererPacing corrects the timer's next
  interval through FrameClock.DesiredTimeDifference (the patch's value comes back when the window closes) and locks
  the Update's phase to the display's vblanks: CAMetalDrawable presentation times on macOS, DWM's composition timing
  on Windows, none on Linux. Only the oldest drawn window waits for VSync.
- **Touch cancel rule.** VL has no TouchCancel yet (vvvv/VL.StandardLibs#728). Every contact that went down gets its
  TouchUp on cancel, capture loss, focus loss, hide and dispose; held buttons and keys are released the same way.

## Decisions and findings

- **No GLFW.** AppKit through the ObjC runtime on macOS, SDL 3 on Linux (touch, KMS/DRM), Win32 on Windows, also in
  the editor (no VL.Skia renderer-window fallback).
- **One GPU context per app.** Metal on macOS, EGL + GL ES 3 on Linux (desktop OpenGL 3.3 where a driver has no GLES), and on Windows VL.Core.Skia's own render
  context (ANGLE on Direct3D 11, the one VL.Skia uses: Result goes between renderers without a copy).
- **Stock SkiaSharp 2.88.8** as vvvv ships it. The net6.0 SkiaSharp has no public Metal API, but libSkiaSharp has the
  native functions: `gr_direct_context_make_metal` and `gr_backendrendertarget_new_metal` are called directly and
  wrapped through SkiaSharp's internal constructors.
- **0 managed allocations per frame; GL only on the main thread.** Readback stays Off / Sync / Async.
- **Console exports only on macOS and Linux.** vvvv's export host is hard-coded: Console application →
  `VL.App.ConsoleHost.ConsoleAppHost`, Window application → WinForms (net10.0-windows only). ConsoleAppHost runs the
  mainloop on the thread that calls Main (a SingleThreadedSynchronizationContext), so patch Update runs on the process
  main thread where AppKit needs it; nothing else pumps the run loop, so the window node pumps events from its Update
  (checked with tests/MainThreadProbe, vvvv 0392). An export ends after the first frame unless something holds
  `AppHost.KeepAlive()`. VL's host replaces Console.Out with a writer that loses line breaks: logging writes to stdout
  directly.
- **Ctrl+S** does not save, as in VL.Skia's Renderer: the editor's command list has only the quad menu's shortcuts
  (Ctrl+Alt+S saves all); Save is in the active document's menu, which only the editor's own windows handle.
- **Ctrl+2, Shift+Ctrl+2 and F2** as VL.Skia's Renderer: Ctrl+2 copies the next frame to the clipboard as a PNG,
  Shift+Ctrl+2 saves it as a PNG in the Pictures folder (home without one), the same on every system and in exports.
  The frame is read back on the main thread, encoded on the thread pool and put on the clipboard at the next frame's
  tick on the main thread: macOS the general pasteboard ("public.png"), Windows "PNG" and CF_DIB, Linux SDL's
  clipboard ("image/png", X11 and Wayland; checked with xclip under Xvfb). vvvv's `IScreenshotService` is not used:
  it exists only in the Windows editor. F2 shows a performance meter of our own over the layer (VL.Skia draws its PerfMeter
  on the patch side, not reachable from a C# renderer).
- **Upstream.** VL.ImGui.Skia's ToSkiaLayer should take font atlas scale, ScaleAllSizes and ImGuiConversion from
  `caller.Scaling` per caller (DisplaySize = ViewportBounds / Scaling) instead of `DIPHelpers.DIPFactor()`; then the DIP
  factor workaround goes. vvvv is working on exporting VL.Skia on macOS/Linux (forum.vvvv.org/t/25316); when it lands,
  drop the WinForms stand-in.
- **Later, in other packages.** VL.WebRenderer's LayerToImage becomes a hidden alias of Renderer (OffScreen
  Cross-Platform) on OffscreenSurface. VL.Avalonia
  could draw straight into the renderer's GPU canvas on macOS and Linux (needs VL.Avalonia on net10.0 and HarfBuzzSharp
  natives in exports; Avalonia 11 matches SkiaSharp 2.88).
- **Measured** (2026-11-27): macOS M1 export at 60 Hz with the phase lock, mainloop interval 16.667 ms, about one frame
  per 7 s still shown a vsync late; Metal shader warm-up ~50 ms with a warm cache, 3–4 s once with an empty one.
  Windows (RTX 4070 Ti SUPER, over RDP) 60.09 fps, no frame over 23 ms. Off-screen GPU time M1 0.6–0.9 ms at 1080p,
  RTX 0.3–0.5 ms. WSLg 59.9 fps.

Open checks by hand: Dialog If Document Changed with Cancel (the window stays open) in the editor; Cmd+T / Always On
Top on the Mac; the macOS Metal readback thread of OffscreenSurface; macOS reads the screen's scale (NSScreen) before
NSApplication starts (DipScale), check that it is right on a Retina Mac; Ctrl+2 through ANGLE (Windows) and Metal
(macOS), which the automated tests do not cover (they open no windows). The user-facing open list is the README's TODO,
the detailed one [TODO.md](TODO.md).

## Exports from this repository

A `<Patch>.targets` next to the patch that imports `build/FromSource.targets` (as `help/` has) makes vvvvc
build the node from `src` instead of looking for a package, and adds the WinForms stand-in for macOS and Linux:

    vvvvc.exe help\HowTo_Skia3D.vl --package-repositories <folder with a junction VL.Skia.Renderer.CrossPlatform -> this repo>
              --rid osx-arm64 --output-type Exe --self-contained false --output-directory artifacts\export\osx-arm64

The same with `--rid win-x64`, `linux-x64` or `linux-arm64`. For the Mac, `python tests/zip-mac.py <app folder> <zip>
<AppName>` keeps the executable bits.

## NuGet package

    dotnet pack src -c Release -o artifacts\pack

makes `artifacts\pack\VL.Skia.Renderer.CrossPlatform.<version>.nupkg` (version in the csproj). Contents: the .vl document, README,
LICENSE, THIRD-PARTY-NOTICES at the root, `lib/net10.0` (dll and xml docs), `help/`, `runtimes/linux-*/native/libSDL3.so`,
`build/` and `buildTransitive/VL.Skia.Renderer.CrossPlatform.targets`, `winforms-standin/System.Windows.Forms.dll`. Not docs,
tests or native sources. Dependencies: SkiaSharp.NativeAssets.macOS and .Linux 2.88.8 only (vvvv brings
VL.Skia, as for vvvv's own packs). The build targets put the licenses into every export, the stand-in into macOS and
Linux exports, and stop a Linux export for a RID without libSDL3.so; `FromSource.targets` imports the same file. Not
published anywhere yet.

The packed README.md is made from the repository's README.md at pack time (target GenerateNuGetReadme in the csproj,
written to src/obj/nuget/README.md): images point to raw.githubusercontent.com, other relative links to github.com
(blob/main), the mermaid chart becomes one sentence and HTML comments are dropped, since nuget.org shows the README
without the repository around it. Edit only README.md. The links work once the repository is public.

The stand-in (a Reference, so it is copied and listed in `<App>.deps.json`) is decided in a target before
ResolveAssemblyReferences, after the package assets: it is left out when the export already has a
System.Windows.Forms, as a Reference, a package assembly (RuntimeCopyLocalItems) or a None/Content file copied to the
output (e.g. VL.WebRenderer's stand-in), so two packages never put two of them into one app (NETSDK1152), in whatever
order their targets are imported. `VLSkiaRendererCrossPlatformWinFormsStandIn` is `false` (off) or a path to another stand-in.
Checked with `dotnet publish` of a test app against the local package (2026-11-29, Mac): osx-arm64 and linux-x64 get
the stand-in and a deps.json entry, a second System.Windows.Forms.dll as a Reference or a copied file wins and ours is
left out (no error), `false` and win-x64 get none.

Help patches reference the package as vvvv's own packs do, `<NugetDependency Location="VL.Skia.Renderer.CrossPlatform"
Version="0.0.0" />`: vvvv resolves that to the package the help patch is in. Without a version vvvv 0439 reports "No
version was provided" and finds none of the nodes. A user's patch gets the installed version (vvvv writes it when the
package is added). vvvv 0439 installs packages into the global NuGet folder (`%USERPROFILE%\.nuget\packages`) and
precompiles them into `data\build\VL.Skia.Renderer.CrossPlatform`.

To try a package before publishing: put it into the global folder by restoring any project that references it with
`artifacts\pack` as a source, open `%USERPROFILE%\.nuget\packages\vl.skia.renderer.crossplatform\<version>\help\HowTo_Skia3D.vl`
in vvvv, and export a copy of it with the version set (vvvvc needs absolute paths for the patch and the output folder,
a relative patch path fails with UriFormatException). Delete that version folder afterwards.

## Linux in WSL2

Keep a clone on the Linux file system, sync from Windows and run there (git and pushes stay on Windows):

    rsync -a --delete --exclude bin --exclude obj --exclude .git --exclude artifacts --exclude lib --exclude runtimes \
      /mnt/c/<path to this repo>/ ~/VL.Skia.Renderer.CrossPlatform/
    export GALLIUM_DRIVER=d3d12
    cd ~/VL.Skia.Renderer.CrossPlatform && dotnet test tests/VL.Skia.Renderer.CrossPlatform.Tests

From Git Bash, call `wsl` with `MSYS_NO_PATHCONV=1`.

Video driver: with `WAYLAND_DISPLAY` set and no driver chosen (`SDL_VIDEO_DRIVER` as variable or hint, or the older
`SDL_VIDEODRIVER`), LinuxApplication asks SDL for "wayland,x11": Wayland, X11 if Wayland does not start. SDL 3 on its
own picks X11 on compositors without fifo-v1, WSLg among them, and X11 there runs at scale 1. Without a display
server SDL's own order stays (KMS/DRM). Info and the default title name the driver in use.

Full screen on Wayland: WSLg's libdecor leaves its title bar and shadow over a full-screen window, so LinuxWindow
makes the window borderless while it is full screen (also when the window manager made it so) and gives the
decoration back afterwards if it had one. Wayland only: on X11 (WSLg) a window made borderless before full screen
stayed without its title bar after it. `SDL_VIDEO_WAYLAND_ALLOW_LIBDECOR=0` is no way out: the window then has no
title bar and no close button at all. TestHost `--togglefullscreen 4 --seconds 20` checks it in WSLg (2026-11-29:
Wayland at scale 2, full screen clean, the bar back after each toggle; X11 unchanged). Rebuild SDL with `ZIG=<zig> bash native/sdl3/build.sh linux-x64`.
