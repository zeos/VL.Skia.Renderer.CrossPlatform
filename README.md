# VL.Skia.Renderer.CrossPlatform

[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
![Windows x64](https://img.shields.io/badge/Windows-x64-0078D6)
![macOS arm64](https://img.shields.io/badge/macOS-arm64-000000)
![Linux x64 | arm64](https://img.shields.io/badge/Linux-x64%20%7C%20arm64-FCC624)

vvvv's built-in Skia Renderer (VL.Skia) only runs on Windows. This package brings the same kind of renderer, in a
native window, to Windows, macOS and Linux. Patch once, and your exported app runs on a Mac or a Linux box just as
it runs on Windows.

<!-- Hero: the demo patch, then its output on three systems. Save the screenshots as docs/images/hero-patch.png,
     hero-windows.png, hero-macos.png and hero-linux.png, then remove this comment's first and last line.
<p align="center"><img src="docs/images/hero-patch.png" width="820" alt="The demo patch"></p>
<table><tr>
<td align="center"><img src="docs/images/hero-windows.png" width="260" alt="Windows"><br><sub>Windows</sub></td>
<td align="center"><img src="docs/images/hero-macos.png" width="260" alt="macOS"><br><sub>macOS</sub></td>
<td align="center"><img src="docs/images/hero-linux.png" width="260" alt="Linux"><br><sub>Linux</sub></td>
</tr></table>
-->

## Features

- A fast, GPU-accelerated Skia window on Windows, macOS and Linux, in the editor and in exports.
- Your layers, mouse, keyboard and touch work as with vvvv's Skia Renderer.
- Sharp on high-DPI screens (Retina, Wayland scaling).
- Full screen, always on top and the usual keyboard shortcuts (Cmd instead of Ctrl on a Mac).
- Smooth, display-locked frames on Windows and macOS.
- Off-screen rendering into an image any window can draw, with optional readback to the CPU.
- ImGui on all three systems, with crisp fonts through VL.ImGui.CrossPlatform.

## Nodes

Both are in **Graphics.Skia** and replace vvvv's Skia Renderer and Renderer (OffScreen) one to one.

**Renderer (Cross-Platform)** draws your layer in a window.
Main pins: Input, Bounds, Title, Color, Space; outputs Mouse, Keyboard, Window, Info.
Leave Title at "Skia" and the window tells you what it runs on.

**Renderer (OffScreen Cross-Platform)** draws your layer into an image.
Main pins: Input, Width, Height, Mouse, Keyboard, Readback; outputs Result, Raster Image.

The help patches show the rest. Start with `Demo_CrossPlatform` and `HowTo_Skia3D`.

## Install

You need vvvv gamma 8.0 or later. Open the Package Manager (Ctrl+F3), switch to **Browse Packs**, search for
VL.Skia.Renderer.CrossPlatform and click **Add**. The help patches are in the Help Browser (F1).

Working from source? See [docs/development.md](docs/development.md#use-from-source).

<!-- <img src="docs/images/install.png" width="820" alt="Adding the package in the Package Manager"> -->

## Exporting

Export as a **Console application**. On macOS and Linux, copy the folder over, run `chmod +x AppName`, then start
it. On Linux the app uses Wayland when it can, otherwise X11. In WSL2, set `GALLIUM_DRIVER=d3d12` to use the GPU.

## Platforms

| Platform | Status | Notes |
|---|---|---|
| Windows x64 | ✅ | Direct3D 11 |
| macOS arm64 | ✅ | Metal, Apple Silicon |
| Linux x64 | ✅ | OpenGL ES; X11 and Wayland; tested under WSL2 |
| Linux arm64 | | Same as x64, also without a desktop (KMS/DRM); see Limitations |

Linux needs glibc 2.28 or newer (Debian 10, Ubuntu 20.04, Raspberry Pi OS bullseye and later).

## How it works

The node picks the window and GPU of the system it runs on and draws your layer there with Skia. The off-screen
node shares that GPU, so its image reaches any window without a copy.

```mermaid
flowchart LR
    L[Your layer] --> R[Renderer<br/>Cross-Platform]
    R --> W[Windows<br/>Win32 + ANGLE D3D11]
    R --> M[macOS<br/>AppKit + Metal]
    R --> X[Linux<br/>SDL 3 + EGL GLES<br/>X11 / Wayland / KMS]
    L --> O[Renderer<br/>OffScreen Cross-Platform]
    O --> I[Image]
```

## Limitations

- Linux has been tested only under WSL2, not on a real Linux desktop.
- Linux arm64 and KMS/DRM are built but not tested.
- Linux frames are not locked to the display yet.
- macOS: accents and input methods (dead keys, CJK) don't compose.
- macOS: about one late frame every 7 s at 60 Hz; 120 Hz not tested.
- Windows timing measured only over Remote Desktop.
- Not tested: moving windows between screens with different DPI, real touch screens.
- ImGui uses the main screen's scale on macOS and Linux.
- Off-screen: mouse positions don't follow a scaled or moved Result.
- Wayland: no always on top, and the system places the window.
- No Extend Into Title Bar, no Ctrl+2 screenshot, no F2 performance meter (vvvv's Skia Renderer has them).

Workarounds the package relies on:

- **WinForms stand-in.** VL.Skia's experimental RenderWindow node uses WinForms' FormClosingEventArgs, and because
  of it many other VL.Skia nodes fail to load on macOS and Linux. The package adds a tiny stand-in
  System.Windows.Forms.dll with just that type to those exports; nothing in it runs. Turn it off with
  `<VLSkiaRendererCrossPlatformWinFormsStandIn>false</VLSkiaRendererCrossPlatformWinFormsStandIn>`.
- **ImGui scale.** VL fixes its DIP factor at 1 outside Windows; the package sets it by reflection so ImGui fits the
  screen.
- **Cmd+Q.** To quit a Mac export that something else keeps alive, the package resets VL's keep-alive count by
  reflection.
- **ImGui fonts.** vvvv's ImGui looks fonts up the Windows way, so on macOS and Linux it finds none and falls back to
  a tiny pixel font that doesn't scale with the display. If you also add VL.ImGui.CrossPlatform, our renderers ask it
  to swap in a sharp system font at the display's scale. Without it, nothing changes. Neither package needs the other.
- **Windows typing.** vvvv's message loop swallows typed characters, so the window hooks them back in.

## TODO

- Publish on NuGet.
- Test on a Raspberry Pi 5 and with KMS/DRM.
- Test on a real Linux desktop.
- Lock Linux frames to the display.
- macOS text input: dead keys and input methods.
- macOS: fix the late frame; test 120 Hz.
- Measure Windows timing at a local monitor.
- Test mixed-DPI screens and touch screens.
- Map the mouse onto a scaled or moved off-screen Result.
- Add a HowTo_OffScreen help patch.
- Extend Into Title Bar, as in vvvv's Skia Renderer.
- Per-window ImGui scale, in VL.ImGui itself.
- Drop the WinForms stand-in once VL.Skia's document no longer references WinForms (its RenderWindow (Upcoming
  Experimental) node uses FormClosingEventArgs).
- Package icon.

## Contributing

Issues and pull requests are welcome; questions and showcases go to [forum.vvvv.org](https://forum.vvvv.org).
Building, tests and debug switches: [docs/development.md](docs/development.md).

## License

VL.Skia.Renderer.CrossPlatform is MIT licensed and free to use, see [LICENSE](LICENSE).

**In short:** you may use, change and sell it and what you build with it, also in closed-source commercial projects.
Keep the copyright notice, and ship the third-party notices with your app (exports get them automatically). No
warranty.

**vvvv:** the MIT license covers this package only. vvvv has its own license: free for evaluation, non-commercial
use, FOSS development and teaching; any commercial use, including academic research and NPOs, needs a per-developer
license. See [vvvv licensing](https://vvvv.org/licensing/).

The package ships SDL 3 for Linux (zlib license, see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)). On macOS
and Linux it uses SkiaSharp's native libraries from NuGet (MIT; Skia itself is BSD-3-Clause). On Windows it draws
through the Skia and ANGLE that come with vvvv.

This is an independent project, not made or endorsed by the vvvv group.
