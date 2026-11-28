# VL.Skia.CrossPlatform

GPU-accelerated Skia windows and off-screen rendering for [vvvv gamma](https://visualprogramming.net) on Windows,
macOS and Linux, in the editor and in exported apps. Two nodes in category Graphics.Skia, next to VL.Skia's own:

- **Renderer (Cross-Platform)**: shows a Layer in a native window.
- **Renderer (OffScreen Cross-Platform)**: draws a Layer into an image on the GPU.

Patches that use them export as console apps for `win-x64`, `osx-arm64`, `linux-x64` and `linux-arm64` (linux-arm64
not tested on hardware yet).

## Supported systems

| System | Window | Graphics |
|---|---|---|
| Windows 10 1703 or later | Win32 (no WinForms), per-monitor DPI aware | ANGLE on Direct3D 11: VL.Skia's own render context of the app |
| macOS (tested on Apple Silicon) | AppKit | Metal |
| Linux | SDL 3: X11, Wayland, or KMS/DRM without a desktop | OpenGL ES 3 through EGL (desktop OpenGL 3.3 if there is no GLES) |

Tested so far: Windows 11 (over Remote Desktop; not yet on a local display), macOS on an M1, Linux x64 in WSLg only.
linux-arm64 and KMS/DRM without a desktop: built, not tested.

All windows and off-screen renderers of an app share one GPU context, so images go between them without a copy.

## Renderer (Cross-Platform)

| Pin | | |
|---|---|---|
| Bounds (Create) | in | Initial client bounds in DIP from the top left of the primary screen. Empty: 600 x 400, centered |
| Input | in | The Layer |
| Title | in | Window title |
| Color, Clear | in | Clear color and whether to clear, as in VL.Skia's Renderer |
| Space | in | Normalized (default), DIP, DIPTopLeft, PixelTopLeft, as in VL.Skia's Renderer |
| Show Cursor, VSync, Enabled | in | As in VL.Skia's Renderer. With Enabled off the window keeps its last image and still delivers input |
| Enable Keyboard Shortcuts | in | F11 or Alt+Enter toggle full screen. On macOS Ctrl+Cmd+F (the View menu) works also with this off |
| Background FPS (optional) | in | Frame rate of the whole app while it is in the background (no window of it focused, or the window minimized or covered). -1: as in the foreground |
| Log To Console (optional) | in | Log messages also go to stdout, for exported apps. They always go to vvvv's log |
| Is Open | out | False once the user closed the window |
| Render Time | out | Time to draw the layer, send it to the GPU and present the frame, in µs |
| Window | out | The window: Title, Client Bounds, Set Client Bounds, Full Screen, Show, Close, Scaling, Size In Pixels |
| Mouse, Keyboard | out | VL's Mouse and Keyboard devices of the window |
| Client Bounds | out | Client area in DIP |
| Info | out | OS, windowing, graphics and GPU, sizes, scale, color format, VSync, refresh rate, Skia version. ToString gives a readable summary |

Behaviour:

- Mouse, wheel, keyboard, text and touch go into the layer as notifications, as with VL.Skia's Renderer, so cameras
  and Skia3D work as usual. ImGui works on Windows; on macOS and Linux VL.ImGui ships no native cimgui, so an export
  needs libcimgui next to the app (a natives package is in preparation); ImGui on Linux is not tested yet. Keys are VL
  Keys. On macOS Command counts as Control, so Ctrl shortcuts of Windows
  patches work with Cmd. Trackpad scrolling is precise; trackpad pinch and rotate arrive as gesture notifications.
- Every touch contact gets its TouchUp, also when the system cancels it or the window loses focus, hides or closes.
  As with VL.Skia's Renderer, the first finger also moves and clicks the mouse (Windows, Linux). Touch on Windows and
  Linux is implemented but not yet tested on a touch screen.
- Closing the window hides it and Is Open goes false; the patch decides what happens. An exported app stays alive while
  a window is open and ends when the last one closes.
- HiDPI: the window draws at full resolution and the layer gets the screen's scale; moving to another screen is
  picked up (tested on macOS; on Windows not yet tested across screens).
- With VSync on and MainLoop's Max FPS at about the display rate, the renderer keeps the mainloop's timer in step with
  the display (phase lock), so frames are neither doubled nor waited for: measured on macOS (M1); on Windows not yet
  measured on a local display; on Linux catch-up only, without the phase lock. With Max FPS 0 the display paces the
  mainloop.
- Frames keep running while a window is moved or resized (Windows, macOS).
- No managed allocations per frame.

## Renderer (OffScreen Cross-Platform)

Input, Width, Height, Color, Clear, Space, Mouse, Keyboard, Enabled, Readback (optional) → Result, Raster Image,
Render Time, Backend. The pins of VL.Skia's Renderer (OffScreen), plus Readback.

- Result is a GPU image. Drawing it in a renderer of the app copies nothing. It stays valid for two frames, so a layer
  may draw the previous Result (feedback).
- Pass the window's Mouse and Keyboard to the Mouse and Keyboard inputs (through a FrameDelay) so the layer gets input.
  Positions are window pixels, so this fits when Result is drawn 1:1 at the window's top left.
- Without a GPU it draws on the CPU.

**Readback** (optional pin, default Off) gives a CPU copy in Raster Image, for saving images, encoding video,
streaming or reading pixels. While Result stays on the GPU it is not needed and costs nothing.

- Off: no Raster Image.
- Sync: a copy of this frame; the CPU waits for the GPU every frame.
- Async: the newest frame the GPU has finished, usually one or two frames old; nothing waits.

## Use in vvvv

Add this repository as a source package (a NuGet package will follow) and use the nodes like VL.Skia's
Renderer and Renderer (OffScreen). The help patch `help/HowTo_Skia3D.vl` shows a Skia3D scene with Camera (Orbit)
(drag to orbit, wheel to zoom, R + click to reset).

## Export

Export as a **Console application** for the target system (vvvv's "Window application" is WinForms and Windows
only), framework-dependent, so the target needs the .NET 10 runtime:

- **Windows** (`win-x64`): ANGLE comes with VL.Core.Skia.
- **macOS** (`osx-arm64`): run the app from its folder. When copying from Windows, keep the executable bit
  (for example a zip made on the Mac side, or `chmod +x` after copying).
- **Linux** (`linux-x64`, `linux-arm64`): the export gets libSkiaSharp.so and the package's libSDL3.so (glibc 2.28 or
  newer: Debian 10, Ubuntu 20.04, Raspberry Pi OS bullseye and later). Run `./AppName`, after `chmod +x` when copied from Windows.

VL.Skia nodes that touch WinForms types fail on macOS and Linux unless the export carries a stand-in
System.Windows.Forms.dll; `tools/export/FromSource.targets` adds it (see [docs/development.md](docs/development.md)).

### Linux in WSL2 (WSLg)

- Set `GALLIUM_DRIVER=d3d12` for the GPU, otherwise Mesa draws on the CPU. Info names the GPU; "llvmpipe" means
  software.
- `SDL_VIDEO_DRIVER=wayland` draws at full HiDPI resolution; X11 (SDL's default there) draws at scale 1.
- EGL warnings about DRI3 or the driver name at start are harmless in WSL.
- Frame timing in WSLg is not representative.

## Limitations

- macOS: text input is per key; dead keys and input methods (accents via Option, CJK) do not compose.
- Linux: VSync without the phase lock to the display (EGL gives no presentation times).
- Renderer (OffScreen Cross-Platform): mouse positions are not mapped onto a scaled or moved Result.
- Not yet: Always On Top, custom title bar, VL Commands, bounds pinned to the document.

## License

MIT, see [LICENSE](LICENSE). The package ships SDL 3 for Linux (zlib license), see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Development, tests and debug switches: [docs/development.md](docs/development.md). Status and open work:
[docs/plan.md](docs/plan.md).
