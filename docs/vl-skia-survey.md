# What VL.Skia.Renderer.CrossPlatform has to match in VL.Skia (vvvv gamma 2026.8.0-0392)

Research from before the package; see the [README](../README.md) for what it does. Research from 2026-11-26; what came of
it is in [plan.md](plan.md). Since then Linux uses SDL 3, and Windows uses VL.Skia's own ANGLE render context with a
Win32 window of the package.

Read from VL.Skia.vl, VL.Skia.dll (net10.0 and net10.0-windows), VL.Core.Skia, VL.Core.Skia.Windows and VL.ImGui.Skia
of build 0392 (decompiled and parsed, nothing run). "Need" means what VL.Skia.Renderer.CrossPlatform should offer:
**must** for a first version, **nice** later, **no** not needed.

## The one structural finding

VL.Skia's GPU context is EGL/ANGLE on Direct3D 11 only. `VL.Skia.RenderContext` (VL.Core.Skia) is a sealed class built
around an `EglContext`, created per app and thread by `AppHostExtensions.GetRenderContextProvider` from an
`EglContextProvider`. Nothing in it can be replaced by a Metal or desktop-GL context. So everything that asks for
`RenderContext` fails on macOS and Linux: the Renderer, Renderer (OffScreen), the GPU video nodes, FromSharedHandle, and
the read-back helper for texture-backed images. VL.Skia.Renderer.CrossPlatform needs its own GPU context per app (Metal on macOS,
GL on Linux, ANGLE on Windows) and must pass it to layers through the public `CallerInfo.InRenderer(width, height,
surface, grContext, scaling)`, which is what layers actually use.

## Windows-only parts of VL.Skia

| VL.Skia node or type | What it does | Why it is Windows-only | Need | VL.Skia.Renderer.CrossPlatform |
|---|---|---|---|---|
| **Renderer** (Graphics.Skia) | Window for a Layer. Pins: Bounds, Save Bounds, Bound to Document, Dialog If Document Changed, Always On Top, Extend Into Title Bar, Input, Title, Title Bar Interaction Width, Color, Clear, Space, Show Cursor, VSync, Commands, Enable Keyboard Shortcuts, Enabled; outputs Form, ClientBounds, Render Time, Form Bounds Notifications | `SkiaRendererNode` / `SkiaRenderer` are WinForms forms (only in the net10.0-windows VL.Skia.dll), drawing through ANGLE | must | **Renderer (Cross-Platform)** with the same pins where they make sense. Form output becomes a window object of our own. Editor-only pins (Save Bounds, Bound to Document, Dialog If Document Changed) are not offered (yet) |
| **Renderer (OffScreen)** | Layer → SKImage without a window, with Mouse/Keyboard inputs forwarded to the layer | `OffScreenRenderer` uses `RenderContextProvider` → EGL/ANGLE | must | **Renderer (OffScreen Cross-Platform)**: Metal/GL/ANGLE, CPU fallback. Successor of VL.WebRenderer's LayerToImage |
| **RenderWindow (Upcoming Experimental)** | vvvv's newer window patch: full screen with Alt+Enter, cursor hiding, bounds back into the patch | Uses `System.Windows.Forms.Form` (FormClosing, ControlBox, BorderStyle, Cursor) and `SkiaRenderer`. Also the reason ~70 VL.Skia nodes need System.Windows.Forms (the stand-in) | no | Ask vvvv about its plans; borrow its behaviour (Alt+Enter full screen, bounds feedback) |
| SkiaRenderer operations (Advanced): **Mouse, Keyboard, TouchDevice** | The window's input devices as `IMouse`, `IKeyboard`, `ITouchDevice` | Implemented by `SkiaInputDevices` / `TouchMessageProcessor` from Win32 messages (VL.Core.Skia.Windows) | must (Mouse, Keyboard); nice (Touch) | Touch was then added on Windows (WM_POINTER) and Linux (SDL), trackpad gestures on macOS;  Devices from AppKit events / SDL events, plus the same notifications into the Layer (`layer.Notify`) |
| SkiaRenderer operations: **FullScreen, SetFullScreen** | Full screen on/off | WinForms form | must | NSWindow toggleFullScreen / borderless screen-sized window; SDL full screen |
| SkiaRenderer operations: **SetBounds, BoundsStream, BoundsChanged (Obsolete), SetSize (Obsolete)** | Move/resize, bounds changes as an observable | WinForms form, `FormBoundsNotification` | must (SetBounds, bounds output); no (obsolete ones) | Bounds input/output and a bounds-changed observable on our window object |
| SkiaRenderer operations: **VSync, SetVSync, RenderTime, Input, SetInput, Create, Update** | Settings and the render loop of the form | WinForms form + EGL swap chain | must (VSync, Render Time, Input); internal (Create/Update) | CAMetalLayer displaySyncEnabled; GL swap interval; timing per frame |
| SkiaRenderer operation: **SetForegroundWindow** | Bring the window to the front | Win32 | nice | NSWindow makeKeyAndOrderFront + activate; SDL_RaiseWindow |
| **FormBoundsNotification** (type) | Bounds change notification of the form | WinForms | nice | Our own notification type (or Rectangle observable) |
| **Show Cursor** pin | Hide the mouse cursor over the window | WinForms Cursor | must | NSCursor hide/unhide; SDL_HideCursor |
| **Always On Top**, **Extend Into Title Bar**, **Title Bar Interaction Width** pins | Window style | Win32 (`Win32CustomTitleBar`) | nice | NSWindow level / fullSizeContentView; SDL always-on-top flag |
| **Commands**, **Enable Keyboard Shortcuts** pins | VL command list and the renderer's shortcuts (full screen etc.) | Wired to the WinForms form | nice | Same shortcuts from our key events; Cmd+Q / app menu on macOS |
| **RenderContext / RenderContextProvider** (VL.Core.Skia) | Shared GPU context per app and thread, device-lost handling | EGL/ANGLE only, sealed, not pluggable | must (our own) | Own context provider per app: Metal (macOS), GL (Linux), ANGLE (Windows); device lost/recreate |
| **FromSharedHandle** | D3D11 shared texture → SKImage (Stride and other D3D interop) | Direct3D 11 + EGL | no (first version) | Later on macOS: IOSurface/Metal texture → SKImage (nice) |
| **VideoSourceToSKImage, VideoStreamToSKImage, SKImageToVideoStream** (VL.Skia.Video, `D3D11TexturePool`) | Video frames ↔ SKImage on the GPU | D3D11 textures through EGL | no (first version); nice later | macOS later: AVFoundation/CVPixelBuffer → Metal texture. Video in exports stays Windows-only for now |
| Read-back helper for texture-backed images (`Helpers`, used by image nodes) | Turns a GPU SKImage into a raster image | Makes `RenderContext.ForCurrentApp()` current → EGL | must (to avoid) | Planned then: hand only raster images to VL.Skia nodes. Built: Renderer (OffScreen Cross-Platform) outputs a GPU image (Result); a raster copy only with Readback on (Raster Image) |

## Already cross-platform: nothing to add

These work on macOS and Linux as soon as they get a canvas and a GRContext through `CallerInfo` (with the stand-in
System.Windows.Forms.dll for VL.Skia nodes that touch WinForms types, e.g. Arrow, Camera2D, Typeface (FromName),
ImageReader):

| Area | Examples |
|---|---|
| Layers and grouping | Group, Clear, ClientBounds, PerfMeter, Transform, WithinCommonSpace and the Spaces (DIP, Normalized, Pixels) |
| Drawing | Rectangle, Circle, Line, Path nodes, Paint, Shaders, Text, DrawImage, Layers from SKPicture |
| Imaging on the CPU | ImageReader/Writer, Resize, FromBytes, GifPlayer |
| Cameras and 3D | Camera2D, VL.Skia3d (Camera (Orbit), Axis, Grid, ...) |
| ImGui | VL.ImGui.Skia: ToSkiaLayer, Fullscreen Window, Add Fullscreen Window (no WinForms in VL.ImGui.Skia) |
| Input types | IMouse, IKeyboard, ITouchDevice and the notifications (VL.CoreLib): the types are cross-platform, only their Win32 implementation in VL.Core.Skia.Windows is not |

## Order for VL.Skia.Renderer.CrossPlatform

1. to 3. done: GPU context per app, Renderer (Cross-Platform) with input, full screen and bounds, Renderer (OffScreen
   Cross-Platform) with readback, touch.
4. Open: always on top, title bar, commands, bounds notifications.
5. Later: GPU video and shared textures on macOS.
