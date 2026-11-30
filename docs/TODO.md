# TODO: VL.Skia parity

What vvvv's built-in Skia Renderer (VL.Skia, Windows only) offers, and where VL.Skia.Renderer.CrossPlatform stands.
The short list for users is the TODO in the [README](../README.md); this is the detailed checklist.

- [x] done
- [ ] to do
- 🔴 not possible, with the reason
- ⚪ not planned, with the reason

## Renderer → Renderer (Cross-Platform)

- [x] Layer in a native window on Windows, macOS and Linux, in the editor and in exports
- [x] Pins Bounds, Input, Title, Color, Clear, Space, Show Cursor, VSync, Enabled
- [x] Render Time and Client Bounds outputs; the window object (Window) in place of the WinForms Form
- [x] Save Bounds, Bound to Document, Dialog If Document Changed (editor)
- [x] Always On Top (a channel, Ctrl+T toggles it; macOS Cmd+T)
- 🔴 Always On Top and window position on Wayland: the protocol has neither request (the system places the window)
- [ ] Check on a real Wayland desktop (GNOME, KDE) that `SDL_VIDEO_DRIVER=x11` (XWayland) gives always on top and
      the window position, at the cost of sharpness on a scaled screen and ImGui at scale 1
- [x] Commands and Enable Keyboard Shortcuts
- [x] F11 and Alt+Enter full screen, Ctrl+1 shows the patch
- [x] Ctrl+2 screenshot (macOS: Cmd+2): a PNG of the next frame in
      Pictures (or the home folder) everywhere, and in the editor on Windows also the clipboard (vvvv's service)
- [x] F2 performance meter (fps, frame time, a frame-time graph), drawn by the renderer
- [ ] Extend Into Title Bar and Title Bar Interaction Width
- [x] Form Bounds Notifications (a bounds-changed observable): Bounds Notifications (optional pin), a
      WindowBoundsNotification with client bounds in DIP, size in pixels, scale and Window (in place of the WinForms Form)
- [x] Show the window again and bring it to the front (Window: Show)

## Renderer (OffScreen) → Renderer (OffScreen Cross-Platform)

- [x] Layer into an image on the GPU (Metal, GL ES, ANGLE), CPU fallback
- [x] Mouse and Keyboard forwarded to the layer
- [x] Readback Off, Sync, Async (Raster Image)
- [x] Mouse positions mapped onto a scaled or moved Result (optional pins Result Bounds and Result Bounds Space; VL.Skia's
      Renderer (OffScreen) passes them unchanged, as ours does without Result Bounds). Help: HowTo_OffScreen

## Input

- [x] Mouse and keyboard as VL notifications (macOS: Command counts as Control)
- [x] Text input (Windows incl. IME results, Linux)
- [ ] macOS text input: dead keys and input methods
- [x] Touch on Windows (WM_POINTER) and Linux (SDL); every contact gets its TouchUp (tested with synthetic touches;
      real touch screens see Testing)
- [x] macOS trackpad: precise scrolling, pinch and rotate gestures
- [ ] macOS raw trackpad touches and touchscreen Macs as touch notifications

## Display and timing

- [x] VSync, high-DPI (Retina, Wayland scaling), moves between screens picked up (screens of different DPI not
      tested yet, see Testing)
- [x] Frame timing tuned to the display (phase lock) on Windows and macOS; Background FPS (Windows timings to
      remeasure, see Testing)
- [ ] Frame timing tuned to the display on Linux (VSync works; no phase lock yet)
- 🔴 macOS, in a window: the occasional late frame comes from the window server, not from our timing. Measured on
      an M1 at 60 Hz (TestHost, 2026-11-29): ticks within 1 ms of the wanted phase; in a window, frames presented on time
      were shown a refresh late (0 to 34 per minute, more while other apps draw); not helped by an earlier phase (3 ms)
      or by turning App Nap and timer coalescing off. Full screen (TestHost --fullscreen, 2 × 2 min against 2 × 2 min in
      a window right after): 0.5 and 2 late frames per minute against 34 and 16, none of them presented on time (two
      frames with 8-9 ms in Update, three timer ticks 8 ms late)
- [ ] Test on a 120 Hz display. Max FPS 120 on a 60 Hz display (tested): 60 fps paced by the display, but 64 ms
      latency (three drawables queued); two drawables gave 47 ms (not adopted: less throughput for heavy frames)
- [x] Frames keep running while a window is moved or resized (Windows, macOS)
- [x] WSLg on Wayland: normal cursor size inside the window (XCURSOR_SIZE for SDL)
- [ ] WSLg: window-edge resize cursors (drawn by libdecor's GTK plugin) are still double size; setting XCURSOR_SIZE
      in the process environment didn't help
- 🔴 WSLg on X11 (SDL_VIDEO_DRIVER=x11): no mouse cursor over any X11 window. Checked 2026-11-30 at the lab PC
      (200%): our demo, a plain SDL 3 window with our libSDL3.so (tests: ~/sdl_cursor_test.py, no code of ours) and
      glxgears (not SDL) all show none; also with XCURSOR_THEME=none (core cursor) or XCURSOR_SIZE=24. Wayland, the
      default, shows it. Not ours: README Limitations says to use Wayland in WSL
- [ ] WSLg: the title bar follows a resized window late, on Wayland (libdecor) and X11 (Weston's window manager)
      alike, so probably WSLg's forwarding to Windows
- [ ] On a real Linux desktop: check the X11 cursor (SDL_VIDEO_DRIVER=x11) and the title bar during a resize, on both
      paths (WSLg 1.0.79, WSL 3.0.5: no X11 cursor for any app; title bar lags on both paths)

## GPU context and VL.Skia nodes

- [x] Own GPU context per app: Metal (macOS), EGL + GL ES 3 or desktop GL 3.3 (Linux), VL.Skia's ANGLE context (Windows)
- [x] VL.Skia's drawing, layer, image and camera nodes, VL.Skia3d and VL.ImGui.Skia draw in both renderers
- [x] ImGui at the display's scale on macOS and Linux (DIP factor set at start)
- [x] ImGui at the display's scale in Windows console exports (process made per-monitor DPI aware at start; checked 2026-11-30 at 200%: a win-x64 console export of ImGui_Input looks the same as the patch in the editor)
- [x] Images reach VL.Skia nodes as raster images where they need one (Readback), so VL.Skia's ANGLE-only read-back
      helper is not needed

## Testing

- [ ] Test on a real Linux desktop (so far tested only under WSL2)
- [ ] Test Linux arm64 on a Raspberry Pi 5, and KMS/DRM without a desktop
- [ ] Remeasure Windows frame timings
- [ ] Test moving windows between screens with different DPI
- [ ] Test on real touch screens
- [x] Add a HowTo_OffScreen help patch

## Depends on the vvvv team

- [ ] Per-window ImGui scale: VL.ImGui scales by one global factor, so on macOS and Linux ImGui uses the main screen's scale
- [ ] Drop the WinForms stand-in once VL.Skia (in vvvv's VL.StandardLibs) no longer references WinForms
      (its RenderWindow (Upcoming Experimental) node uses FormClosingEventArgs)

## Windows: D3D11 interop

Both nodes take the GPU context from vvvv's render context provider, the same ANGLE D3D11 context the Windows
renderer draws with, so their images reach Renderer (Cross-Platform) without a copy.

- [x] GPU video nodes (VideoSourceToSKImage and others) in Renderer (Cross-Platform): tests/vvvv/Video_Windows.vl
      (tested 2026-11-29 in the editor)
- [x] FromSharedHandle (D3D11 shared textures, e.g. from Stride) in Renderer (Cross-Platform):
      tests/vvvv/SharedTexture_Windows.vl (tested 2026-11-29 in the editor)
- ⚪ macOS and Linux: these nodes are D3D11 only

## Shipping

- [x] macOS exports: `<App>-<rid>.zip` with the Unix executable bits (made by Unix), `setup.sh` (`bash setup.sh` once
      after copying from Windows, which loses the bits: executable bits and quarantine flag) and `Start <App>.command`
      (build/VL.Skia.Renderer.CrossPlatform.targets, off with VLSkiaRendererCrossPlatformMacStart=false). Checked on
      the PC: zip entries made by Unix, 0755 for the apphost, .dylib, .command, .sh, 0644 otherwise; setup.sh restores
      the bits. Still to check on a Mac: unzip in Finder, double-click the .command, right-click > Open on first start.
- [ ] macOS: an `<App>.app` wrapper (not done: without signing it gets the same Gatekeeper prompt and adds a bundle
      layout to keep right)
- [ ] macOS: ship exports as a proper app (.app bundle in a .dmg or .pkg), code-signed with a Developer ID and
      notarized, so no Gatekeeper quarantine workaround (xattr) is needed. To find out:
  - [ ] the .app bundle layout for a vvvv console export: Contents/MacOS (executable bits), Contents/Resources,
        Info.plist, icon
  - [ ] hardened runtime and the entitlements .NET needs (JIT: com.apple.security.cs.allow-jit,
        allow-unsigned-executable-memory)
  - [ ] codesign every dylib and the app (libSkiaSharp, libcimgui, the .NET host)
  - [ ] notarize with notarytool, then staple the ticket
  - [ ] build the .dmg (hdiutil) or .pkg (pkgbuild)
  - [ ] cost: the Apple Developer Program membership
- [ ] Publish the package on NuGet; package icon

## Not taken over

- ⚪ RenderWindow (Upcoming Experimental): vvvv's own WinForms window patch; its behaviour (Alt+Enter, bounds) is in
  Renderer (Cross-Platform)
- ⚪ Obsolete SkiaRenderer operations (BoundsChanged, SetSize)
