## Keys: one press is one event, as in Unity (2026-11-27)

- The user's rule ("as in Unity: GetKey constant, key down only the frame of the press, key up only the frame of the
  release"), after a held key repeated into the UI: `Input` keeps the keys pressed and released since the last frame
  ended (`keysPressed` / `keysReleased`, cleared by `EndFrame`; the old `Pressed` / `UnPressed` lists of
  `KeyController`s are gone). `GetKeyDown`: the frame of the press, never a repeat (`KeyboardKeyEventArgs.IsRepeat`,
  GLFW's Repeat action); `GetKeyUp`: the frame of the release; `GetKey`: the window's held state, or a press this
  frame. A tap shorter than a frame is now seen by both (the release used to drop the press before the frame read it,
  so the input system's keyboard, which reads `GetKeyDown` for such taps, lost them).
- The UI: a raw key down carries `repeat`; `BaseVisualElementPanel.ProcessKeyDown(key, modifiers, repeat)` gives a
  repeat only to a text field being edited (`TextField.TextInput`: Backspace, Delete, the caret's keys held), never to
  anything else and never as navigation (submit, cancel, moves). Before, every repeat was a KeyDownEvent and Space /
  Enter a submit again: Space held while flying into a game's station submitted on its menu until let go. The UI
  Builder's preview forwards ImGui's repeats as repeats.
- `Input.WarpCursor(pixel)` (2026-11-27, for a game whose aim follows the cursor: give the cursor back where the aim is
  after a menu): `mousePosition` is that pixel at once (no movement counted), and the system's cursor moves there through
  `IInputHost.WarpCursor` (new member): the game window sets GLFW's cursor position, the editor's `GameInputHost` adds
  the Game view image's origin and moves the editor's cursor only while the game has the input.
- Verified in a game's tests (New Frontier `Tests/UI/KeyRepeatTests`: the frames of press, repeat, release and a tap;
  a held Space on a focused button and on a station's market row submits nothing until a new press; both failed with
  repeats passed through as before).
- 2026-12-23 (nightly review): `Input.mouseScrollDelta` is the sum of the frame's scroll events (reset by `EndFrame`).
  `Input_MouseWheel` assigned each event's offset, so a frame with several (a touchpad, a fast wheel: GLFW sends an
  event per step) kept only the last; the input system's mouse wheel axes and the play session recorder read it.
