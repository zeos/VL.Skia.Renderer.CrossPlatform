# VL.Skia.Renderer.CrossPlatform

[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
![Windows x64](https://img.shields.io/badge/Windows-x64-0078D6)
![macOS arm64](https://img.shields.io/badge/macOS-arm64-000000)
![Linux x64 | arm64](https://img.shields.io/badge/Linux-x64%20%7C%20arm64-FCC624)

Skia windows for vvvv gamma on Windows, macOS and Linux. The renderer you know from VL.Skia, in a native window on
every system, GPU-accelerated, in the editor and in exported apps. Made for patches that have to run on a Mac or a Linux
box as they run on Windows.

<!-- Hero: one demo patch on three systems. Save the screenshots as docs/images/hero-windows.png,
     hero-macos.png and hero-linux.png, then remove this comment's first and last line.
<table><tr>
<td align="center"><img src="docs/images/hero-windows.png" width="260" alt="Windows"><br><sub>Windows</sub></td>
<td align="center"><img src="docs/images/hero-macos.png" width="260" alt="macOS"><br><sub>macOS</sub></td>
<td align="center"><img src="docs/images/hero-linux.png" width="260" alt="Linux"><br><sub>Linux</sub></td>
</tr></table>
-->

**Contents:** [Features](#features) · [Nodes](#nodes) · [Install](#install) · [A short tour](#a-short-tour) · [Platforms](#platforms) ·
[How it works](#how-it-works) · [Limitations](#limitations) · [TODO](#todo) · [Contributing](#contributing) ·
[License](#license)

## Features

- A native, GPU-accelerated Skia window on Windows, macOS and Linux, in the editor and in exported apps.
- Direct3D 11 through ANGLE on Windows, Metal on macOS, OpenGL ES through EGL on Linux (X11, Wayland, KMS/DRM).
- Your layers, mouse and keyboard work as with VL.Skia's renderer, and touch on Windows and Linux.
- High-DPI: Retina and Wayland scaling, with the real pixel size and scale reported.
- Full screen, always on top and the editor's keyboard shortcuts; Cmd stands in for Ctrl on macOS.
- A window title that names the system, the GPU API and the windowing.
- VSync locked to the display on Windows and macOS, and a lower frame rate while no window is in front.
- Off-screen rendering into a GPU image that any window draws without a copy, with optional CPU readback that does
  not wait for the GPU.
- ImGui on all three systems at the display's scale, with sharp system fonts through VL.ImGui.CrossPlatform.
- Console exports that run on Windows, macOS (Apple Silicon) and Linux (x64, arm64).
- The same off-screen rendering from C#, for libraries.

## Nodes

Both are in the category **Graphics.Skia**.

**Renderer (Cross-Platform)**: draws a layer in a native window; use it where VL.Skia's Renderer was.

- Inputs: Bounds, Input, Title, Color, Clear, Space, Show Cursor, V Sync, Enable Keyboard Shortcuts, Enabled
- Optional inputs: Save Bounds, Bound to Document, Dialog If Document Changed, Always On Top, Commands,
  Background FPS, Log To Console
- Outputs: Is Open, Render Time, Window, Mouse, Keyboard, Info, Client Bounds

Title left at "Skia" shows the descriptive title. Info tells what the window runs on: OS, GPU, sizes, scale, VSync,
refresh rate, Skia version.

**Renderer (OffScreen Cross-Platform)**: draws a layer into an image; use it where VL.Skia's Renderer (OffScreen) was.

- Inputs: Input, Width, Height, Color, Clear, Space, Mouse, Keyboard, Enabled
- Optional inputs: Readback (Off, Sync, Async)
- Outputs: Result, Raster Image, Render Time, Backend

Result and Raster Image stay valid for two frames. Raster Image is set only with Readback on.

## Install

Needs vvvv gamma 8.0 or later, on .NET 10. In the document's References or the Package Manager (Ctrl+F3), switch to
**Browse Packs**, search for VL.Skia.Renderer.CrossPlatform and click **Add**. Then open the help patches from the
Help Browser (F1). To use the package from source instead, see
[docs/development.md](docs/development.md#use-from-source).

<!-- <img src="docs/images/install.png" width="820" alt="Adding the package in the Package Manager"> -->

## A short tour

**A window on every system.** Put Renderer (Cross-Platform) where VL.Skia's Renderer was. Your layers, mouse,
keyboard and touch work unchanged; on macOS Cmd stands in for Ctrl.

<!-- <img src="docs/images/tour-renderer.png" width="820" alt="Renderer (Cross-Platform) in a patch"> -->

Start with `HowTo_Skia3D`.

**Off-screen.** Renderer (OffScreen Cross-Platform) draws a layer into a GPU image. Pass the window's Mouse and
Keyboard to it through a FrameDelay so its layer gets input. Result and Raster Image stay valid for two frames, so a
layer can draw the previous frame for feedback.

<!-- <img src="docs/images/tour-offscreen.png" width="820" alt="Renderer (OffScreen Cross-Platform) feeding a window"> -->

**Exports.** Export as a **Console application**, framework-dependent. macOS and Linux: copy the folder, `chmod +x
AppName`, run it. Linux runs on X11 and Wayland and prefers Wayland when there is one; KMS/DRM without a desktop is built in.
In WSL2, set `GALLIUM_DRIVER=d3d12` for the GPU.

**ImGui.** VL.ImGui draws at the display's scale in both renderers. Add VL.ImGui.CrossPlatform for macOS and Linux:
it brings the native cimgui and a DIP-scaled system font in place of the small bitmap font.

<!-- <img src="docs/images/tour-imgui.png" width="820" alt="ImGui in Renderer (Cross-Platform) on Linux"> -->

More: [docs/development.md](docs/development.md) for switches, frame logs and building from source.

## Platforms

| Platform | Status | Notes |
|---|---|---|
| Windows x64 | ✅ | ANGLE on Direct3D 11, Win32 window; also over Remote Desktop |
| macOS arm64 | ✅ | Metal, AppKit window; macOS on Apple Silicon (M1) |
| Linux x64 | ✅ | OpenGL ES through EGL, SDL 3 window; X11 and Wayland; tested under WSL2 with WSLg |
| Linux arm64 | | Same backend; KMS/DRM for kiosk setups without a desktop (see Limitations) |

Linux exports need glibc 2.28 or newer (Debian 10, Ubuntu 20.04, Raspberry Pi OS bullseye and later). The package brings libSDL3.so and
SkiaSharp's native libraries.

## How it works

You patch layers as before. The node picks the window and GPU backend of the system it runs on and draws the layer
with Skia on that GPU. The off-screen node draws on the same GPU context, so its image goes to any window without a
copy.

```mermaid
flowchart LR
    L[Your layer] --> R[Renderer<br/>Cross-Platform]
    R --> W[Windows<br/>Win32 + ANGLE D3D11]
    R --> M[macOS<br/>AppKit + Metal]
    R --> X[Linux<br/>SDL 3 + EGL GLES<br/>X11 / Wayland / KMS]
    W --> S[Screen]
    M --> S
    X --> S
    L --> O[Renderer<br/>OffScreen Cross-Platform]
    O --> I[GPU image / readback]
```

VL.Skia nodes that touch WinForms types need a System.Windows.Forms.dll on macOS and Linux: the package adds a small
stand-in to those exports, unless the export has one already.

## Limitations

- Linux is tested only under WSL2 with WSLg (x64), not on a real Linux desktop.
- Linux arm64 and KMS/DRM (no desktop) are built, not tested.
- Linux frame pacing: VSync without the phase lock to the display.
- macOS: text input is per key; dead keys and input methods (accents, CJK) do not compose.
- macOS: 120 Hz ProMotion not tested; at 60 Hz about one late frame every 7 s.
- Windows frame pacing is measured only over Remote Desktop, not at a local monitor.
- Moving a window between monitors with different DPI or refresh rate, and real touch screens: not tested.
- ImGui on macOS and Linux takes the primary display's scale: on a display with another scale it draws too large or
  too small.
- Renderer (OffScreen Cross-Platform): mouse positions are not mapped onto a scaled or moved Result.
- Wayland: no Always On Top; window positions are set by the compositor.
- No custom title bar; no VL.Skia Ctrl+2 screenshot or F2 performance meter.

Workarounds this package relies on:

- **WinForms stand-in (macOS, Linux exports).** VL.Skia's own document still references Windows Forms (e.g.
  FormClosingEventArgs in its render window type), so many VL.Skia nodes fail to load on macOS and Linux without
  help. The package adds a small stand-in System.Windows.Forms.dll to those exports: only the few types VL.Skia
  needs, nothing in it works like real WinForms. It is skipped when the export already has one, and
  `<VLSkiaRendererCrossPlatformWinFormsStandIn>false</VLSkiaRendererCrossPlatformWinFormsStandIn>` turns it off. It
  goes away once VL.Skia exports natively on macOS and Linux.
- **DIP factor by reflection (macOS, Linux).** VL.ImGui takes its scale from VL's DIP factor, which VL fixes at 1
  outside Windows; the package sets VL's private field at startup so ImGui matches the display.
- **Keep-alive reset by reflection (macOS exports).** Cmd+Q must end the app even when something else (a web server)
  keeps it alive; the package clears VL's private keep-alive count for that.
- **Soft call into VL.ImGui.CrossPlatform.** When that package is loaded, the renderers find its font swap by name
  and call it after each frame; no dependency between the two packages.
- **Windows keyboard hook.** vvvv's message loop passes messages through IsDialogMessage, which swallows typed
  characters; the window answers WM_GETDLGCODE with all keys and a WH_GETMESSAGE hook hands the characters to it.

## TODO

- Publish on NuGet.
- Test on a Raspberry Pi 5 (arm64) and with KMS/DRM.
- Test on a real Linux desktop.
- Phase-locked frame pacing on Linux.
- macOS text input: dead keys and input methods.
- macOS: fix the late frame at 60 Hz; test 120 Hz ProMotion.
- Measure Windows frame pacing at a local monitor.
- Test mixed-DPI monitor moves and touch screens.
- Map mouse positions onto a scaled or moved OffScreen Result.
- Add a HowTo_OffScreen help patch.
- Custom title bar, like VL.Skia's Extend Into Title Bar.
- Per-window ImGui scale, upstream in VL.ImGui.
- Remove the WinForms stand-in once VL.Skia exports natively on macOS and Linux.
- Package icon.

## Contributing

Issues and pull requests are welcome in this repository; questions and showcases on
[forum.vvvv.org](https://forum.vvvv.org). Building, tests and debug switches: [docs/development.md](docs/development.md).

## License

MIT, see [LICENSE](LICENSE).

**In short:** use it, change it, ship it in your own apps, free or commercial; keep the copyright notice.

**vvvv:** vvvv gamma has its own license; this package does not change it.

**Third-party:** the package ships SDL 3 for Linux (zlib license), see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Skia comes through SkiaSharp's own packages and licenses.
