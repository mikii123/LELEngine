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
  `<project>/Library/Screenshots/`. Batch: `-batchmode -projectPath P -listen` serves until `quit [--save|--discard]`
  and its process then ends, however it was started (a console window of its own waits for a key only when a person
  opened it from the desktop: `ConsoleHost`, "Found on the way" in `notes/profiling/play-sessions.md`);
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
  `MainWindow`, ticks it at 60 Hz without UI frames (since 2026-12-19 a command on its way does not wait for that
  clock: "Commands at once" below), waits for `IsBusy` (scripts, assets, settings, window restore,
  scene loads) to settle. Screenshots work in batch through layout captures; elements, clicks and inputs through the
  windows' code run on demand (below, "UI commands in batch mode"); keys and text to the editor's windows need the GUI
  editor (a clear error in batch; keys to the game work).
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
### UI commands in batch mode, invoke, create, rotations, curves, gradients, copies' names (2026-12-11)

- The user's ask (2026-12-11), after an agent wrote a one-off editor script and then menu actions in an editor
  script instead of using the automation ("po chuj mamy te automatyzację, skoro i tak wolisz napisać skrypt?"): the
  gaps the agent named, fixed in the automation: (1) batch mode could not click or set UI elements, (2) no way to call
  a component's method, (3) `set` took a rotation only as Euler degrees (a quaternion "x,y,z,w" was read as degrees,
  silently), (4) no value syntax for curves and gradients, (5) no command making an object under a parent, and copies
  kept their original's name. Also the user: clicks go by the control's id, never a position, so why draw at all? In
  ImGui a control has no object to call: what a click does is the code around the widget (`if (Button(...)) ...`), run
  only while its window's code runs. So batch runs the code, nothing is rendered.
- `Automation/HeadlessUI.cs`: in batch mode the UI commands (`elements`, `click`, `double-click`, `context`, `input`,
  `scroll`) run the docked windows' code for a few frames right then (between editor frames, from the command), in an
  ImGui context of its own: NewFrame, every open docked window's `Draw` (Scene and Game views only when a command names
  them) plus any window a command named (opened for those frames), EndFrame: no `Render`, no draw data, nothing on
  screen, no input (elements are activated by id as on screen: `UIAutomation`, `Invoke(nint context, ...)`). The context
  lasts (a combo opened by one command is open for the next), shares only the editor's fonts and style (the editor's
  own context, layout and layout file are never touched), has no ini. `InvokeResolved` / `Input` ask, run 2 frames
  (the element answers in its frame; the next tick resolves the request), then 1 more after the answer (what the click
  opened gets drawn and recorded). Windows float at (0, 0), as wide as their capture size and 16384 tall (the display
  4096 x 16384): ImGui does not submit a clipped widget (`ItemAdd` false), and a clipped combo submits no popup, so the
  popup of a combo far down the inspector closed the frame after it opened (found with a log of the popup stack: the
  combo was active only in the frame its activation unclipped it). Windows with an OS window of their own (UI Builder,
  Audio Studio) are refused in batch. `ChooseOption` closes a left-open combo with `HeadlessUI.ClosePopups` there
  (Escape in the GUI). `EditorAutomation.Shutdown` destroys the context.
- `invoke <object> <Component.Method> [args]` (`EditorAutomation.InvokeMethod`): a public instance method of that name
  taking as many arguments (optional ones may be left out; overloads tried in order of their parameter count), each
  argument parsed as `set` parses values, the component recorded first (`Edits.Begin` / `RequestCommit`: one undo
  step, as `set`); prints the result (`DescribeValue`). What an inspector's button does without its inspector.
- `create <name> [--parent <object>] [Type ...]` (`EditorAutomation.CreateObject`, through `EditorApplication.CreateObject`:
  one undo step, selected): under the parent at its origin (none: the scene's roots at the world's origin, in prefab
  mode the prefab's root), the components added and reset. ("GameObject/Create Empty" stays the menu's: a root object
  where the scene view looks; `create` first did the same for a root, which a scripted scene does not expect.)
- Asset references (2026-12-12, the user's ask after `set` refused one): a field of an asset type (any `EngineObject`
  but a component or a game object: a ScriptableObject, material, mesh, ...) takes the asset's project path
  (`Data/Thing.asset`, a sub-asset after '#'), loaded as its type (`AssetDatabase.Load`); a path with no such asset is
  an error naming it; `null` clears. `get` / `set` also take a ScriptableObject asset in the object's place
  (`set Data/Thing.asset Field value`, or `Class.Field`): one undo step, the file written as the inspector writes it
  (`AssetFieldTarget`). Scene files are assets too (`notes/assets/scene-asset.md`). Verified in a batch editor on a prefab: two ScriptableObject fields set, `get`
  printing them, the file holding their guid and path, a wrong path's error.
- Values (`EditorAutomation.ParseValue`, `ValueText`): a rotation is 3 numbers, Euler degrees X, Y, Z as the inspector's
  Rotation (`Quaternion.FromEulerAngles`: q = qX * qY * qZ), or 4, a quaternion x, y, z, w (normalized); a wrong count
  is an error. Curves "time:value; ..." (smooth: ClampedAuto), "time:value:linear|constant|clamped",
  "time:value:in:out[:broken]" (`ParseCurve`); gradients "time:color; ..." with the color "#RRGGBB[AA]" or "r,g,b[,a]"
  and its alpha the key's, or "colors t:c; ... | alphas t:a; ..." when their times differ, "| fixed" / "| perceptual"
  (`ParseGradient`). `get` and `inspect` print rotations as "x, y, z, w (Euler X, Y, Z)" and curves and gradients in
  that syntax (`EditorAutomation.DescribeValue`, `ValueText.CurveText` / `GradientText`): what get prints, set takes.
- Copies' names (`EditorApplication.DuplicateSelected`, `CopyName`): as Unity, "Name (1)", the first number free among
  the siblings ("Name (2)" for a copy of "Name (1)"); copies kept the original's name before. The GUI's Ctrl+D too.
- A game's editor script whose buttons should be reachable uses the elements' API (`EditorGUILayout.Button`, `Popup`,
  `EditorGui.*`), not raw `ImGui.Button` / `BeginCombo` (by design not elements): a preset menu drawn with a raw combo
  cannot be clicked from the CLI in either mode; `EditorGUILayout.Popup("Apply Preset", -1, options)` and `Button` can.
- Verified on a game project with a batch editor (`-listen`, a new scene): `create` with a component and a child under
  it; `elements Inspector` listing the component's fields and its custom inspector's preset combo (far down: y 1684);
  `input "Apply Preset" <option>`, `click combo:...` then the option (the options listed by `elements` while it is
  open), `undo`, an unknown option's error with the options; a custom inspector's button (its effect seen through
  `get`); `input` of a float field; `invoke` of a method taking an enum and its `undo`, of one returning a float (printed),
  the errors of a wrong enum name and a missing method; rotations both ways and a wrong count; curves and gradients
  set and read back in their syntax (broken tangents, separate alpha keys, fixed mode), a bad curve's error; three
  copies named (1), (2), (3); a hierarchy row's context menu and its Delete; `scroll` in batch; Ctrl+S to the editor
  refused with the reason. Not checked: the GUI editor (its paths changed only in where the context comes from),
  double-click in batch.
- A double click presses the widget once (2026-12-11, found opening a project panel's folder from the CLI: "does
  nothing on a double click"). It answered only where the code reads clicks itself (`IsItemClicked`, the hierarchy's
  rows); a selectable whose double-click check sits inside `if (Selectable(...))` (the Project panel's folders and files)
  was never pressed, so its check never ran. Now `UIAutomation.BeginActivation` activates the widget for a double click
  too, once (`Request.Pressed`), as a mouse's first click, and the double-click check after it answers. Verified in batch:
  `double-click project:Prefabs/` then its subfolders (the panel showing each), then the hierarchy's context menu
  `Save as Prefab` saving into that folder, `Delete` and `Duplicate` of prefab instances.

### Object references, list elements, tree nodes (2026-12-12)

- The user's ask, after a game's session met three gaps and wrote around them in the files: (1) `set` took no reference
  to an object of the scene or prefab ("Invalid cast from 'System.String' to 'LELEngine.GameObject'"), (2) no list or
  array element by its index (`Items.76`: "List`1 has no field or property 76"), (3) `click tree:X` did not unfold the
  node: in the hierarchy (nodes that open on their arrow get no activation, so the click only selected the row) nor in
  the inspector's list foldouts.
- Object references (`EditorAutomation.ParseValue` -> `SceneReference`): a field of type `GameObject` takes the object
  named as every command names one (`FindObject`: "Parent/Child", a unique name, "#id"), a component field (any
  `Behaviour`, `Transform` too) that object's component of the field's type, an interface field the component that has
  it; "null" clears; an unknown name says how to name one. The open scene, or the prefab open for editing: what a drag
  from the hierarchy onto the field sets. An asset's field cannot take one (`writingAsset`: an error). `invoke`'s
  arguments parse the same way, so methods taking an object or a component take one too.
- List elements (`ReadMember`, `WriteMember` -> `WriteElement`, `Resized`): a number in a field path is an element of a
  list or an array (`Comp.Items.3`, `Comp.Stock.2.Count`, an asset's `ItemRepository.Items.12`); for `set`, the number
  just past the last element adds one (a serialized class's new instance, a value type's default, an empty reference
  for objects, assets, strings, interfaces), and `Count` (or `Length`) as the last name sets how many there are, as the
  inspector's count field does (cut from the end, or grown); an array is replaced by a copy of the new length, a
  missing list is made; a value-type element is written back. `get` reads elements and an array's `Count`. An index
  out of range says the list's length and the index that adds one. One undo step per `set`, as before.
- Tree nodes (`EditorGui.TreeNodeEx` -> `Fold`, `UIAutomation.FoldRequested`): automation's click of a tree element
  folds or unfolds the node, as a click on its arrow, in every tree: the node's next open state is set to the opposite
  of what ImGui keeps for it (the window's storage under the node's id, `DefaultOpen` as the default); nothing else
  answers the click, so a hierarchy row is not selected by it (`click hierarchy:<object>` selects, as before). The
  hierarchy keeps its unfolded objects from what the node returns, so they stay unfolded for its next draws. The
  project panel's `tree:<folder>` anchors are the folder nodes' items: they fold the same way.
- In prefab mode `Auto Save` is on by default: every `set` there is written to the prefab at once, and an `undo` writes
  again. Trying values on a prefab leaves the file changed unless every step is undone (found checking this work: two
  prefabs were changed and had to be put back); `scene open ... --discard` discards nothing that was auto-saved.
- Verified in a batch editor on a game project: in a prefab, `click tree:<root>` listed its children, `click
  tree:<child>` its grandchildren, a second click folded them, the selection unchanged; a GameObject field set by name,
  by path, by `#id`, to null, `undo`, an unknown name's error; an array of classes: an element's field read and set, its
  `Count` read and set 3 -> 4, element 4 added (5), indexes 7 and 9 refused with the length, two `undo`s back to 3; a
  scene component's `List<>` of classes: element 2 read, element 14 (its count) added with its default count 1, its
  field set, `Count` set to 3, `undo`s back to 14; an asset inspector's list unfolded by `click tree:Items` (its rows
  listed) and folded again. Not checked: the GUI editor (the same code paths, the context aside), an asset's field of
  type GameObject (none in the project to try), interface fields.
- A failed `set` changes no list (2026-12-15, found by reading the code): the element just past an array's end, or of
  a missing list, was added (the field given the longer copy) before the value was parsed, and a list's new element
  before its member further down was written, so `set Obj Comp.Values.3 abc` on a 3-long array reported the error and
  left 4 elements (`Comp.Items.2.Speed abc` on a 2-long list: 3), the change folded into the next undo step. Now the
  new copy takes the element first and the field the copy only after that succeeded, and a list's new element is added
  once its member was written. Not run in an editor (review container without a display).
- Interface fields (2026-12-15, found by reading the code): the object-reference branch above took every interface
  field's value as an object's name, before `new:Class` (`TestHooks.ParseValue`) was reached, so `set Obj
  Comp.effect new:Burn` failed with "No object 'new:Burn' in the open scene" (it worked before), as did a
  ScriptableObject asset implementing the interface by its path, and an asset's interface field took nothing but null.
  Now `new:` comes first (an inline instance, any field), an interface field's text that is a path in the project (it
  has a GUID; a sub-asset after '#') loads that asset (`AssetDatabase.Load` checks it implements the interface), and
  anything else names an object of the scene, as before. Not run in an editor (review container without a display).

### Asset files, list elements, objects and prefabs (2026-12-13)

- The user's ask, after a game's session wrote two new ScriptableObject assets and their meta files by hand ("popraw tę
  automatyzację, bo normalnie non-stop, za każdym pieprzonym razem czegoś brakuje"; then "dodaj też taką która może się
  przydać w przyszłości"): the automation made no asset file, so the gaps named and the ones a session would meet next
  are commands now (`Automation/EditorAutomation.Assets.cs`, the class `partial`). Each does what a window does, without
  the window and without a question: what the window asks is an argument.
- Asset files:
  - `asset-types [filter]`: what `create-asset` makes, the Project panel's kinds with their extensions and every
    ScriptableObject class with its `[CreateAssetMenu]` path and file name.
  - `create-asset <kind|class> <assetPath>`: the panel's Create (a kind: Folder, Script, ScriptableObjectScript,
    TestScript, Prefab, Material, PhysicsMaterial2D, VFX, AnimatorController, AnimationClip, Timeline, InputConfiguration,
    Scene, UXML, USS) or a ScriptableObject asset of a class named by its menu path, full name, name or the menu path's
    end; in an existing folder (else the error names `create-folder`), the extension optional and checked; selected
    (no window opened: the panel opens a new VFX graph or input configuration, the command does not). The panel and the
    command make files in one place now: `Project/AssetCreation.cs` (`Create(editor, kind, folder, name, type)`, the
    kinds' table), the panel's popup only selects and opens what it made.
  - `duplicate-asset <assetPath> [newPath]`: a file or a folder copied, every copy's meta the original's with a new
    GUID (import settings kept); no path: "Name 1" next to it; references inside copies still point at the originals.
  - `move-asset` / `rename-asset <assetPath> <target>`: `EditorApplication.MoveAsset` (the GUID and every reference
    kept, the scene, stages and selection following). The target: a folder when it ends with '/' (`Data/`, `Assets/`
    for the root) or is a path of an existing folder; a name without '/' stays in its folder, keeping the extension
    when none is given. (First a bare word that was a root folder's name was taken as a new name: `move-asset X Data`
    made `Data/Items/Data.asset`.)
  - `create-folder <path>` (with the folders above it), `find-assets [filter] [--type T]` (a ScriptableObject class or
    an asset type the database loads: Prefab, Material, ...), `references <assetPath>` (every text file under Assets
    holding the asset's GUID, a folder's assets too, meta files as "(import settings)"; read from disk, on a worker
    thread), `inspect` of a ScriptableObject asset (its fields), `types <BaseType> [filter]` (what `new:Class` takes).
- List elements: `insert-element <object> <Comp.list> <index> [value]` (value as `set` parses it; none: a new
  element; `new:Class` in a polymorphic list), `remove-element`, `move-element <from> <to>`; lists and arrays, nested
  ("Comp.Groups.2.Items"), an asset's list as `<Data/Thing.asset> <List>`; one undo step each, as `set`.
- Objects: `delete`, `duplicate` (Edit > Duplicate's "Name (1)", prints the id), `remove-component` (the inspector's,
  the Transform refused), `active <object> on|off` (the inspector's checkbox and its undo record), `instantiate <prefab>
  [--parent P] [--position x,y,z]` (a root at the world's origin, as `create`), `save-prefab <object> <folder|path.prefab>
  [--variant|--original]` (the hierarchy's drag into the Project panel; the question the editor asks a prefab
  instance's root is the option; a `.prefab` path renames what it saved; `EditorApplication.CreatePrefab` returns the
  path now), `prefab-variant <prefab>`, `unpack <object> [--completely]`.
- Fixed on the way: `set` of a list element just past the end added the element before parsing the value, so a value
  that failed (`new:` a class that is not there) left an empty element behind; it parses first now. `new:` with no such
  class lists the classes it takes. `create` / `add-component` / `remove-component` take a component class by its name
  when one class has it (`ComponentType`: "Holder" for `Probe.Holder`; before, only the full name), several: the full
  names listed.
- Verified in batch editors (`-listen`, the CLI): a scratch project with a ScriptableObject (`[CreateAssetMenu]`, a
  `List<Effect>` of an abstract class, an `int[]`), a catalog asset of them and a component with a list: every command
  above, its errors (no folder, a wrong extension, an unknown class, an index out of range, the Transform, a prefab
  instance's root without the option, a target folder missing), an `undo` of `remove-element`, the files written
  (`$type` per element, new GUIDs in copied metas), `references` finding a catalog, a prefab and a scene after `scene
  save`; on a game project a ScriptableObject asset made by its menu path, an element of its polymorphic list
  inserted by `new:Class` and its field set, then deleted. Not checked: the GUI editor (the same code), the Project panel's
  Create popup since it calls `AssetCreation` (the same arguments as before).

- Verify recipe (scratchpad `AutoProbe` of 2026-10-26: `ProbeWindow` + `AutoTest.Run`): GUI editor `project=P focus=0`,
  then the CLI: `windows`, `elements "Probe Window"`, `click "button:Press me"`, `input "input:Note" text`,
  `click hierarchy:Sphere` + `status`, `click "checkbox:Cast Shadows"` + `get`, `undo`, screenshots of covered
  windows; batch `-executeMethod AutoTest.Run` and `-listen` + `quit`. Start / stop test editors from the PowerShell
  tool (a Bash-run `Start-Process` hangs on inherited handles).

### Commands at once, not at the clock's ticks (2026-12-19)

The user's report: "pc praktycznie nic nie robi, wiatrak spokojny, a edytor kilka obiektów wkłada ponad 5 minut?" A
batch editor placed 674 prefabs (an `instantiate` and two or three `set` each) in 217 seconds: 90 ms a command, a
`status` 31 ms, the machine idle.

- The cause: a command runs between two ticks of the batch editor and most of them wait two frames for the editor to
  take the change in (`NextFrame(2)`), so a command took three ticks, and the batch editor rested after every tick
  until the clock's next one (`BatchEditor`'s `Thread.Sleep` to 60 ticks a second). On Windows that rest was not 16.7
  ms either: the system's timer steps 15.6 ms, so a tick took 31 ms (32 ticks a second; `wait 60` took 1.7 s).
- Now a command on its way through an editor with nothing else to do does not wait for the clock
  (`EditorAutomation.CommandHurries`, read by the batch editor's tick): the server counts a command from its arrival
  to its answer (`CommandArrived` / `CommandAnswered`), and while one is on its way the next tick follows at once.
  A resting editor is woken by the command's arrival (`WaitForCommand`, an event the tick's rest waits on), so the
  first tick does not wait either. The frames a command waits for are still editor ticks, as many as before: only the
  rest between them is gone.
- What keeps the clock: play mode (the game's frames at 60 a second, commands there still take their ticks: a `set` 50
  ms), an editor that is busy (a script build, an import, a load: ticking faster would only spin), and frames a
  command asks for as time (`EditorAutomation.PacedFrames`: `wait <frames>`, and the moment `wait idle` gives the file
  watchers). Those ticks are exact now: Windows' timer at 1 ms while the editor is in play mode or a paced wait runs
  (`SetPreciseTimer`, `RestExactly`), the system's own otherwise. A command long on its way (over 0.25 s: it waits for
  something of its own) rests a millisecond a tick, so nothing spins a core.
- The GUI editor is as it was: its frames are real UI frames at the display's rate, and commands wait for them.
- Measured on a scratch project (Debug build, scripts of 200 commands through `-script`, before / after): `status` 31
  / 0.7 ms, `create` 90 / 1.5 ms, `set` 90 / 0.8 ms, `wait 60` 1.73 / 1.03 s, `wait idle` 5 ms; idle 33 ticks a
  second and 3 % of a core, play mode 60 ticks a second; in play mode `wait 60` 1.04 s, `set` 51 ms. On a game
  project (Release) 3,703 prefabs placed, turned and scaled and seven Mesh Baker bakes in 35 s (the same work before:
  about 20 minutes), a prefab of 1,213 commands assembled in 2.3 s.
- Verified after the change on the scratch project: 300 prefab instances placed and turned, read back, saved as a
  prefab; the inspector's elements, an `input` and its undo; a script written outside the editor built by `wait idle`
  and its component used at once; a Scene screenshot; play and stop; no errors in the console. A game project's 987
  unit tests pass in a batch run (`-runTests`). Not checked: the GUI editor (its loop is not touched), Linux and
  macOS (no timer call there, the rest of the change is the same code).

## open-project (2026-12-21)

- `open-project <folder> [--save|--discard]`: the editor closes its project and opens another, as File > Close Project
  and the chooser do (`EditorApplication.SwitchProject`: unsaved changes settled or refused first, a project on another
  graphics API refused, the next project's preferences before its import); then `wait idle`. Made to check a project's
  own user settings across a switch in one process (`notes/editor/user-settings.md`). After it the client finds the
  editor by the new project's folder (or as the only one listening).
