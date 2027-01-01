## Floating windows: a window out of the dock space is a window of the system (2026-12-18)

- The user's ask: every window or tab taken out of the dock should behave as in Unity: a small window of the system
  that goes to another monitor and maximizes, and docks back into the main editor the usual way (unlike the Audio
  Studio, a window of its own for good whose panels never dock into the editor).
- Dear ImGui's multi-viewports on the editor's main context (`ImGuiViewports`, enabled by `MainWindow.OnLoad` through
  `ImGuiController.EnableViewports`; not for `hidden=1`, not in batch mode; `viewports=0` keeps every window inside the
  main one). `ConfigViewportsNoAutoMerge`: every floating window is a window of the system, also over the main window;
  `ConfigViewportsNoDecoration` off: they have the system's frame (title bar, minimize, maximize, close, resizing).
  Popups and tooltips sticking out of their window get one without a frame (Dear ImGui's own rule); modal popups get
  one too (NoAutoMerge).
- The platform side is the engine's: each viewport but the main one is a `NativeWindow` with a graphics context shared
  with the main window's (as the Audio Studio's; on Vulkan a surface and swap chain of its own), an `ImGuiRenderer` of
  its own, swap interval 0. Callbacks are `[UnmanagedCallersOnly]` statics (one context of the process has viewports);
  the position and size getters go through cimgui's `PlatformIOSetPlatformGetWindowPos / Size` (Dear ImGui returns an
  `ImVec2` by value, which MSVC returns through a hidden pointer for a type with constructors). The monitors list is
  written into Dear ImGui's vector with its own allocator, read again every 60 frames.
- Frame: `MainWindow.OnRenderFrame` draws the main window's UI, then `ImGuiController.RenderViewports`
  (`UpdatePlatformWindows`, then each viewport's draw data into its window, presented at once), then the other windows
  of the editor. Every frame of the context must end with `UpdatePlatformWindows` (Dear ImGui asserts): the font atlas's
  first frame (`EnsureAtlasReady`) does too.
- On Windows the windows are owned by the main window (`GWLP_HWNDPARENT`) and lose `WS_EX_APPWINDOW`: above the editor,
  no button of their own in the taskbar, minimized with it. Shown without the focus (`NativeWindowSettings.FocusOnShow`,
  new): a window losing the focus lets go of its buttons in GLFW, which ended the drag that made the window. The system's
  close button asks Dear ImGui to close the windows in it (`PlatformRequestClose`); moves and resizes by the system come
  back as `PlatformRequestMove / Resize` (Dear ImGui's own are ignored for a frame).
- Input: every window's events feed the one context (`ImGuiController.AttachWindow`, an `InputSource` per window). With
  viewports the context's positions are the desktop's: the main viewport is the main window's content at its place, a
  move event adds its window's `ClientLocation`; while the mouse is in none of the windows (a drag past them all) its
  place is read from the focused window, as Dear ImGui's GLFW backend does. Cursor shapes go to every window.
  `ImGuiController.ToScreen` gives a desktop position for either case (the `logcamera` test hook).
- The game's input follows the Game window wherever it is: `EditorApplication` subscribes the game's handlers to every
  attached window (`WindowAttached / WindowDetached`), the mouse's game position is the desktop position minus the
  image's origin, and `GameInputHost` reads the keyboard, buttons, cursor state and warps from the window the Game window
  is drawn in (`GameViewPanel.ViewportId` -> `ImGuiController.WindowOfViewport`).
- ImGuizmo's own window ("gizmo", transparent over the whole main viewport: its default draw list) is pinned to the main
  viewport (`SetNextWindowViewport` before `ImGuizmo.BeginFrame`): on its own it became a window of the system covering
  the editor (found in the first run). The Scene view draws its gizmo into its own window's list (`SetDrawlist()`), so a
  floating Scene view shows it.
- Window captures (`WindowCapture`, `HeadlessUI`) copy the owner's flags without the viewports (laid out in one image);
  a capture of a window as the last frame drew it takes the draw data of the viewport it is in.
- File > Close Project closes the viewports' windows before the main window hides (`ImGuiViewports.CloseWindows`, Dear
  ImGui's `DestroyPlatformWindow` per viewport); they come back with their windows' next draw.
- Engine fix on the way: `NativeWindow` set GLFW's `Decorated` hint only for `WindowBorder.Hidden`, and hints stay for
  later windows, so a window made after a borderless one had no frame either. Every creation sets it now.
- Layouts keep floating windows as Dear ImGui writes them (`ViewportPos`, `ViewportId`): they come back as windows of
  the system at the same place after a restart.

## The user's corrections the same day

- The dock targets jittered on the dragged window only: Dear ImGui drew them on the target's and on the dragged window's
  viewport, and the system shows a moved window's new place and its new picture at different moments, so what stands
  still on the desktop but is drawn by a moving window jumps by each frame's move. Now `ConfigDockingTransparentPayload`:
  the dragged window turns see-through (`Platform_SetWindowAlpha`, GLFW's window opacity) and the targets are drawn on the
  target's window only (Dear ImGui's documented option for viewports that cannot be synced). Checked: mid-drag the
  Game window see-through with the targets on the main window under it, opaque again after the release.
- A drag on the Game view's image moved its window of its own (the image is no item: to ImGui a press on the window's
  empty space). `ConfigWindowsMoveFromTitleBarOnly`: a window moves by its title bar or tab only, as in Unity. Checked:
  a drag on the image leaves the window where it is, its title bar moves it.
- A maximized window of its own opened again unmaximized. `ImGuiViewports` keeps the maximized ones by the name of the
  ImGui window owning the viewport, with their place before (`layout.maximized.json` next to the layout, written when
  the layout is; dropped when the window goes back into the editor: docked or the main window's), and maximizes them
  again when they open (their place before set first, so restoring goes back there). Window states asked by the editor
  are applied before the next frame (`RequestState`, then `PlatformRequestMove / Resize`): changed in the middle of a
  frame, Dear ImGui cleared the requests the system's events made when it updated the windows, and kept the old size.
  Checked: the Game window maximized by its title bar's button, the editor closed and opened again: maximized; restored:
  back at 404,145 1214x774, the entry gone.
- Maximize On Play for a Game window of its own took the game back into the main window. Now it maximizes the window the
  Game window is in, and play's end restores it unless it was maximized before (`GameViewPanel.InOwnWindow`,
  `UpdateOwnWindowMaximize`); the editor's layout stays drawn. The Scene view's Maximize button does the same in a window
  of its own. Checked: play maximized the Game window (the editor's windows still drawn), stop restored it to its place.
  The Scene view's button not clicked in a run.
- Drag and drop between windows (2026-12-20, the user's report: assets and references could not be dragged between the
  editor's windows). Docked windows were fine; onto a window of its own a drag from the main window found no target, its
  label hidden behind that window. Without the platform's word Dear ImGui takes, of the windows holding the mouse's
  place, the one focused last; a window of its own is owned by the main window, so it stays above it whichever has the
  focus. After one press in the floating window and the next in the main one (where the drag starts) the main window
  counted as the upper one. A floating window never focused yet still worked, which hid it. Now the backend says which
  window is under the mouse (`ImGuiBackendFlags.HasMouseHoveredViewport`, `ImGuiViewports.UpdateHovered` before each
  frame: GLFW's `Hovered`, the system's hit test, right while a drag holds the mouse too; windows that let the mouse
  through left out). Checked with the real mouse, before (failing) and after: an asset from Project and an object from
  the Hierarchy onto slots of a floating window focused before, a reference from a floating window onto the docked
  Inspector's list, one click on a floating checkbox and its drop-down after a press in the main window, docking back.
  Not checked: two floating windows over each other, a second monitor, Linux. The Audio Studio and the UI Builder have
  ImGui contexts of their own: nothing can be dragged between them and the editor's windows (never could).
- Verified in the GUI editor on New Frontier (scratchpad `gui/` of session 371535107490: `start.ps1` with copies of the
  user's state files and `focus=0`, `tools.ps1` with real mouse input through `SetCursorPos` / `mouse_event` and screen
  captures; one 1920x1080 monitor, Vulkan on the 780M): the Console tab dragged out became a window "Console" owned by
  the editor, without a taskbar button; its maximize button filled the monitor's work area and the panel followed
  (1920x1009); restored, its title bar dragged onto the right dock's centre showed the dock targets and docked it back
  as a tab, the window gone; the Game tab dragged out, the window moved by the system's title bar, play mode in it: W
  held 1.5 s moved the player's ship 62 units, the reticle under the cursor; a restart brought the floating Game window
  back at its place. Not checked: a second monitor (none here), OpenGL, DPI scales other than 100 %, Linux / macOS
  (owner and taskbar are Windows only), modal popups and tooltips sticking out (each makes a window: its context, swap
  chain and renderer; a hitch on Vulkan not measured).

## Editor icon (2027-01-01)

- `LELEngine.Editor/LELEngine.png` is the 512 px artwork. Keep the Lelware symbol centred on both axes.
  `LELEngine.ico` contains 16, 20, 24, 32, 40, 48, 64, 96, 128 and 256 px versions with alpha.
  The editor project's `ApplicationIcon` embeds them in the assembly and both Windows executables.
- GLFW looks for a named `GLFW_ICON` resource. `EditorIcon` loads the large and small icons from the editor
  assembly once. `ImGuiController.AttachWindow` sets both on framed windows. The standalone import
  panel uses them on its Win32 window class. The player has its own build.
- Checked all ten resources against the ICO in both Release executables and the DLL. Two hidden GLFW
  windows (fixed and resizable, no graphics context) returned the 16 and 32 px handles via `WM_GETICON`.
  Both hidden progress windows returned the same pair from their Win32 class.
