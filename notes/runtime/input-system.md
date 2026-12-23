## Input system (Rewired-like, 2026-10-22)

- Runtime in `LELEngine/InputSystem`: `InputConfiguration` (a ScriptableObject asset: `Settings`, action categories,
  `Actions` (Axis / Button, category, behavior, positive / negative names), map categories, layouts, `Behaviors`
  (digital axis simulation, mouse sensitivity, button dead zone, double / short / long press times), `Players` (keyboard /
  mouse on start, gamepads, starting maps), `Maps` (per controller type, map category and layout; `ActionElementMap`:
  element code, contribution, axis range, invert, modifiers)), `ControllerTypes` (Keyboard = OpenTK `Keys` codes, Mouse =
  `MouseElement`, Gamepad = `GamepadElement`: the standard layout GLFW maps controllers onto; names, element lists),
  `Controllers.cs` (`KeyboardController` / `MouseController` polling `Input`, `GamepadController` from GLFW slots or
  virtual: `SetButton` / `SetAxis`, radial stick dead zone), `InputPlayer` (Rewired's Player: `GetButton` / `Down` / `Up`,
  `GetNegativeButton*`, `GetButtonDoublePressDown`, `GetButtonTimedPress*`, `GetButtonShortPress*` / `LongPress*`,
  `GetButtonTimePressed`, `GetAnyButton*`, `GetAxis` / `Raw` / `Previous` / `Delta` / `2D`, `GetBindingName` for prompts,
  `LastActiveController`, `AddController`, `LoadMap`, `SetMapsEnabled`; per action the largest analog value wins, keys
  push ±1 through the behavior's digital axis), `InputManager` (ReInput: started on the first frame with Project
  Settings > Input > Configuration, updated from `Input.BeginFrame` with real time; gamepads connect / disconnect /
  auto-assign / go back to their previous player; `CreateVirtualGamepad`; `SaveUserData` / `LoadUserData` /
  `ClearUserData` to `UserDataPath`: LocalAppData/LELEngine/<exe>/ in a player, the project's Library in the editor;
  `Shutdown` when play mode ends), `InputMapper` (runtime remapping: listens after release, Escape cancels, timeout,
  conflicts Replace / Swap / Allow / Cancel, `Finished` event). `Input.GetMouseButtonDown` / `Up` were added for it.
- The type `InputAction` clashes with OpenTK's GLFW `InputAction`: files using both namespaces alias it
  (`using InputAction = LELEngine.InputSystem.InputAction;`).
- Editor: `InputSystem/InputManagerWindow.cs` (Window > Input Manager; double click on the asset; Project Settings >
  Input tab names the configuration; Create > Input Configuration): pages Settings, Players (starting maps), Actions,
  Action / Map Categories, Layouts, Input Behaviors (FieldDrawer), Keyboard / Mouse / Gamepad Maps (per action rows; the
  element button listens for the next key (with modifiers), mouse button / wheel or gamepad button / stick (GLFW in edit
  mode, `EditorGamepads`); the arrow picks from every element), Debug (play mode: every player's actions live, gamepads
  with owners). Edits go through the inspector context (undo steps, the asset saves when an edit ends). Builds ship the
  configuration (`BuildDependencies`: "Project Settings > Input").
- Test hooks: `inputmanager=N;Page` (KeyboardMaps, GamepadMaps, Debug, ...), anchors `input:Page`,
  `binding:Action/Element`, `listen:Action`, `action:Name`; `key=N;G` presses for listening. Verified 2026-10-22 on New
  Frontier: a virtual gamepad flew the ship through the actions (stick 1.0, aim, 17 shots from the trigger, a skill),
  a held key went down / held / up, `LastActiveController` and the HUD's binding labels followed the device; listening
  bound G and undo restored Space (the asset file byte-identical).
- 2026-12-19 (nightly review): the lookups by name and id (`InputConfiguration.FindAction`, `FindBehavior`,
  `InputManager.GetPlayer`, the gamepad of a slot polled every frame) are plain loops: their lambdas captured the name
  or id and allocated a closure and a delegate at every `GetButton("...")` / `GetAxis("...")`, for every action of
  every player each frame (`InputPlayer.Update`), and for each of the 16 joystick slots each frame. Same results, same
  order of matching (exact name first, then ignoring case).
- 2026-12-23 (nightly review): a controller taken from a player (`RemoveController`: a gamepad disconnected or given to
  another player, a virtual gamepad removed) is no longer its `LastActiveController`; the next update picks the most
  recently used of the player's controllers left. Before, a disconnected gamepad stayed the last active one until a
  key or the mouse was used after it, so `GetBindingName` kept naming gamepad buttons.
