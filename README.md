# VL.Skia.Renderer.CrossPlatform

GPU-accelerated Skia windows and off-screen rendering for vvvv gamma on Windows, macOS and Linux, in the editor and in
exported apps.

<!-- Hero image: docs/images/hero.png (the patch and the same window on Windows, macOS and Linux) -->

## Getting started

- Needs vvvv gamma 8.0 (preview 0392 or later). An exported app needs the .NET 10 runtime.
- Install, for now as a source package:
  1. Clone https://github.com/zeos/VL.Skia.Renderer.CrossPlatform into a folder of its own, for example
     `C:\vvvv-packages\VL.Skia.Renderer.CrossPlatform`.
  2. Build it once: `dotnet build src -c Release`.
  3. Start vvvv with the parent folder as a package repository: `vvvv.exe --package-repositories "C:\vvvv-packages"`.
- Later from vvvv's Package Manager (not available yet): open it with Ctrl+F3, choose Browse Packs, find
  VL.Skia.Renderer.CrossPlatform and click Add. vvvv then references it in the active document.
- Help patches are in the Help Browser (F1), for example HowTo_Skia3D.

## Usage

- **Renderer (Cross-Platform)**: use it in place of VL.Skia's Renderer. Same Layer, input and Space handling, in a
  native window on every system.
- **Renderer (OffScreen Cross-Platform)**: use it in place of VL.Skia's Renderer (OffScreen). Result is a GPU image that
  every renderer of the app draws without a copy.

For libraries: `OffscreenSurface`, the same off-screen rendering from code, with readback into your own memory
without waiting (see [docs/development.md](docs/development.md)).

Pins that differ from VL.Skia:

| Node | Pin | |
|---|---|---|
| Renderer (Cross-Platform) | Title | Left at "Skia" (VL.Skia's default) or empty: "Skia.CrossPlatform (OS / accelerator / windowing)", e.g. "Skia.CrossPlatform (macOS / Metal / AppKit)", "(Linux / OpenGL ES / Wayland)", "(Windows / ANGLE D3D11 / Win32)"; a software GPU says so. Any other title as typed |
| | Window (out) | The window: Title, Client Bounds, Full Screen, Show, Close, Scaling, Size In Pixels |
| | Is Open (out) | False once the user closed the window. An export ends when its last window closes |
| | Info (out) | OS, GPU, sizes, scale, VSync, refresh rate, Skia version |
| | Background FPS (optional) | Frame rate of the app while none of its windows is in front. -1: as in front |
| | Log To Console (optional) | Log messages also go to stdout, for exported apps |
| | Save Bounds, Bound to Document, Dialog If Document Changed (Create, optional) | Editor only, as with VL.Skia's Renderer: a moved or resized window writes its bounds into the Bounds pin; closing the window closes the document (asking to save if changed). Nothing in an export |
| | Always On Top (Create, optional) | A channel, as with VL.Skia's Renderer: the window stays above other windows while it is on; Ctrl+T toggles it and writes it back (Wayland: not supported) |
| | Commands (optional) | VL Commands bound to keys, executed before the layer gets the key, as with VL.Skia's Renderer |
| | Enable Keyboard Shortcuts | F11 or Alt+Enter full screen, Ctrl+T Always On Top (macOS: Cmd+T), Ctrl+1 shows the patch (editor), and the editor's commands. On macOS Ctrl+Cmd+F (View menu) works also with this off |
| Renderer (OffScreen Cross-Platform) | Readback (optional) | Off (default); Sync: a CPU copy of this frame, waits for the GPU; Async: the newest finished frame, no waiting |
| | Raster Image (out) | The CPU copy, only with Readback on |
| | Backend (out) | What the image is drawn with: the GPU, or CPU |

- Pass the window's Mouse and Keyboard to the off-screen node (through a FrameDelay) so its layer gets input.
- Result and Raster Image stay valid for two frames, so a layer can draw the previous frame (feedback).
- On macOS Command works as Control, so Ctrl shortcuts of Windows patches work with Cmd.

## Exporting

Export as a **Console application** (vvvv's Window application is WinForms, Windows only), framework-dependent.

- **Windows** (`win-x64`): export and run.
- **macOS** (`osx-arm64`):
  1. Export and copy the folder to the Mac (a zip made on the Mac keeps the executable bit, or run `chmod +x AppName`).
  2. Run the app from its folder.
- **Linux** (`linux-x64`, `linux-arm64`):
  1. Export. The export brings libSkiaSharp.so and the package's libSDL3.so (glibc 2.28 or newer: Debian 10,
     Ubuntu 20.04, Raspberry Pi OS bullseye and later).
  2. Copy the folder, `chmod +x AppName`, run `./AppName`. Works on X11, Wayland, or without a desktop (KMS/DRM).
     With a Wayland display (`WAYLAND_DISPLAY` set) the window uses Wayland, and X11 if Wayland does not start;
     `SDL_VIDEO_DRIVER=x11` (or any other SDL driver) picks one.
  3. In WSL2 (WSLg): set `GALLIUM_DRIVER=d3d12` for the GPU (Info shows "llvmpipe" without it).
- While the package is used from source, a patch's `<Patch>.targets` imports `tools/export/FromSource.targets` (see
  [docs/development.md](docs/development.md)).

## Tested so far

- Windows 11, over Remote Desktop.
- macOS on Apple Silicon (M1).
- Linux x64 in WSLg.
- Built, not tested yet: linux-arm64, Linux without a desktop (KMS/DRM), touch screens.

## Limitations

- VL.ImGui ships no native cimgui for macOS and Linux: ImGui in exports there needs libcimgui next to the app
  (VL.ImGui.CrossPlatform). With VL.ImGui.CrossPlatform 1.90.0.1-alpha.2 or later in the patch, ImGui in both renderers
  gets a DIP-scaled system font instead of the small ProggyClean (its font swap, called by the renderers when loaded).
- macOS: text input is per key; dead keys and input methods (accents, CJK) do not compose.
- Linux: VSync without the phase lock to the display.
- Renderer (OffScreen Cross-Platform): mouse positions are not mapped onto a scaled or moved Result.
- macOS: Cmd+Q ends an exported app, also when something else keeps it alive (a web server); closing the window
  alone ends it only when nothing else does (as with VL.Skia on Windows).
- Not yet: custom title bar; VL.Skia's Ctrl+2 (screenshot) and F2 (perf meter).
- ImGui on macOS and Linux takes the primary display's scale (as VL.Skia on Windows): on a display with another
  scale it is drawn too large or too small.
- VL.Skia nodes that use WinForms types need a stand-in System.Windows.Forms.dll in macOS and Linux exports: the
  package adds one to every macOS and Linux export (also of plain Skia patches), unless the export has one already
  (e.g. from VL.WebRenderer). Off with `<VLSkiaRendererCrossPlatformWinFormsStandIn>false</VLSkiaRendererCrossPlatformWinFormsStandIn>`.

## Contributing

- Issues and pull requests in this repository.
- Questions and showcases: [forum.vvvv.org](https://forum.vvvv.org).
- Building, tests and debug switches: [docs/development.md](docs/development.md).

## License

MIT, see [LICENSE](LICENSE). The package ships SDL 3 for Linux (zlib license), see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
