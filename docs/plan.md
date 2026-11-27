# VL.Skia.CrossPlatform: plan

Status: see "Status / next steps" at the end.

## Goal

Native, GPU-accelerated Skia windows and off-screen rendering for vvvv gamma on macOS (first), Linux (later) and
Windows, usable in the editor and in exports. A package of its own, not part of VL.WebRenderer.

## Names (decided)

- Package and repo: **VL.Skia.CrossPlatform**
- Nodes in Graphics.Skia, next to VL.Skia's Renderer and Renderer (OffScreen):
  - **Renderer (Cross-Platform)**: a Layer in a native window
  - **Renderer (OffScreen Cross-Platform)**: a Layer into an SKImage, on the GPU

## What is already proven (spike, docs/spike)

- vvvv's console export runs the mainloop on the process main thread, on macOS too (`docs/spike/results/probe-macos-air-0392.log`).
  The export host is hard-coded (VL.App.Console for console apps; "Window application" is WinForms, Windows only).
  A window node pumps AppKit events from its Update.
- Native AppKit window + CAMetalLayer + Skia through Metal, with stock SkiaSharp 2.88.8 (what vvvv ships): 60 fps,
  Retina, mouse and keys on a MacBook Air M1 (`docs/spike/results/metal-macos-air-m1.log`). No GLFW, no extra native library.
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

Later: Linux (SDL3 instead of GLFW, decided since; OpenGL via GLX/EGL; testable in WSL), ~3–4 days.
Own Windows path (Win32 window + ANGLE, enables Windows console exports), ~2–3 days, right after Linux (see next steps). Nice-to-haves from the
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

## Status / next steps (2026-11-27)

Done (macOS, Apple M1): Renderer (Cross-Platform), plan steps 1–5; the HowTo_Skia3D export runs natively (the author,
2026-11-27). Windows: the node shows VL.Skia's renderer window. Package .vl, help patch, logging, Background FPS, Info.

Frame pacing (Mac session, commit 9aa2e92):

- Cause of the frame drops: VL's PreciseMainLoopTimer schedules each tick an interval after the previous one *fired*,
  so late ticks add up (59.8 fps on average) and beat against the 60 Hz display; with three drawables queued
  nextDrawable blocked up to 16 ms per frame.
- Fix, with VSync on and the timer pacing the loop (Max FPS ≤ refresh rate): timer catch-up through
  FrameClock.DesiredTimeDifference (patch value restored when the window closes), Update phase-locked half a period
  after a vsync (CAMetalDrawable.presentedTime), a frame is skipped instead of waiting when two still wait for the
  display (a frame counts as waiting for 100 ms at most). Max FPS 0: unchanged, display-paced by nextDrawable.
  Switches for comparison: VL_SKIA_CATCHUP=0, VL_SKIA_PHASE=off|ms, VL_SKIA_MAX_PENDING=N.
- Per-frame timing: VL_SKIA_FRAME_LOG=path.csv (+ VL_SKIA_FRAME_LOG_SECONDS=N), see README.
- Measured in the HowTo_Skia3D export, 28 s each:

  | | before (2 runs) | after |
  |---|---|---|
  | frames shown twice | 6, 8 | 4 (0–5 over several runs) |
  | ticks > 20 ms | 10, 15 | 3 |
  | frames blocked in nextDrawable | 1061, 1569 | 0 |
  | Update → on screen | 53–59 ms (max 89) | 25 ms |
  | mainloop interval mean | 16.74 ms | 16.667 ms |

  Test host: before 4 doubled frames, 71 ms latency; after 2, 32 ms. Max FPS 0: 60 fps, 0 doubled, 64 ms latency.
  0 bytes allocated per frame. Export copy with the new DLL: artifacts/export-vsync-fix/ (on the Mac).

Open, frame pacing:

1. The doubled frames left (≈1 per 7 s) come with the phase locked and Update < 2 ms: the compositor shows the frame a
   vsync late. Try: other phase offsets per machine, CAMetalLayer presentsWithTransaction or
   presentDrawable:afterMinimumDuration:, full screen (direct to display), measuring GPU completion of Skia's work.
2. Max FPS 0 has 3 frames of latency (64 ms): maximumDrawableCount 2 or the same phase lock driven by the display.
3. 120 Hz ProMotion displays and Max FPS 50 on 60 Hz (catch-up only, no phase lock) are untested.
4. the author to confirm in his export that the PerfMeter stays green.

Next steps, in order:

1. Done (68359a1): shader warm-up when a window opens. HowTo_Skia3D's first frame: flush/submit 7 → 3 ms (warm Metal
   cache), 191 ms → once 1.9 s before the window appears (empty cache); the rest of its first frame (26–38 ms) is the
   patch's own first Layer.Render on the CPU. Also done since: frames during AppKit's resize/move loops (b03f65e), no
   stuck button after them and presentation during live resize (6c9b091), catch-up/phase lock while the app is inactive
   but visible (be396ae).
2. Done on the Mac (abeec8f): Renderer (OffScreen Cross-Platform): Layer → SKImage on the shared Metal GRContext (ring of two MTLTextures with
   cached surfaces and images: zero-copy in Renderer (Cross-Platform), feedback-safe), pins as VL.Skia's
   Renderer (OffScreen) (Layer, Color, Clear, Space, Width, Height, Mouse, Keyboard, Enabled → Result), optional
   Readback / Async Readback (Metal blit to a shared buffer) → Raster Image, CPU raster fallback. Mac WIP: git stash
   "Mac WIP: Renderer (OffScreen Cross-Platform) targets" (ring base class + raster target); Metal backend-texture
   interop (SkiaMetal.CreateBackendTexture, blit selectors) is already in 9aa2e92. Windows done (2026-11-27):
   not a wrapper around VL.Skia's Renderer (OffScreen) (a snapshot SKImage per frame, no readback) but the same ring on
   VL.Skia's own render context (`AppHost.GetRenderContextProvider()`, ANGLE/D3D11, the GRContext of VL.Skia's
   renderers, so Result draws in them without a copy): two GL textures (BGRA8) wrapped once as surface and image,
   made current with `RenderContext.MakeCurrent(forRendering: true)` per frame as VL.Skia does, device lost → new
   ring. Readback Sync (ReadPixels), Async (glReadPixels into pixel pack buffers + fences, newest finished copy).
   0 bytes per frame. RTX 4070 Ti SUPER: 0.3–0.5 ms GPU at 1080p, 1.3–1.6 ms at 4K (test host, headless).
   In vvvv 0399 (the author, over RDP): Result drawn in Renderer (Cross-Platform), Mouse/Keyboard from the window into
   the off-screen layer (Camera (Orbit) at 1:1) work. Mouse positions are not mapped when Result is drawn scaled or
   placed elsewhere (as in VL.Skia).
   Readback stays Off / Sync / Async (decided by the author, 2026-11-27).
3. Unit tests and a test-host run (offscreen image drawn in the window, readback pixels, GPU time at 1080p and 4K),
   help patch HowTo_OffScreen.vl (PC). Unit tests and test host done (abeec8f; Windows: AngleTargetTests, test host
   `--offscreen` headless); the help patch is open (with the author).
4. Done (2026-11-27): Mac trackpad pinch/rotate/smart zoom as VL gesture notifications (WM_GESTURE shaped: GestureBegin,
   GestureZoom with the finger distance (1000 at the start), GestureRotate with GID_ROTATE_ANGLE_TO_ARGUMENT,
   GestureTwoFingerTap for smart zoom, GestureEnd).
5. Later, not a priority: touchscreen Macs (new models have one): first check what current macOS/AppKit offers for
   direct touch on the built-in screen, then map it to VL touch notifications (external USB touch monitors only act as
   a mouse on macOS).
6. Raw trackpad finger touches (NSTouch, indirect, normalized 0..1 on the trackpad) as VL touch notifications,
   optional, after gestures.
7. Linux via SDL3 (not GLFW; it has touchscreen events), OpenGL GRContext. Functional tests in WSL2/WSLg (GUI windows,
   GPU through Mesa D3D12; frame timing there is not representative), measurements on real Linux hardware.
   Status 2026-11-27: Renderer (Cross-Platform) works on Linux (WSL2/WSLg, Mesa D3D12 on the RTX): SDL 3.4.20
   (native/sdl3/build.sh, Zig, glibc 2.27), EGL + OpenGL ES 3 shared per app, mouse, keys, text, touch with the cancel
   rule, 0 bytes per frame, unit tests with SDL's offscreen driver. Renderer (OffScreen Cross-Platform) on GL done
   (LinuxGlTarget: the GlTarget ring, RGBA, PBO readback; WSL headless test host passes, 0 bytes per frame, 1080p
   0.5–0.6 ms, 4K 1.1–1.6 ms). Console export of HowTo_Skia3D for linux-x64 (vvvvc 0399, net10.0, the WinForms
   stand-in, libSkiaSharp.so and libSDL3.so next to the app) runs in WSLg on D3D12 (RTX), 2026-11-27.
   Frame pacing on Linux (2026-11-27): Background FPS (app active = one of its windows has the focus; minimized or
   occluded windows count as background) and the timer catch-up through the shared RendererPacing; VL_SKIA_FRAME_LOG
   works on Linux (FrameLog is common now). HowTo_Skia3D export in WSLg, 28 s each, NOT representative (WSLg composites
   through its own compositor and RDP): with catch-up 59.87 fps (display 59.9 Hz), 4 intervals > 20 ms; without
   59.69 fps, 7 intervals > 20 ms; layer + flush 0.1 ms. SDL_GL_SwapWindow blocks for up to 18 ms in bursts (the timer
   and the vsync drift against each other), the mainloop waits there. One gen2 GC at 8.8 s in both runs, none per frame.
   Open: a phase lock without presentation times (estimate the vsync from swaps that blocked), or skip instead of a
   blocking swap when timer-paced; measure on real hardware (Raspberry Pi 5, arm64, KMS/DRM).
   Two-window test on the Mac passed 2026-11-27 (M1, macOS 26.6.1, 76d068f; test host `--twowindows`): one Metal
   GRContext for both windows, a click on the second window reaches only its layer, the off-screen image drawn in the
   second window, both windows 180 of 180 frames at 60 Hz, after the first closes the second keeps 180 of 180 and the
   timer catch-up stays on. Its Linux counterpart is a unit test.
8. src/ restructure (agreed with the author, 2026-11-27), right after Linux works and before our own Windows path: what is
   common and what is platform specific, in folders. A common part (the nodes and their pins, frame pacing, logging,
   Info, input rules including the touch cancel rule), a shared GL part (EGL/GLES context, the off-screen ring and its
   readback, used by Linux and the Windows ANGLE path) and one folder each for macOS, Linux and Windows. New Linux code
   is written so it moves there as it is.
   Done on the PC (2026-11-27, 0b81be2 and de699c0): src/Common, src/Gl, src/Mac, src/Linux, src/Windows (README,
   Layout). RendererNode only dispatches to MacRenderer, LinuxRenderer or WindowsRenderer; the Mac frame loop (Pump,
   Info, Background FPS, catch-up with phase lock, render, live resize) moved unchanged into Mac/MacRenderer and paces
   through the shared RendererPacing, which Linux uses too. Namespaces changed only for internal types (Gles and GlTarget
   in .Gl; ObjC, Geometry and MetalTarget in .Mac); public nodes, pins and types are unchanged. No EGL code is shared yet:
   Linux makes its context through SDL, Windows uses VL.Skia's; the shared EGL context comes with our own Windows path.
   Windows and WSL: 178 tests pass, TestHost and its off-screen test pass headless in WSL. The Mac code only compiled
   here (it builds on Windows).
   Verified on the Mac (M1, macOS 26.6.1, 2026-11-27, main b4190f9 + the fix below): `dotnet build src` and
   178 of 178 tests pass; TestHost `--selftest`, `--lifecycle`, `--modal simulated`, `--offscreen` (0 bytes per frame
   with readback off, GPU wait 1080p 0.9–1.0 ms, 4K 2.2–2.8 ms), `--twowindows` (4 of 4 runs pass, 178–180 of 180
   frames in both windows on a busy Mac: Spotlight and cloudd indexing) and `--deactivate 3` (16.667 ms, phase locked
   ±0.04 ms and 25 ms latency before and after deactivating) all pass. `--modal resize|move` still need a hand
   (synthetic events do not start AppKit's resize or move) and were not run.
   Fixed: the known risk was real. A closed (hidden) Mac window gave the patch's rate back every frame, so with a
   second window open the catch-up restarted each frame and its phase lock drifted (second window after the first
   closed: mean |phase error| 0.31–0.39 ms, max 1.8–2.4 ms). The Mac now releases once, when the window closes, as
   Linux does: 0.06–0.08 ms.
   HowTo_Skia3D export (artifacts/export-fix7 = export-fix6 with the new DLL), 20 s with VL_SKIA_FRAME_LOG: Info and
   shader warm-up lines as before (warm-up 50–60 ms, once 3.0 s with a new DLL), 59.4–59.7 fps, latency 25.7 ms, update
   1.2–1.5 ms, phase locked, no stalls after start-up, 0 gen2 GCs. 22–24 frames shown a vsync late, almost exactly one
   per second, with our timing steady around them; export-fix6 (the old DLL) run right after had the same pattern
   (23–26), so it came from the Mac at the time (WindowServer at 27–46 % CPU while Spotlight indexed), not from the
   restructure; the earlier clean run 8 did not have it. PerfMeter not looked at (nobody at the Mac).
9. Then our own Windows path (decided by the author, 2026-11-27): Win32 window via P/Invoke, own message pump in Update,
   ANGLE (libEGL/libGLESv2) + GRContext.CreateGl, no WinForms, own input including the touch-cancel rule below. Goal:
   one console export that runs on all three systems. It replaces the VL.Skia WinForms fallback for exports; whether
   the editor keeps VL.Skia's window is decided then.
   Design (2026-11-27):
   - Graphics: no ANGLE of our own. VL.Core.Skia (in every app that uses Skia, editor and export) already loads
     vvvv's libEGL/libGLESv2 and gives each app one render context (`AppHost.GetRenderContextProvider()`: D3D11 device,
     EGL display and context, GRContext), the one VL.Skia's renderers and our AngleTarget use. The window gets an EGL
     window surface on that context (`EglContext.CreatePlatformWindowSurface(hwnd)`), each frame
     `MakeCurrent(forRendering: true, surface)`, Skia draws into framebuffer 0, `SwapBuffers`. One module, one share
     group, one thread (the mainloop's): Result of Renderer (OffScreen Cross-Platform) goes into the window without a copy.
     Device lost: a new render context from the provider, the surface is made again.
   - Window (src/Windows): Win32 via P/Invoke (RegisterClassExW, CreateWindowExW), per-monitor DPI aware v2 (the
     thread's awareness is set around CreateWindowExW, so a console export needs no manifest), WM_DPICHANGED takes
     the suggested rectangle. Bounds in DIP from the top left of the primary screen, as VL.Skia's. Closing hides.
   - Pump: in a console export (no WinForms synchronization context) Update drains the thread's messages
     (PeekMessage); in the editor WinForms dispatches them. Live resize and move (DefWindowProc's modal loop): a 1 ms
     WM_TIMER between WM_ENTERSIZEMOVE and WM_EXITSIZEMOVE runs the frames waiting in the console app's
     SingleThreadedSynchronizationContext, as the Mac's run loop timer does; the pump does nothing inside that loop.
   - Input through the shared InputTranslator: mouse (capture while a button is down, leave via TrackMouseEvent),
     wheel and horizontal wheel, keys (VL's Keys are the virtual key codes), WM_CHAR text (IME results arrive as
     WM_CHAR), touch via WM_POINTER (PT_TOUCH) with the cancel rule (TouchUp for every open contact on
     POINTER_FLAG_CANCELED, WM_POINTERCAPTURECHANGED, focus loss, hide, dispose); touch still gives the emulated mouse
     as VL.Skia's window does. No WM_GESTURE (a window that takes WM_POINTER gets none; touchpad pinch arrives as
     Ctrl+wheel).
   - Pacing: the shared RendererPacing (Background FPS, catch-up). VSync with eglSwapInterval on the oldest drawn
     window only (as on Linux). Phase lock from DWM's composition timing (DwmGetCompositionTimingInfo: the last
     vblank in QPC time, the period); ANGLE's swap chain and its DXGI frame statistics are not reachable.
   - Decided by the author (2026-11-27 16:16): the VL.Skia fallback is removed, our window in the editor too.
   - (Before that: VL_SKIA_WINDOWS=native (our window) or vlskia (VL.Skia's renderer window). Default then:
     native in console exports, VL.Skia's window in the vvvv editor.)
   - Same pins, outputs and Info as Mac and Linux (windowing "Win32", ANGLE's renderer string with the adapter).
   Status (2026-11-27, PC): window, pump, EGL surface, input and the modal loops work. 187 tests pass (hidden windows:
   drawing and reading back the back buffer, a new render context after a device loss, mouse/keys/text/wheel through
   the pump, touch cancel rule, DIP bounds at 200 %, 0 bytes per frame). TestHost under VL's console host (= export):
   60 fps, 1200 x 800 px at scale 2, 0.0 bytes per frame (empty layer, 480 frames), `--modal menu`: 60 fps inside the
   system menu's loop (WM_TIMER gave 30 fps: a thread on a high resolution waitable timer posts a message every
   millisecond instead). Under RDP the display reports 32 Hz (EnumDisplaySettings); DWM's rate is taken when it is
   within 1 Hz of it.
   Pacing over RDP (TestHost, 12 s each, VL_SKIA_FRAME_LOG): 59.26 fps with catch-up, 59.24 without, 1 interval
   > 20 ms after start-up, present 0.1 ms, 0 GCs: under RDP the swap never waits and the display says 32 Hz, so the
   catch-up and the phase lock stay off (they need Max FPS at about the refresh rate). Not representative: needs a run
   on a local display.
   win-x64 console export of help/HowTo_Skia3D (vvvvc 0399, `--rid win-x64 --output-type Exe`, artifacts/export/win-x64):
   runs with our window (Info: Win32, ANGLE on VL.Skia's render context, 1600 x 1200 px at scale 2), 60.09 fps over
   8 s, no frame > 23 ms, update 0.16 ms mean. VL.Core.Skia brings libEGL/libGLESv2/d3dcompiler_47 into the export.
   Editor check with the author (2026-11-27): works in vvvv 0399, fallback removed (89207a9). Keyboard needed two fixes:
   the editor's WinForms loop gives keyboard messages of windows it does not know to IsDialogMessage, which kept key
   downs (fixed: WM_GETDLGCODE asks for all keys) and swallows WM_CHAR of a top-level window (fixed: a WH_GETMESSAGE
   hook on the thread hands WM_CHAR to the window, the same path in the console pump). VL_SKIA_DEBUG_EVENTS logs the
   messages (stderr or a file). ImGui input (tests/vvvv/ImGui_Input.vl) and the Skia3D camera reset (R + click) work;
   the reset needed the help patch to pass the window's Keyboard into Renderer (OffScreen Cross-Platform) (1b223ed).
   Open: pacing on a local display, move/resize and a DPI change by hand, touch on a touch screen.
10. TODO (the author, 2026-11-27): Renderer (OffScreen Cross-Platform): map the mouse onto a scaled or moved Result. Today
   the window's Mouse goes into the off-screen layer in window pixels, which only fits when Result is drawn 1:1 at the
   window's top left (as in VL.Skia's Renderer (OffScreen)). Idea: a way to say where Result is drawn (a rectangle or
   transformation), and the node maps positions into image pixels (and drops events outside, optional).
11. TODO (the author, 2026-11-27): Raspberry Pi 5 (linux-arm64) when the Pi is at hand: the export with --rid linux-arm64
   (libSDL3.so for arm64 is in runtimes/), with a desktop and as a kiosk without one (KMS/DRM), frame pacing measured
   there with VL_SKIA_FRAME_LOG (the first real Linux hardware: the SDL_GL_SwapWindow blocking bursts seen in WSLg,
   item 7).

Touch and cancelled contacts (vvvv/VL.StandardLibs#728, "TouchNotificationKind - missing TouchCancel", open): VL has
only TouchDown/Up/Move, and VL.Skia's WinForms TouchMessageProcessor and VL.Stride drop contacts the OS cancels
(WM_POINTERCAPTURECHANGED, WM_POINTERLEAVE, POINTER_FLAG_CANCELED), leaving ghost contacts in TouchState. Rule for
this package: every touch source we add (Mac NSTouch with phase Cancelled, Linux SDL3 FINGER_CANCELED) sends a TouchUp
for each outstanding id on cancel, capture or focus loss, hide and dispose; TouchCancel once vvvv adds it. The same
principle as the mouse-button release after AppKit's loops. Already so for mouse, keys and gestures: losing the focus,
closing and disposing release held buttons (MouseUp), held keys (KeyUp) and end a gesture (GestureEnd with GF_END).
The Windows path uses VL.Skia's window and inherits that bug until upstream fixes it (or our own Windows path, item 8,
replaces it).
