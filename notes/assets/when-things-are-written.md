## When things are written: the scene on its Save, the rest as it changes (2026-11-02)

- The rule (the user's): the scene changes in memory and goes to its file on the user's action (Ctrl+S). Asset settings,
  project settings and editor settings are written as soon as they change: no Save / Revert buttons, no dirty marks and
  no question on close for them. Undo is the way back, and writes the file too.
- Exceptions, on a separate action (the user's correction, the same day): what would hang or compute a lot on a change,
  and the tools started in a window of their own.
  - Import settings of textures and models: a working copy until Apply (meta file, reimport; a model also reloads the
    scene from its current state) or Revert; not undo steps.
  - VFX Graph (it generates): `VfxGraphDocument` is dirty until Save or Ctrl+S in its window (the graph's, not the scene's);
    Revert; its close asks. Edits still apply live to the components playing it.
  - Audio Studio: Save or Ctrl+S, Revert, its close asks. Build Banks is an action of its own: Save builds none.
  - UI Builder: Save or Ctrl+S, Save As, the USS editor's Save and Revert (typed USS applies live, unwritten); its close asks.
  - Closing the editor (its window, File > Exit, `quit`) and File > Close Project ask about these three first, one question
    listing the files (`ConfirmToolChanges`, "Unsaved assets": Save All, Don't save, Cancel); the scene's own question comes
    after it. Save All that cannot write something stops the close, nothing lost (a new UI document: Save As opens in its
    window). Don't save reverts them at once, whatever the scene's answer. `quit --discard` asks nothing, as for the scene.
  - Opening another document over unsaved changes asks too, in the tool's own question: `VfxGraphWindow.Show`,
    (the Audio Studio has one document only since 2026-12-02, the project's audio: nothing else to open), `UIBuilder.Open` / `NewDocument` /
    `OpenStyleSheet`, closing a style sheet. What waited runs after the answer (a new UI document goes through Save As
    first), Cancel keeps everything, the document already open asks nothing and keeps its changes.
  - Still lost without a question, as before: import settings not applied when the selection changes or the editor closes.
- Written when an edit ends: `AnimationClipDocument`, `AnimatorDocument`, `TimelineDocument` and the clips it keyed:
  `EndEdit` -> `EditTracker.SaveAfterEdit`, at once, or at the release while a widget or a drag goes on editing (a recorded
  or dragged value can be an edit per frame: no write per frame); their undo records -> `EditTracker.SaveAsset`. Inspectors:
  `EditTracker.Commit` -> `SaveAsset`, for materials and ScriptableObjects as before and now controllers and clips. With
  these windows in front Ctrl+S saves the scene (only the VFX Graph window keeps it for itself). Audio import settings are
  written at once as before (one discrete choice: the banks rebuild in memory, only that clip decodes again).
- Project: `ProjectSettings.asset` when an edit ends (as before), Project.json as it changes, now with the build's
  `BuildOutputFolder` (relative to the project, empty: `Build/<project>`) and `BuildRelease`.
- (Since 2026-12-21 the project's part of these files is in its `UserSettings/`: `Layout.ini`, `Windows.json`,
  `Hierarchy.json`, `SceneView.json`, `EditorWindows.txt`, `Preferences.json`; `notes/editor/user-settings.md`.)
- Editor: preferences and hierarchy as before (0.4 s, 0.5 s after a change). `EditorApplication.UpdateEditorState`, twice a
  second and with nothing held, compares and writes: the scene view (`Library/EditorState.json`, with Nav, gizmo tool and
  space now), windows.json (`windowsfile=path` gives an automated run a file of its own, and turns these writes on),
  scripted windows (`Library/EditorWindows.txt`). `WindowPlacement.Update`: 0.5 s after a move or resize. ImGui's
  layouts: `IniSavingRate` 0.5 s. Toggles that were not kept at all are preferences now (`EditorMenu.Toggle`): the
  panels and snapping of Animator, VFX Graph, Timeline, Animation, Audio Studio, prefab mode's Auto Save, Test Runner's options.
- The other direction: Build no longer saves the scene by itself, it asks (`AskToSaveScene`: Save; Don't save goes on
  with the file and keeps the changes; Cancel). Nothing else writes a scene without the user asking.
- Left alone on purpose: prefab mode (a stage works like a scene: Auto Save writes as edits settle, on by default; off, the
  stage asks like a scene), prefab overrides' Apply / Revert (they move values between instance and prefab; they are not
  saving), an inline editor of a referenced prefab (writes when an edit ends and rebuilds the scene from its state, as
  before: not measured, a candidate for a separate action if it hitches).
- Verified in the GUI editor on a demo project (a probe in its `Assets/Editor`, `exec`), the scene holding an unsaved change
  all along: what is written at once after every kind of edit, undo, redo, an edit held by a button; what waits, with its
  Save or Apply, Revert, the question on close, Ctrl+S in the VFX Graph window, Save building no banks; every state file;
  the Build question; the question on closing with each answer, a new UI document stopping it, File > Close Project; the
  question before another document with each answer in the three tools; the scene's file untouched until Ctrl+S with the
  Animation window in front (131 checks). Real closes: `quit` and each answer,
  `quit --discard` (the process gone, the file as the answer said). Then the process killed, not closed, and started again (6: build options, a toggle, the scene view, a scripted window, two assets),
  and a script reload over edits left open (7: written, the windows back on their documents, the old assembly unloaded).
  A real game project: 462 tests pass. Not exercised: a real mouse (injected events and scripted clicks instead), Test
  Runner's and Animator's menu toggles (same `SetToggle` path as the Timeline's checked one).
