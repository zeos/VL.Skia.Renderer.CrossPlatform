# VL.Skia.Renderer.CrossPlatform: plan and status

The single record of what is decided, done and open. How things work: [development.md](development.md).

## Goal and names (decided)

Native, GPU-accelerated Skia windows and off-screen rendering for vvvv gamma on Windows, macOS and Linux, in the
editor and in exports; one console export per system, no WinForms. A package of its own, not part of VL.WebRenderer.

- Package: **VL.Skia.Renderer.CrossPlatform** (renamed from VL.Skia.CrossPlatform in 0.1.0-alpha.8, 2026-11-29, the
  ".CrossPlatform" style of the cross-platform packs; nothing was published under the old name, no alias). The GitHub
  repo is github.com/zeos/VL.Skia.Renderer.CrossPlatform (renamed 2026-11-29; the old URL redirects); the local clone
  folder on the Mac is still ~/VL.Skia.CrossPlatform.
- Nodes in Graphics.Skia: **Renderer (Cross-Platform)** (a Layer in a native window) and **Renderer (OffScreen
  Cross-Platform)** (a Layer into an SKImage on the GPU)

## Decisions

- No GLFW: AppKit through the ObjC runtime on macOS, SDL 3 on Linux (touch events, KMS/DRM), Win32 on Windows.
- One GPU context per app: Metal on macOS, EGL + GLES 3 on Linux, and on Windows VL.Core.Skia's own render context
  (ANGLE on Direct3D 11, the one VL.Skia uses: no second ANGLE, Result goes between renderers without a copy).
- Stock SkiaSharp 2.88.8 as vvvv ships it; Metal through the native functions and SkiaSharp's internal constructors.
- Windows: our own Win32 window in the editor too; the VL.Skia renderer-window fallback is removed (decided
  2026-11-27).
- Readback stays Off / Sync / Async (decided 2026-11-27).
- Touch cancel rule: every contact gets its TouchUp on cancel, capture or focus loss, hide and dispose, until VL has a
  TouchCancel (vvvv/VL.StandardLibs#728).
- 0 managed allocations per frame; GL only on the main thread.

## Status (2026-11-27)

| | Windows | macOS | Linux |
|---|---|---|---|
| Renderer (Cross-Platform) | works in the editor (vvvv 0399) and a win-x64 export | works in osx-arm64 exports (M1) | works in WSLg (linux-x64 export) |
| Renderer (OffScreen Cross-Platform) | ANGLE ring, readback Sync/Async | Metal ring, readback Sync/Async | GLES ring, PBO readback |
| Input | mouse, keys, text (incl. IME results), touch (WM_POINTER) | mouse, keys, precise scrolling, trackpad gestures | mouse, keys, text, touch |
| Pacing | catch-up, phase lock from DWM (not yet measured on a local display) | catch-up, phase lock, skip instead of wait | catch-up, no phase lock |
| Modal move/resize loops | frames keep running (1 ms waker) | frames keep running (run loop timer) | n/a |

Measured:

- macOS (M1, HowTo_Skia3D export, 28 s): frames shown twice 6–8 → 0–5, frames blocked in nextDrawable ~1000+ → 0,
  Update to screen 53–59 ms → 25 ms, mainloop interval 16.74 → 16.667 ms. Shader warm-up when the first window opens:
  ~50 ms with a warm Metal cache, 3–4 s once with an empty one.
- Windows (RTX 4070 Ti SUPER): win-x64 export 60.09 fps, no frame over 23 ms, update 0.16 ms (over RDP: the swap never
  waits, so catch-up and phase lock stay off there).
- Off-screen GPU time (test scene): M1 0.6–0.9 ms at 1080p, 1.3–1.5 ms at 4K; RTX (ANGLE) 0.3–0.5 / 1.3–1.6 ms.
- Linux in WSLg (not representative): 59.87 fps with catch-up, 59.69 without; SDL_GL_SwapWindow blocks in bursts.
- 0 bytes allocated per frame on all three.

## Open

Next session (after the pause of 2026-11-28):

- By hand in the editor: Bound to Document with Dialog If Document Changed and Cancel (the window stays open); Ctrl+1
  shows the patch.
- Mac: pull, run the tests and the test host; Cmd+T / Always On Top; the Mac code changed since 74da99f only in
  comments and unused selectors, a build and test run confirms it.
- Windows pacing at a local monitor: artifacts\export\win-x64-pacing\run-pacing.bat, then read frames.csv.
- NuGet package (item 9): an icon, then publishing (the author decides where and when).
- README hero image: docs/images/hero.png in the placeholder.

0. Mac audit of 2026-11-27: fixed and tested on the M1 (1af03c2, bdfba46): two windows (the pump waits while a
   deferred mouse-down is pending), Cmd+H (a hidden app's windows stay open; Hide, Hide Others, Show All in the app
   menu), autorelease pools (Metal context creation, Client Bounds, Refresh Rate, Show/Close), MetalTarget retires
   its ring and readback memory two frames late. Checked by hand in the HowTo_Skia3D export (export-fix8,
   2026-11-27): Cmd+H and Dock restore, Hide Others / Show All, Cmd+Q, minimize/restore, resize work. Two windows
   checked by hand in the tests/vvvv/Two_Windows.vl export (2026-11-27): works with a copied libcimgui. VL.ImGui
   ships no macOS cimgui: that export needed libcimgui.dylib copied next to the binary (without it the ImGui layer
   throws DllNotFoundException every frame). Lower items fixed (29f627f): Quit closes
   the windows open then, a window opened again stays open (--lifecycle checks it); a size the off-screen target
   cannot make (0 x 0, over 16384) is tried once per size, not every frame, and MetalTarget does not ask Metal for
   it (at 0 x 0 the validation layer asserts); window surfaces take their drawable texture's size. Kept: async
   readback makes a new SKImage per copy (252 B per frame, only with Readback on), since Skia caches GPU uploads by
   image id and an image's pixels must not change. Windows, Linux and shared low items fixed (2026-11-27,
   e8823c1..c4755fa): GlTarget and AngleTarget at 0 x 0 or over GL_MAX_TEXTURE_SIZE make no GL call and are tried
   once per size; FrameLog's exit handler goes once written; Linux: minimize/hide end touches, Dispose without a
   current context, text events of any length; Windows: the character hook goes with the last window, a drain that
   threw no longer ends the next one early; Log To Console per renderer; TestHost refuses options its system lacks;
   tests without desktop or load timing; resolver and WM_DPICHANGED tests; build.sh on arm64 hosts with a video driver
   check; a clear error for Linux RIDs without libSDL3.so; start.bat picks vvvv by version; frames.py on short logs;
   dead code. Left: the modal-loop waker thread lives for the process (one idle thread); end-to-end tests of the
   nodes (need an AppHost: the test host covers them) and export contents.
1. Windows: pacing on a local display (VL_SKIA_FRAME_LOG); a DPI or refresh rate change between screens; touch on a
   touch screen. (Two windows in a console export, title-bar clicks, close button, typing, drag and resize: tested by
   hand over RDP, 2026-11-27, tests/vvvv/Two_Windows.vl.)
2. macOS pacing: about one frame per 7 s still shown a vsync late with the phase locked (try other phase offsets,
   presentsWithTransaction, full screen, GPU completion); Max FPS 0 has 3 frames of latency (maximumDrawableCount 2);
   120 Hz ProMotion and Max FPS 50 on 60 Hz untested.
3. Linux pacing: a phase lock without presentation times (estimate vsyncs from blocking swaps) or skip instead of a
   blocking swap; measure on real hardware.
4. Raspberry Pi 5 (linux-arm64): export with and without a desktop (KMS/DRM), frame log there.
5. Renderer (OffScreen Cross-Platform): map the mouse onto a scaled or moved Result (a rectangle or transformation
   where Result is drawn; optionally drop events outside).
6. Help patch HowTo_OffScreen.vl.
7. macOS text input through NSTextInputClient (dead keys, input methods).
8. Later: touchscreen Macs (direct touch), raw trackpad touches (NSTouch) as touch notifications,
   title bar options.
9. A NuGet package: pack definition done (2026-11-28, docs/development.md, NuGet package), built locally into
   artifacts/pack and checked with a test project restoring it from there: publish for linux-x64 gets libSDL3.so,
   osx-arm64 and linux the stand-in, every RID the licenses, linux-musl-x64 stops with an error. Installed in vvvv 0439
   (0.1.0-alpha.2 in the global NuGet folder, 2026-11-28): the help patch opens from the package without errors, the
   dll loads from the package, the renderer window opens; vvvvc exports of a patch using it: win-x64 (runs, window
   opens), osx-arm64 (stand-in, libSkiaSharp.dylib, licenses), linux-x64 (libSDL3.so, libSkiaSharp.so, stand-in,
   licenses). The linux-x64 export ran in WSLg (GLES 3.1 Mesa on D3D12, 477 frames in 8 s at 59.9 Hz, no errors);
   the help patch with Version 0.0.0 still opens from source (start.bat way, no errors). The osx-arm64 export is
   on the Mac share as PkgTest-osx-arm64.zip and works on the M1 (the author, 2026-11-29). Not yet: an icon, publishing.
   0.1.0-alpha.7 (2026-11-29): the stand-in is left out of an export that has a System.Windows.Forms already (e.g.
   VL.WebRenderer's), so the two packages never clash; plain Skia exports on macOS/Linux get it from this package alone.
   0.1.0-alpha.8 (2026-11-29): renamed to VL.Skia.Renderer.CrossPlatform (package ID, assembly, namespace, .vl
   document, build targets, MSBuild properties VLSkiaRendererCrossPlatform*, log prefix); window title unchanged.
   Checked on the Mac: build, 243 tests, pack, dotnet publish osx-arm64 / linux-x64 against the package (stand-in,
   licenses, libSDL3.so, libSkiaSharp). Not yet: Windows editor load (start.bat), vvvvc exports, WSL.
   0.1.0-alpha.9 (2026-11-29): both renderers call VL.ImGui.CrossPlatform's ImGuiFontSwap.Check(root) after each frame
   when that package is loaded (soft call by reflection, no dependency, 0 alloc, VL_SKIA_IMGUI_FONTS=0 off); tested with a
   stand-in assembly, not yet with the real VL.ImGui.CrossPlatform in an export.
   0.1.0-alpha.10: when VL.ImGui.CrossPlatform is loaded but its Check does not bind, one warning names what was found
   (signature, assembly, load context).
10. VL.WebRenderer: its LayerToImage becomes a hidden alias of Renderer (OffScreen Cross-Platform).
11. vvvv: a branch for exporting VL.Skia on macOS/Linux is under way (forum.vvvv.org/t/25316); when it lands, check what
    it covers and drop the WinForms stand-in.
12. Cross-platform video is a separate package (FFmpeg for playback, AVFoundation for macOS cameras).
13. [integration] VL.Avalonia in Renderer (Cross-Platform), GPU accelerated on all three systems. AvaloniaLayer is a
    normal Skia layer: it draws and gets input as in VL.Skia's Renderer. Windows should work as there (the same ANGLE
    render context). macOS and Linux: Avalonia draws straight into our GPU canvas (the immediate path of the
    WebRenderer Avalonia spike), since its compositor path expects
    VL.Skia's GL context. Needs: VL.Avalonia multi-targeting net8.0/net10.0 (today net8.0-windows), HarfBuzzSharp
    natives for osx-arm64 and linux in exports, the DPI fix. Avalonia 11 matches SkiaSharp 2.88; Avalonia 12
    (SkiaSharp 3) would clash. One AvaloniaLayer per window. Upstream changes in January; a spike is about half a day
    (Windows editor, then a Mac export). Not tried yet (2026-11-27).
14. Always On Top (Create pin, a Channel<bool> as VL.Skia's; Ctrl+T, our addition, toggles it and writes it back; Windows topmost, AppKit floating level, SDL): tested on
    Windows and Linux (WSL), Ctrl+T checked by hand in the vvvv editor (2026-11-28); to check by hand on the Mac (Cmd+T,
    and that the window stays above others).
15. Commands (optional pin as VL.Skia's): the patch's commands first, then (Enable Keyboard Shortcuts) the renderer's own
    shortcuts and the editor's commands; Ctrl+1 / the editor's one-up key shows the patch. Not taken over: VL.Skia's
    Ctrl+2 screenshot and F2 perf meter. To check by hand in the editor (Ctrl+1, a command on a key).
    Ctrl+S does not save, as in VL.Skia's Renderer (checked in its compiled code, 0399 and 0439, 2026-11-28): the
    editor's command list holds only the quad menu's shortcuts (Ctrl+Alt+S Save All, Ctrl+N, Ctrl+O, windows, Quit);
    Save (Ctrl+S) is in the active document's menu, which only the editor's own windows handle. Ctrl+Alt+S saves all.
16. Save Bounds, Bound to Document, Dialog If Document Changed (Create pins as VL.Skia's, editor only): bounds go into
    the document a second after a move or resize (IDevSession.CurrentSolution.SetPinValue, DontCompile, not in full
    screen); closing the window closes the document (CloseDocumentOfNode), stays open if that is cancelled; on Windows
    and Linux (the editor is Windows). Checked in the vvvv editor (0439, 2026-11-28): bounds saved, closing
    closes the document; the dialog with Cancel and Ctrl+1 not yet.
17. ImGui scale on macOS and Linux: done in the package (DIP factor set at start to the primary display's scale,
    2026-11-29, docs/development.md). Upstream, for January (no issue or PR filed yet): VL.ImGui.Skia's ToSkiaLayer
    should take font atlas scale, ScaleAllSizes and ImGuiConversion from `caller.Scaling` per caller, and DisplaySize
    as ViewportBounds / Scaling, instead of `DIPHelpers.DIPFactor()`; then the package's workaround goes.
18. Public off-screen API `OffscreenSurface` for VL.WebRenderer (2026-11-29, docs/development.md): readback into the
    caller's memory, off the main thread on Windows (D3D11 readback thread) and macOS (Metal), GL pixel buffers on
    Linux; Renderer (OffScreen Cross-Platform) built on it. Tested on Windows and WSL; macOS (Metal readback thread)
    not run yet. Next: VL.WebRenderer's LayerToImage and layer recorder on it (item 10).

## History

- 2026-11-26: spike ([spike/](spike/README.md)): console exports run the mainloop on the main thread on macOS; AppKit +
  CAMetalLayer + Skia Metal at 60 fps on an M1. Survey of VL.Skia's Windows-only parts:
  [vl-skia-survey.md](vl-skia-survey.md).
- 2026-11-27: macOS window, input, pacing (9aa2e92), shader warm-up (68359a1), modal loops (b03f65e, 6c9b091),
  off-screen renderer (abeec8f), gestures; Linux with SDL 3 (b61527f export, b535ef3 pacing); src/ restructure into
  Common, Gl, Mac, Linux, Windows (0b81be2, de699c0); our own Windows path (2fba350), fallback removed (89207a9),
  keyboard in the editor (f234e09), HowTo_Skia3D keyboard into the off-screen renderer (1b223ed); audit fixes on
  Windows and Linux (7189780, d27dc0a, 5ae5ef4) and macOS (1af03c2, bdfba46).
