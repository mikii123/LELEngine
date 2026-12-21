## Console, editor preferences, theme (2026-10-22)

- `Debug` records the caller's stack for every message (`Debug.SetStackTraceLogType(LogType, StackTraceLogType)`,
  Unity's None / ScriptOnly / Full; ScriptOnly drops System/Microsoft/OpenTK/Hexa/Silk frames), in every host since
  2026-11-19 (before, only with a `MessageLogged` subscriber). `Debug.Output` routes the text: the editor points it at
  the real stdout and takes the message from `MessageLogged`, so `ConsoleLog` never parses Debug text.
- Direct console writes (the engine's 70-odd `Console.WriteLine`s: `[ProbeGather]`, `[SDF]`, ...) get the writer's
  call stack too (`Debug.CaptureStackTrace(mode, skipCaller)`, skipping log writers' and System writer frames).
- Text logs show the stack at once (2026-11-19, the user's rule: "the editor's console hides the stack trace, but in
  CLI mode, in the logs in files and everywhere else logs must show the stack trace right away"). Every message is
  written out with its stack on the lines after it, the format of exception stacks: Debug's messages (an exception's
  own stack, else the caller's), direct console writes (`ConsoleLogWriter`, engine, `Mono/ConsoleLogWriter.cs`: a
  `TextWriter` over `Console.Out` that writes a message at a time, the lines one write completes, then the writer's
  stack as the first line's type records it; text bringing its own "   at" lines, such as an exception written whole,
  and empty lines as they are; `Flush` writes an open line without a stack), build diagnostics (their
  `   at file:line N`). `ConsoleLogWriter.Install()` in the player (after the Player.log tee, so not in the shader
  compile helper, whose stdout is its protocol), TestGame, batch mode (after the `-logFile` tee) and the editor's
  `RunEditor` (the project chooser too); `ConsoleLog` derives from it and takes its place (`ConsoleOutput`: the output
  under the installed writer while it is still the console's), adding the entries in `OnMessage`. CLI `console`
  (`ConsoleMessage.ToString`) and JUnit `system-out` print the stack under each message too; the console window's
  export and copy did already (`ToFullText`). Not touched: `Console.Error` (the CLI client's own errors, the helper),
  the CLI client's output, the benchmarks' report. Costs a stack capture (file and line from the PDBs) per message in
  players too, as Unity's logs.
- Only warnings, errors and exceptions since 2026-11-20 (the user's word: "daj tylko dla warningów i błędów", after a
  CI build's output in Forgejo, 15,874 lines of which 14,992 stack frames, crashed the browser). `Debug.WritesStackTrace(type)`
  (type != Log) decides for `Debug`'s text and for `ConsoleLogWriter` (the line's `TypeOf`: "[Warning]", "[Error]",
  "[Exception]", a "[Shader]" line with "error"); a plain message is written alone and its stack is not even captured
  unless someone keeps it: `MessageLogged` subscribers and `ConsoleLog` (`KeepsPlainStackTraces`): the editor's console
  still shows any message's stack on demand. NF's `-runTests -build` locally: 706 lines, 151 of them stacks (the 6
  warnings and errors), 510 test lines without one.
- Batch mode imports what waits before it runs anything (`BatchEditor.Run`: `ImportPendingChanges` while it waits for
  `!IsBusy`), as a CLI command does: a build the load asked for (tests older than the scripts) waited for a command that
  never came, so `-runTests` printed "No tests in this project" and exited 0 (found 2026-11-20 on New Frontier).
- Every entry is `ConsoleSource.Game` (a frame in the project folder, a diagnostic of a project file, or logged inside
  `ConsoleLog.BeginGame/EndGame`: play mode frames, the play scene's start, Step) or `Editor`. Preferences > Console >
  Editor messages hides the editor's plain messages (not counted either); its warnings and errors always show. The
  game's messages are filtered in the console window as before. The details' meta line names the source.
- `ConsoleLog` entries are `ConsoleEntry` objects (text, stack, type, time, play-mode frame, weak context reference so
  unloaded script objects can go, `Sticky` for script build diagnostics and the build's failure summaries: no Clear and
  no `MaxEntries` trim removes them, `ScriptDomain.OnBuildFinished` replaces them with the finished build's (they stay
  while a build runs), `ScriptDomain.Dispose` drops them). `RemovalVersion` tells the panel to rebuild instead of
  appending new rows.
- Compile errors of the game or editor scripts (`ScriptDomain.HasErrors`; test errors only unload the tests) block
  play mode and game builds (2026-10-30): play asked for while scripts compile (`ScriptDomain.IsCompiling`: a build
  running or waiting) waits for that build (`EditorApplication.IsWaitingToPlay`, the Play button lit, Ctrl+P again
  cancels; CLI `play` waits and fails on errors) and starts only without errors; the Build tab's button is disabled
  while compiling and fails at once with errors (`buildgame=` hook too). Batch `-build` already failed on them.
- `ConsolePanel` (Console Pro style): toolbar Clear + options (Clear on Recompile, columns, lines per row, source view,
  library frames, stack trace capture, copy / save shown messages to `Logs/Console-*.txt`, Preferences), Collapse,
  Clear on Play, Error Pause (these stay in the console, not in the Preferences window), type toggles with counts,
  search (regex / case / call stacks), Tags menu ([Tag] prefixes), custom filter chips (click toggles, Alt+click solo,
  right-click edit; matches tinted). Rows via a clipper; narrow consoles drop Time/Source columns. Two parts only
  (list, then the message with its call stack; no separate source pane, the user's call): stack frames with the
  code around their line inline (`SourceSnippet`, line ± `SourceContextLines`, default 1 = three lines, shared
  indentation removed; a preview: cut at the console's edge, no wrapping, no scrollbars, a click opens the line), shown for
  project frames and the frame the message opens, a click toggles it on the others. Everything else in a narrow
  console fits the width: list rows get two wrapped lines with "...", the message wraps, frames shorten the method
  and put the file on a second line. The details child has no horizontal scrollbar on purpose (with it, wrapping
  followed last frame's content width and kept the content wider than the window).
  Project frames bright, engine dim, libraries hidden, logging wrappers (`HiddenFrames` prefixes) skipped as the open
  target; lambdas / iterators shown as their method.
- A row's last line is filled to the column's edge before its "..." (2026-12-05, the user's report: "[Scripts]
  C:\Unity..." with the rest of the row empty). `ConsolePanel.Wrap` broke every line at the last space that fit and put
  the "..." after it, so a path with a space early ("Unity Projects") ended there. Now the last line cuts anywhere;
  the lines before it break at a space or after `\` / `/`, inside a word when that would leave the line less than two
  thirds full (`Break`). Verified by batch-editor screenshots of a build warning's row at 420 / 700 / 1000 / 1400 px.
- `SourceFiles` + `CSharpLexer`: frames' files (cached, reloaded on change), C# highlighting with line states for
  multi-line comments / strings; double-click opens the line. `ExternalScriptEditor` opens files at a line (Auto: Rider, Visual Studio,
  VS Code where they install; Custom with `$(File) $(Line) $(Column) $(ProjectPath) $(SolutionPath)`); script assets
  opened from the project panel and inspectors go through it too.
- Since 2026-12-21 what belongs to a project (Toggles, Play Sessions, Cache Server, the layout, the windows open, the
  hierarchy's folding and hidden objects, the scene view's camera) is in the project's `UserSettings/`, never committed:
  `notes/editor/user-settings.md`. The paths below are where it was before.
- `EditorPreferences` (`%APPDATA%\LELEngine\Editor\preferences.json`, outside projects): Theme, Console, External
  Tools, Toggles (the windows' toggles by name: `EditorMenu.Toggle`, `GetToggle` / `SetToggle`); saved 0.4 s after `MarkChanged`, re-read when another editor changes the file. Automated runs use defaults and
  save nothing unless `preferencesfile=path`. Edit > Preferences... is `PreferencesWindow`; since 2026-12-18 the editor
  scripts' own sections follow its list after a line (`[SettingsProvider]`, `EditorPrefs`: "Preferences sections" in
  `notes/editor/editor-scripts.md`).
- `EditorStyle`: presets Dark / Midnight / Light / Classic, editor colors `EditorColor` (Warning, Error, Link, Code*
  ...) plus every ImGuiCol overridable by name, text size via `style.FontSizeBase`. `ImGuiController.ApplyStyle`
  re-applies it per window when `EditorPreferences.ThemeVersion` changes (Audio Studio adds its own style on top).
  Monospace font per context: `EditorFonts.PushMono(size)` (Consolas / Cascadia Mono / ImGui default).
- A new selection, wherever it comes from (a scene view pick, a field, the CLI), unfolds its parents in the hierarchy
  and scrolls its row to the middle when it is out of view (2026-11-08, the user's ask; `HierarchyPanel.revealSelection`,
  the same unfolding as an object field's ping, no flash); the highlight is the row's selection. Verified: selecting
  Flight's Game UI/Preview Stage/Preview Camera Root/Preview Orbit/Preview Camera with the list scrolled to its end
  unfolded the four parents and brought the row into view.
- Play mode's loaded scenes (2026-12-13, the user's report: after a Single load nothing showed of the objects kept in
  DontDestroyOnLoad, nor that scene): the Hierarchy listed only the active scene (`editor.Scene` is
  `SceneManager.ActiveScene`). Now in play mode (not in prefab mode) every other loaded scene follows it under its name,
  as in Unity, its objects edited as the active scene's (the user: it is a scene like the active one; a read-only
  first version was dropped): selection, inspector, rename, drag and drop (a drop under another scene's object moves
  it into that scene: `Transform.SetParent`), Duplicate (into the original's scene), Delete. A selection in any of them
  is revealed. The CLI's `hierarchy` lists them the same way ("Scene DontDestroyOnLoad"). Verified through the CLI's
  `hierarchy` after a Single load in batch play mode; the Hierarchy panel itself not seen (batch mode draws no UI).
- A selected object a game script destroys is no longer selected (`EditorApplication.Selected` is null once it is dead,
  2026-11-10; Unity's Selection does the same). The editor is not null-check woven, so before it stayed selected in
  play mode and the scene view's gizmos asked it for components: `ObjectDestroyedException` inside a CLI screenshot's
  capture (`SceneViewPanel.RenderCapture` -> `DrawGizmos` -> `VisualEffectInspector.DrawGizmos`), then ImGui's "Missing
  End()" assert ended the process. Found by a game test that killed the ship whose child was selected; verified with
  the same run (kill, then `screenshot Scene`: no exception).
- Temporary and read-only objects (2026-11-14, the user's ask: a scene's storm showed a fold arrow over nothing, its
  script's lights and bolts being `HideAndDontSave`; "show them, as non-editable temp objects"): a row's arrow counts
  only children the hierarchy lists (`TempObjects.HasVisibleChildren`).
  `HideFlags.DontSave` (on the object or a parent) shows dimmed with a "temp" tag at the row's right end and a tooltip;
  new `HideFlags.NotEditable` (4; `DontSaveAndNotEditable` for a script's own helpers) is shown but never changed by the
  editor: inspector values, header (name, active, layer), component toggles and materials disabled (headers still
  fold; no component menu, no Add Component), a note under the header; hierarchy rename / drag / drop / Duplicate /
  Delete / Create Child off; no transform gizmo, collider handles take no drag; `DeleteSelected` / `DuplicateSelected`
  refuse with a warning; automation `rename` / `set` / `reparent` / `addcomponent` throw (`TempObjects.RequireEditable`).
  Scripts change such objects freely. Verified on a game's scene: the storm's eight flash lights listed under it,
  tagged, the inspector disabled, CLI rename / set refused, a Delete from the context menu refused and logged.
- Scene visibility (2026-11-19, the user's ask: the eye beside an object in the hierarchy; Unity's): a column at the
  hierarchy's left (`HierarchyPanel.DrawVisibility`, element `button:Visibility <name>`); a click hides the object and
  everything under it in the scene view or shows them, Alt + click the object alone; a closed eye on hidden objects, a dim
  eye on one with hidden objects under it, an open eye on a hovered row; row menu "Show All in Scene View". The scene view
  draws nothing of a hidden object and its clicks and navigation depth go through it; the game view, play mode's game and
  builds draw it as always. Engine: `Renderer.HiddenObjects` (`Func<GameObject, bool>`, null = none; `RenderContext.Hides`):
  `Partition` leaves the renderers out of every list (drawing, shadows, GI, GPU scene), trails and custom renderers
  (`TransparentPass`), clouds (`VolumetricRuntime.Collect`, `VolumetricMedia`) and effects (`VfxInstance.Owner`) are
  skipped; only the scene view's renderer gets a filter (`SceneVisibility.Filter`, also its sized captures). The state is
  the user's view, not the scene's data: `SceneVisibility` keeps object ids per project and scene / prefab in
  hierarchy.json (`HierarchyExpansion` entries have `Hidden` beside `Expanded`), no undo, the scene is not dirtied; a new
  scene keeps its hidden objects when first saved. Verified on a scratch project by CLI (`click "button:Visibility Cube"`,
  sized screenshots): the cube and its shadow gone from Scene, still in Game, in play mode too; a parent hid its child,
  shown again; the dim eye; kept over a restart (`hierarchyfile=`); the scene not dirtied. Not checked by a run: Alt + click
  and the hover eye (no CLI modifier or hover), effects, clouds and trails hidden (same check as the meshes).
- Reordering in the hierarchy (2026-11-22, the user's ask: only re-parenting was possible, the order is wanted for
  readability). As in Unity: an object dragged on to the upper 30 % of a row goes in front of it, the lower 30 % after it
  (an unfolded row's: in front of its first child), the middle under it (as before), the empty area below the rows makes
  it the last root (it only un-parented before; in prefab mode the prefab root's last child, and in front of / after the
  prefab root's own row means its first / last child). A green line with a small circle at the level it goes to shows
  where (drawn after the rows, `DrawDropMark`), a frame the row it goes under. A selection moves together in the
  hierarchy's order. One undo step ("Move X" within its parent, "Re-parent X" otherwise), nothing when it stands there
  already. Logic in `EditorApplication.MoveObjects(objects, parent, before, reorder, refuse)` (`EditorApplication.Hierarchy.cs`,
  also automation's): the rules the drop had (the prefab stage's root, an instance's own objects, read-only objects,
  into its own subtree), and under an object of a prefab instance the added objects stand after the prefab's own: a saved
  scene makes the instance's objects first and puts the added ones under them after, so an added object between the
  prefab's would not stay there (the drop goes after the last own child with a warning; the CLI fails instead). Engine:
  `Transform.GetSiblingIndex` / `SetSiblingIndex` work for root objects too (the place among the scene's roots: the
  roots' order is the scene's object list, `Scene.GetRootIndex` / `SetRootIndex`; -1 and a no-op before), plus
  `SetAsFirstSibling` / `SetAsLastSibling`. Saved as it is (documents are written in hierarchy order). CLI: `reparent
  <object> <parent|none> [index]`, `reorder <object> <index|first|last>`. Verified on a scratch project in a batch
  editor (scratchpad `order/` of session 47efe346): roots and children by CLI, undo / redo, save and reopen, a no-op that
  does not dirty the scene, a probe through `MoveObjects` (two objects into a parent before a third, two siblings moved
  together, a selection with one inside the target, a drop on its own place and on its own parent, a prefab instance:
  an added object kept after the prefab's own over a save and reopen, an instance's own object refused). Not run: the
  drag itself in the GUI editor (no CLI drag), the line's look.
- The same places for a prefab or model file dragged from the Project panel (2026-11-22, the user's go-ahead): the rows'
  zones and the line as for objects (`HierarchyPanel.PlaceOnRow`; only files the hierarchy instantiates show a mark),
  `InstantiatePrefab(path, parent, position, before)` / `InstantiateModel(path, parent, before)` put the new instance in
  front of `before` (an instance's own children first, as above). And Duplicate (Ctrl+D) puts each copy right after its
  original, as in Unity (it went after the last sibling; a copy of an instance's own object goes after the prefab's own,
  with the warning). Verified in the batch editor: Duplicate of one and of two objects (the copies, by id, after their
  originals; undo / redo), a probe: a prefab in front of a root and of a child, a model in front of a first child, a
  prefab under an instance in front of its own object (after them, warned), an instance's own object duplicated; the
  scene saved and reopened the same.
- A double click on a hierarchy row frames the object in the scene view, with or without children, and never folds
  it: only the arrow folds (2026-11-19, the user's ask; no `OpenOnDoubleClick`, and a double click on the arrow, which
  toggles twice, frames nothing).
- Hierarchy folding (2026-10-24): rows start folded; `HierarchyExpansion` keeps the unfolded rows (`Expanded`) per project folder + scene / prefab path
  (object ids) in `%APPDATA%\LELEngine\Editor\hierarchy.json`, never in the project; saved 0.5 s after a change and
  in `SaveEditorState`. Automated runs read it and save nothing unless `hierarchyfile=path`. The editor has no
  `exitseconds=` (that is TestGame's): use `exitframe=`, and keep it small: New Frontier's Flight scene runs far
  slower than 1000 fps in the editor (a script reload with the leak check finished well within 2000 frames;
  `exitframe=30000` ran for minutes). Always `WaitForExit(timeout)` and stop the process on a timeout.
- Scene open last and Edit > Reload Scripts On Play are the user's, per project folder in `%APPDATA%\LELEngine\Editor\windows.json`
  (`WindowStates.LastScenes` / `ReloadScriptsOnPlay`, saved with the window states), not in Project.json (2026-10-27).
- Automated runs read the user's `layout.ini` (and the other windows' ini files) but never save them
  (`ImGuiController.ReadOnlyLayouts`), and their projects stay out of `recent.json`: a test that docked the console
  elsewhere once moved the user's real console. Since 2026-11-08 they never write the user's `Library/EditorState.json`
  (scene camera) or `windows.json` either (`EditorStateWritable`, `WindowStatesWritable`): runs that placed the camera
  for a test moved the user's. Files of their own: `layoutfile=`, `editorstatefile=`, `windowsfile=` (with it the run
  also restores the windows from that file at start, as the user's editor does); tests copy the user's files there.
- Each dock's front tab survives a restart (2026-11-08, the user's report: Console and Inspector share places, the wrong
  one came to the front): the layout records each dock node's `Selected` tab, but ImGui writes the ini only when a window
  moves or resizes, so `EditorApplication.TrackFrontTabs` writes it (`ImGuiController.SaveLayout`) half a second after
  the set of front windows changed, and `SaveEditorState` at close (no longer only ImGui's own save in `DestroyContext`).
  At start every window focused itself as it appeared (ImGui focuses appearing windows), in drawing order, and the last
  docked one, Console, brought its tab over the saved one: the first UI frames of a project drop that focus
  (`startupFocusFrames`). Tab ids in the ini are ImGui's hash of "#TAB" seeded with the window's id, CRC32C since
  ImGui 1.92 (Project 0x9C21DE82, Console 0xEA83D666, Inspector 0x36DC96AB, Lighting 0x29B5A1D1, Scene 0xE601B12F,
  Game 0xD1EB2482, Hierarchy 0xBABDAE5E). The user's `layout.ini` had not been written since 2026-10-22 although their
  editor (Editor.cmd, Release) wrote it when reproduced: not explained, and no longer depends on ImGui's exit save.
- A tab nobody chose came to the front at random (2026-12-20, the user's report: the Test Runner while switching
  windows). Dropping the focus windows took by appearing left Dear ImGui's focus order (`WindowsFocusOrder`) as it was
  built: the window drawn last, the Test Runner, was its last focused one after every start and every return from a
  maximized window (Maximize On Play). Whenever what had the focus went away without a click on another window (a menu
  closed with Escape was enough), ImGui gave the focus to the top of that order and with it the dock's front tab.
  Taking the front tab out of a dock showed it too: ImGui picks the tab with the latest `LastFrameSelected`, which the
  start had given to it. `EditorApplication.DropAppearingFocus` (both places of `startupFocusFrames`) now also ranks
  the tabs in front above the hidden ones and forgets the hidden tabs' `LastFrameSelected`. Checked with the real mouse
  on copies of the user's files: before, File menu + Escape after a start brought the Test Runner over the Inspector;
  after, the front tabs stay through the menu, another program and back, a floating window opened and closed, play
  maximized and stopped, then menu and program again; the Inspector taken out leaves the Console in front; a script
  window docked behind the Console stays behind it through a script reload. Not checked: the Scene window's Minimize.
- Maximize On Play (2026-11-17, the user's ask; Unity's): a checkbox in the Game window's toolbar row (above the image:
  the game's height is the rest), kept in the preferences' toggles (`Game/Maximize On Play`, `GameViewPanel.MaximizeOnPlay`).
  While the game plays or is paused the Game window is drawn as a window of its own ("Game###GameMaximized": undocked,
  unsaved, fixed over the main viewport's work area, so the menu bar with Play stays) and `DrawUI` draws no other window
  (the scene view is `Hide()`n: no render; script windows keep their Update without GUI; deferred work and modals still
  run); the docked "Game" is simply not submitted, so the layout never changes. Back in edit mode every window appears
  again and ImGui focuses each in turn (Console took its dock's front tab): the start's focus drop (`startupFocusFrames`)
  runs again. Verified on New Frontier's Flight (`preferencesfile=` with the toggle, `playframe=`, `stopframe=`,
  `screenshotframe=`): full-size game while playing, the layout and front tabs before and after identical. A
  `SetCursorPos` with no item after it (the toolbar's gap while the scene loads) is ImGui's assert, 0xC0000409.
- Scene window Maximize / Minimize (2026-11-18, the user's ask): a video player's full screen button at the right end of
  the Scene toolbar (corners out: `button:maximize`; corners in: `button:minimize`; `Icon.Maximize` / `Icon.Minimize`). A
  right-click menu on the tab came first; the user wanted the icon instead. `SceneViewPanel.Maximized` draws the window as
  Maximize On Play draws the Game window ("Scene###SceneMaximized", `IEditorPanel.ImGuiName` then names it, so `windows`,
  `elements`, `click` and screenshots find it) and `DrawUI` draws no other window (`GameView.Hide()`: no render, no game
  input). Play switches to the game (the user's correction: Unity would keep the Scene maximized): `EnterPlayMode` sets
  `Maximized` false and the Game window takes the focus (its tab in front) once the windows are back; with Maximize On
  Play the maximized Game takes over at once. After Minimize the start's focus drop runs, then the Scene window takes the
  focus (`focusAfterRestore`; `restoreFocusTo` = "Game" for Play's restore). Maximized during play (Maximize On Play off)
  it covers the Game window. Kept in windows.json (`Maximized`, set after the project's load), cleared by Reset Layout
  and by closing the window.
- Scene toolbar (2026-11-18, the user's ask: "the toolbox as icons, not text" and a lower row): Move / Rotate / Scale and
  Local / World are `EditorGui.IconButton`s drawn as Unity's icons (`Icon.Move` cross of arrows, `Rotate` arc, `Scale` box
  with an arrow, `World` globe, `Local` cube; tooltips name them and their keys); element names stay `button:Move` etc.
  The row pushes `FramePadding` (4, 1): 19 px buttons instead of 23, 2 px above. Always Refresh and Nav stay checkboxes
  with text (Unity keeps them out of its tools too).
  - `TestAnchors.CurrentWindowId` read the window through `ImGuiP.GetCurrentWindow()`, which sets `WriteAccessed`; after
    that ImGui's `IsItemHovered` refuses the title bar / tab item `Begin` leaves, so `BeginPopupContextItem` right after
    `Begin` (a tab's context menu) never saw the mouse once an element was recorded. It reads the context's
    `CurrentWindow` now.
  - `VolumetricMediaPass` kept the last frame's clouds through `ReleaseSceneReferences`: a view that drew no frame (Game
    under the maximized Scene, or behind its tab) held the old scene and scripts after the play reload ("unloaded after
    all, 26.8 s"). Cleared now ("unloaded (5 GC passes)").
  - Verified on New Frontier with copies of the user's state files (scratchpad `maxscene/` of session 0ec30c68:
    `start.ps1`, `input.ps1` with SendInput at absolute positions, `stop.ps1`): Maximize / Minimize and the tool buttons by
    real clicks (one Minimize click of the first run did nothing, not reproduced in 5 more), `windows` before and after
    identical, a real click on Play while maximized (layout back, Game tab in front; with Maximize On Play the maximized
    Game), a restart opens maximized, screenshots
    of the maximized window (live and laid out at a size), the user's files unchanged.
- The editor crashed when exiting after a transform gizmo drag (access violation in cimguizmo.dll at 0x33914 / 0x33923;
  WER logged 50 of them on 2026-11-02 and the user's on 2026-11-08): cimguizmo.dll links its own copy of ImGui, whose
  context pointer (`ImGuizmo.SetImGuiContext`) still pointed at the destroyed context, and ImGuizmo's static buffers
  were freed through that copy's `MemFree` at process exit, which reads the context. `ImGuiController.Dispose` points
  ImGuizmo at the current context (null) after `DestroyContext`. Reproduced and verified with `ldrag=60;sceneview@0.5,0.5;150,0`
  on a scratch project's cube (exit code 0, no WER event); look in the Application event log (Id 1000) for crashes the
  user did not mention.
- Test hooks: `log=N;Type;text` (nested calls, Exception with an inner cause), `consoleselect=N;text`,
  `preferences=N;Section`, `dockwindow=N;Window;Target` (dock next to another window, e.g. Console;Inspector for a
  tall narrow console), anchors `console:row`, `consoleframe:i`, `consolefilter:Name`, `preferences:Section`;
  `focuswindow=N;Name|M;Name`, `logfronttabs=N|M` (`[Test] Frame N front tabs: Hierarchy|Scene|...`), `logdocks=N|M`
  (each docked window: submitted, dock, tab id, front, the node's and tab bar's selected tab).
