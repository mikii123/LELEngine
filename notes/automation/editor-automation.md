## Editor automation (EditorAutomation, CLI, window screenshots; 2026-10-26)

- The user wants AI to drive the editor natively (no MCP, no mouse simulation): `LELEngine.Editor/Automation`.
  `EditorAutomation` (public, static) is the C# API: windows (`GetWindows`, `OpenWindow`, `FocusWindow`,
  `CloseWindow`), `GetScreenshot(window, w, h, layout, viewFrames)` (also `EditorWindow.GetScreenshot(w, h)`), UI
  elements (`GetElements`, `Click`, `DoubleClick`, `OpenContextMenu`, `Input`, `Scroll`, `Key`, `TypeText`), actions
  (`GetActions`, `RunAction`, `ReserializeAllAssets`), scene and objects (`OpenScene` / `NewScene` with `UnsavedChanges`,
  `SaveScene(path)`, `FindObject` "A/B" / name / "#id",
  `Select`, `SelectAsset`, `DeleteAsset` (CLI `delete-asset`), `DescribeHierarchy`, `DescribeObject`, `GetField`, `SetField`, `Reparent`, `Rename`,
  `AddComponent`), `Play` / `Stop` / `Pause` / `Step` / `Undo` / `Redo` / `RefreshAssets`, console, waits
  (`NextFrame`, `WaitUntil`, `WaitForIdle`). Everything runs on the main thread between frames (`AutomationContext`,
  pumped by `EditorAutomation.Pump` from `MainWindow.OnUpdateFrame`); async code continues there.
- CLI: every editor (GUI or batch with `-listen`) serves a named pipe per project (`LELEngine.Editor.` + 16 hex of the
  SHA-256 of the lowercased project path; owner and ACL = the user, the client checks the owner). `LELEngine.Editor.Console
  [-projectPath P] -command <words...>` (everything after `-command` is the command), `-script file`, `-json`; exit 0 /
  1 failed / 2 no editor. `-command help` lists the commands (`AutomationCommands`). Screenshots default to
  `<project>/Library/Screenshots/`. Batch: `-batchmode -projectPath P -listen` serves until `quit [--save|--discard]`;
  `-executeMethod Type.Method` may return void / bool / int / Task / Task<T> (`string[] args` optional).
- Commands are actions, not UI (2026-11-19, the user, after a `menu` + `click "button:Reserialize"` lost its question
  twice: "it has to fire the ACTION, not the menu"; "everything has to fire like that"). The main menu's items are
  `EditorAction`s (`EditorActions.cs`; registered in `EditorApplication.Actions.cs`: path = menu path, `Run` the action,
  `Click` the menu's own click when it asks first, label / shortcut / enabled / ticked / separator). The menu bar draws them
  (`EditorActions.DrawMenu`; the hierarchy's Create Child draws the GameObject ones with `createParent`), automation runs
  `Run` (`EditorApplication.RunAction`; an editor script's [MenuItem] method is called at once): CLI `action <path>` /
  `actions [filter]` (`menu` / `menus` the same), `reserialize` (answers with the summary when the run ended). The menu
  pass that ran `DrawMenus` in a hidden ImGui context (`EditorMenu.List` / `Execute`) is gone; `EditorMenu` only draws.
  An action asks nothing and opens no window: what needs the user's word throws `InvalidOperationException` with the
  reason (the command fails with it): unsaved scene / prefab / tool documents for `scene new` / `scene open` / `quit` /
  File > New Scene / Close Project / Exit unless `--save` / `--discard` (`UnsavedChanges`, `SettleUnsaved`: checked before
  anything changes; prefab stages are left either way), Save Scene As (`scene save <path>`), `play` with a prefab that
  has unsaved changes and no Auto Save, a disabled action. Only commands acting on windows touch the UI (click, input,
  key, type, context, scroll, focus, screenshot, elements).
- `scene open` of a prefab (2026-12-05, found while setting up LOD groups in a batch editor): it opened any file as the
  scene (a prefab's document reads as one) and kept its path, so `scene save` wrote `Name.prefab.scene` next to the
  prefab and added it to the build's scenes. Now `scene open <file.prefab>` opens prefab mode, as a double click does
  (`OpenPrefab`; the scene stays under it, `--save` / `--discard` do not count), `scene save` there saves the prefab,
  and the reply names it ("Prefab Box.prefab"; `EditorAutomation.PrefabPath`); any other file than `.scene` is refused.
  Behind every path: `OpenSceneNow` opens only `.scene` files (`IsSceneFile`), `SaveSceneTo` writes no scene to a
  `.prefab` path or next to another existing file (`CanSaveSceneTo`; `scene save <path>` fails with the reason, Save
  As logs it). Checked on a scratch project's batch editor: a prefab opened, saved in place, a text file and a `.prefab`
  target refused, `scene save Scenes/Second` still writing `Second.scene`, no `.prefab.scene` anywhere.
- One command at a time (`AutomationServer.RunQueue`, a channel of every connection's commands in arrival order): the
  next starts when the one before has answered; before, connections ran in parallel and interleaved at their awaits. And
  commands start only `EditorAutomation.SettleFrames` (8) ticks after a project's load: in its first frames the windows
  restore and the editor drops the focus they took by appearing (`startupFocusFrames`: `ImGui.SetWindowFocus(null)`, which
  closes ImGui's popups, so a question opened then vanished: the 'button:... is not shown any more (its window is closed)'
  failure). Verified with scratchpad `autorel/stress.ps1` of session 0ec30c68: 8 fresh starts with the action as the very
  first command, 8 ran; a `status` sent 0.3 s into another client's `wait 120` answered after it; 20 clients at once all
  answered; actions, their refusals and `--save` / `--discard`; the File menu and the hierarchy's Create Child still drawn
  and clickable; batch `-listen` the same.
- Batch mode draws no UI at all (the user's call): `BatchEditor` makes `EditorApplication(hasUI: false)` in a hidden
  `MainWindow`, ticks it at 60 Hz without UI frames, waits for `IsBusy` (scripts, assets, settings, window restore,
  scene loads) to settle. UI elements and keys need the GUI editor (clear error in batch); screenshots and element
  lists work in batch through layout captures.
  Nothing renders between captures, so in batch play mode VFX graphs do not simulate (their simulation is the
  render's first pass): no particles spawn, age or are read back (`aliveParticleCount` 0, `isFinished` stuck where a
  capture's frames left it, Simulate When Visible graphs frozen). A capture's `--frames N` renders N times within one
  editor frame (no game step between). Checks of particles over time run on a built player (`exec=` hook, `hidden=1`,
  frame dumps; 2026-12-01).
- Screenshots are exclusive (only the asked window, nothing over it). `WindowCapture.Capture`: FrameCapture when the
  window is on screen at the asked size (re-renders its own draw lists from the last frame: the window, its child
  windows, popups / menus / tooltips opened from it, the dock host's tab bar clipped to it); else LayoutCapture (a fresh
  ImGui context sharing the owner's font atlas (`EnsureAtlasReady` first), the owner's ini with the window docked
  alone in a DockSpaceOverViewport, 4 frames, state and scroll copied from the owner, rendered to an FBO). Scene /
  Game views render their own image at that size (`viewFrames`). `--layout` forces the layout path. Pixels RGBA
  top-first, `SavePng`; `Anchors` = the elements with their rectangles in the image.
- Elements, not the mouse: `EditorGui` wrappers (`EditorGui.Controls.cs`: Button, Checkbox, Selectable, TreeNodeEx,
  BeginTabItem, BeginCombo, InputText*, CollapsingHeader, IsItemClicked, IsItemDoubleClicked, BeginPopupContextItem,
  ...) replace the raw ImGui calls in every editor file and record elements `kind:Text` per window (`TestAnchors`:
  "#2" for repeats; a hidden-label widget after a field's label column takes the label: `checkbox:Cast Shadows`);
  menus go through `EditorMenu` (`menu:Path`). `UIAutomation` invokes one by ImGui item id in its window and context
  for up to 4 frames: ImGui's own activation (NavActivateId etc. around that widget call: buttons press, text fields
  start editing with the text selected), click checks report it, context menus open, tabs get SetSelected. It works
  when the element is covered or its window is a tab behind another (focused first). Code acting on a release (the
  hierarchy row) must also accept `EditorGui.IsItemInvoked()`. New editor code: use the `EditorGui` wrappers, not
  raw `ImGui.Button` etc. Canvases (scene view picking, VFX graph, curve editor, audio timeline, UI Builder canvas)
  are not elements: use the actions (`select`, `set`, menus) there.
- Keys and text by play state (the user's call, 2026-10-31): `key` / `type` go to the game in play mode (playing or
  paused; a paused game reads nothing, as with the keyboard) and to the editor in edit mode, or with `--window W` /
  `--editor`; the answer says which ("Pressed Q in the game"). `--hold S` keeps the key down S seconds (at least a frame;
  NF's undock needs 0.7 s). Game side (`Automation/GameKeyboard.cs`): ImGui key names mapped back through
  `ImGuiController.MapKey`, the key held in `GameInputHost` (`SetKeyHeld`: down for the game whatever has focus, so the
  input actions see it) plus `Input.Input_KeyDown / KeyUp / TextInput` events (GetKeyDown, the game's UI); needs no UI,
  so batch play mode takes keys too. Verified on NF's station (GUI and batch): Q / E switch tabs one per press, U held
  1.2 s undocks (0.3 s does not), `--editor` leaves the game alone, edit-mode Ctrl+D duplicates the selection.
- Names as the inspector shows them (the user's call, 2026-10-26: every component's fields, the game's own too, as
  named in the inspector): an element is `kind:path`, the path built from scopes (`TestAnchors.PushScope`: the
  inspector pushes each component's title, `FieldDrawer.Header` its field (nested objects, lists, dictionaries),
  list rows their index, dictionary entries their key, materials their name; open combos (`EditorGui.EndCombo`
  pops) their own name) plus the widget's text (a hidden-label widget takes its line's label column:
  `input:Mover/Speed`, `input:Mover/Settings/Max Speed`, `input:Mover/Weights/1`, `input:Mover/Loot/gold/value`,
  `item:Mover/Mode/Fast`). A text equal to its scope's last segment adds none (`header:Mover`). Lookup
  (`TestAnchors.FindElements`): whole name, path, or the path's end at a `/` ("Speed"), newest drawing first, controls
  before the hooks' anchors (`row:`, `field:`) when no kind is named, whole paths before ends; several left = an
  error listing them. Value widgets (`EditorGui.DragFloat/2/3/4`, `DragInt/2/3/4`, `SliderFloat/Int`, `InputInt`,
  `InputFloat`, `ColorEdit3/4`, `InputText*`, `Checkbox`) record their value (`elements` prints `= value`) and take
  one: `input <element> <value>` = `UIAutomation.Action.SetValue`, parsed by `ValueText` ("1, 2, 3", "#FF8000",
  true), written after the widget, which then returns true and reads as edited and deactivated after an edit
  (`UIAutomation.ValueApplied` sets ImGui's LastItemData / DeactivatedItemData), so `InspectorContext.Track` makes
  one undo step per input. A slider is two elements: `input:Path` (the slider) and `input:Path/value` (its number
  field, see "Sliders" in `notes/editor/inspector-fields.md`): `click` the field, `type`, `key Enter` types as a person would. Combos: click, then the option's element. Verified 2026-10-26 on a scratch `Mover`
  component (float, int, string, bool, Vector3, Color4, enum, nested class, List, Dictionary, Transform): 10 inputs,
  values in the inspector, 10 undos back to the start.
- Editor scripts: `EditorGUILayout.Button / Toggle / TextField / Foldout / Popup / Tabs` (and `Field` /
  `PropertyField`) are elements; a raw `ImGui.Button` in a script window is not (by design: no hook into raw ImGui).
  `Popup(label, index, options)` (2026-11-12) is a drop-down after the label column: `combo:Label`, its options
  `item:Label/Option` while open (options may repeat: each is drawn under its own index id). `Tabs(id, index, labels)`
  is a tab strip (`tab:Label`) whose index the caller keeps (a serialized field, so a window opens on its last tab):
  ImGui owns which tab shows, so the strip is told (`SetSelected`) when the caller's index is not the tab it showed
  last, and when its ImGui state is new: not drawn the frame before in this context (first shown, behind another
  dock tab, or drawn in a screenshot's layout context), where ImGui would start on the first tab and hand index 0
  back. Verified in a script window with three tabs and ~20 drop-downs: CLI `click combo:X` + `click item:X/Y`,
  `click tab:Y`, layout screenshots in batch on the asked tab, the index kept over a script reload.
- Verify recipe (scratchpad `AutoProbe` of 2026-10-26: `ProbeWindow` + `AutoTest.Run`): GUI editor `project=P focus=0`,
  then the CLI: `windows`, `elements "Probe Window"`, `click "button:Press me"`, `input "input:Note" text`,
  `click hierarchy:Sphere` + `status`, `click "checkbox:Cast Shadows"` + `get`, `undo`, screenshots of covered
  windows; batch `-executeMethod AutoTest.Run` and `-listen` + `quit`. Start / stop test editors from the PowerShell
  tool (a Bash-run `Start-Process` hangs on inherited handles).
