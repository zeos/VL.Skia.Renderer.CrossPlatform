# VL.Skia.CrossPlatform: plan

Status (2026-11-26): planned, not started. VL.WebRenderer is finished first.

## Goal

Native, GPU-accelerated Skia windows and off-screen rendering for vvvv gamma on macOS (first), Linux (later) and
Windows, usable in the editor and in exports. A package of its own, not part of VL.WebRenderer.

## Names (decided)

- Package and repo: **VL.Skia.CrossPlatform**
- Nodes in Graphics.Skia, next to VL.Skia's Renderer and Renderer (OffScreen):
  - **Renderer (Cross-Platform)**: a Layer in a native window
  - **Renderer (OffScreen Cross-Platform)**: a Layer into an SKImage, on the GPU

## What is already proven (spike, this repo)

- vvvv's console export runs the mainloop on the process main thread, on macOS too (`results/probe-macos-air-0392.log`).
  The export host is hard-coded (VL.App.Console for console apps; "Window application" is WinForms, Windows only).
  A window node pumps AppKit events from its Update.
- Native AppKit window + CAMetalLayer + Skia through Metal, with stock SkiaSharp 2.88.8 (what vvvv ships): 60 fps,
  Retina, mouse and keys on a MacBook Air M1 (`results/metal-macos-air-m1.log`). No GLFW, no extra native library.
- The net6.0 SkiaSharp 2.88 has no public Metal API; the native library has it. Call `gr_direct_context_make_metal` /
  `gr_backendrendertarget_new_metal` directly and wrap the handles through SkiaSharp's internal constructors.
- All shipped libSkiaSharp binaries are stock 2.88.8 (identical to the signed NuGet packages) and include the GPU
  backends: Metal (macOS), GL + Vulkan (Linux, Windows). vvvv expects to stay on 2.88.
- VL's input notifications and devices are public in VL.Core (MouseDownNotification, KeyDownNotification,
  MouseWheelNotification, ..., `Mouse` / `Keyboard` from observables).
- Layers render through the public `CallerInfo.InRenderer(width, height, surface, grContext, scaling)`.
- VL.Skia's own GPU context (`RenderContext`) is EGL/ANGLE only and not pluggable: the package needs its own GPU
  context per app. See `docs/vl-skia-survey.md` for everything in VL.Skia that is Windows-only and what to match.

## Steps (macOS version)

| Step | Size |
|---|---|
| 1. Repo, package, .vl document, Renderer (Cross-Platform) as a patch around the C# node (Group, Clear, Space as in VL.Skia), export targets from VL.WebRenderer (folder per platform, macOS start script and zip, WinForms stand-in) | 1 day |
| 2. GPU context per app (Metal device, queue, GRContext), shared by window and offscreen | 0.5 day |
| 3. Window: Enabled/close (hide, not quit), Title, Bounds in/out (Cocoa coordinates, several screens), full screen, Show Cursor, VSync; one shared event pump for several windows; nextDrawable never blocks the mainloop | 2 days |
| 4. Layer rendering: Clear Color, Space, DIP on Retina, Render Time | 0.5 day |
| 5. Input: mouse (buttons, drag outside, enter/leave), precise scrolling, keys to VL Keys, text, modifiers; Mouse/Keyboard outputs | 2 days |
| 6. Renderer (OffScreen Cross-Platform): Metal offscreen texture, raster SKImage out (read-back sync first, async later), Mouse/Keyboard forwarding | 1 day |
| 7. Windows path: the same nodes use VL.Skia's Renderer / Renderer (OffScreen) on Windows | 1 day |
| 8. Help patches (Skia, Skia3D, ImGui), docs, unit tests (key mapping, coordinates, export targets) | 1 day |
| 9. Mac test rounds and fixes | ~1 day |

About 8–10 developer days in size; milestone "HowTo_Skia3D natively with orbiting" after steps 1–5. With the setup below
the calendar time is a few days of sessions.

Later: Linux (GLFW, OpenGL via GLX/EGL, libglfw for linux-x64/arm64 built for old glibc; testable in WSL), ~3–4 days.
Own Windows path (Win32 window + ANGLE, enables Windows console exports), ~2–3 days, low priority. Nice-to-haves from the
survey (touch, always on top, title bar, commands). Cross-platform video is a separate package (FFmpeg for playback,
AVFoundation for macOS cameras), ~1–2 weeks.

VL.WebRenderer follow-up: its ImageRenderer becomes a hidden alias of Renderer (OffScreen Cross-Platform), which gives
macOS/Linux exports GPU rendering for Raster/Auto layers (replaces the "rename ImageRenderer" TODO).

## How we work

- Two Claude sessions: this Windows PC (vvvv, .vl document, patches, exports with vvvvc) and a Remote Control session on
  the Mac (builds and tests the macOS native code with the .NET 10 SDK in a test harness, runs exports, reads logs, takes
  screenshots). the author looks at windows and decides.
- Handover: the GitHub repo (branches; Windows pushes, Mac pulls) and/or the RDP shared folder `the remote share`
  for export zips; the sessions message each other.
- Model: Opus 5.5 at high effort, one session per machine, step by step; xhigh for hard native bugs; medium for docs and
  help patches. No multi-agent workflow for the build (the critical path is sequential); maybe later for a review or a
  test sweep across systems.

## News from the vvvv forum (2026-11-26)

Thread "VL.Skia on macOS/Linux: about 70 nodes ... fail with Could not load System.Windows.Forms" (forum.vvvv.org/t/25316):
Elias (vvvv) says a branch is under way that will allow exporting VL.Skia on Linux and Mac, hoped to land right after
8.0. antokhio suggests a platform window service (AppHost.GetService<IPlatformWindow>()) instead of WinForms-bound
windows. Before starting VL.Skia.CrossPlatform: ask what that branch covers (only loading/export, or also a window and
GPU context on macOS/Linux) to avoid duplicate work; when it lands, the WinForms stand-in in VL.WebRenderer can go.

## To settle before starting

- GitHub repo for VL.Skia.CrossPlatform (private at first?).
- .NET 10 SDK on the Mac session.
- Ask the vvvv team whether VL.Skia's "RenderWindow (Upcoming Experimental)" is meant to become cross-platform.
