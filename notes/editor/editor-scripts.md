## Editor scripts (custom inspectors, editor windows, menu items)

- An editor-only `[ExecuteAlways]` component can implement `IViewPreview` to change values temporarily
  while the Scene and Game views render. `ViewRenderer` calls BeginViewPreview before lighting and
  material collection and EndViewPreview in reverse order in a finally block. Restore any affected
  settings in EndViewPreview, including when a begin callback fails. Keep the scene hierarchy stable
  during these calls. The renderers discover previews once per active behaviour list and cache them
  weakly. Play mode bypasses the callbacks. Request repaint on a change only. See
  `notes/editor/views-render-on-demand.md`. Verified in a batch editor by switching lighting and UI
  from a custom inspector and comparing scene snapshots before and after each view.

- Public API in `LELEngine.Editor/Extensions`: `Editor` + `[CustomEditor]`, `EditorWindow`, `[MenuItem]`,
  `EditorGUILayout`, `Undo`, `Selection`; the internal host is `EditorExtensions` (`EditorApplication.Extensions`).
- `Undo.RecordObject(ScriptableObject asset, name)` (2026-11-27, Unity's RecordObject on an asset; a game's editor
  window that adds and removes the elements of its assets): before an editor script changes an asset, the edit tracker
  takes its state (`EditorExtensions.RecordAsset` -> `EditTracker.Begin`, as the inspector's asset edits), and when no
  ImGui item is active any more the step is one `AssetStateRecord` and the file is written (assets save as their edits
  end; a script calls nothing to save). Called again before each change of the same asset it costs nothing. Verified in
  a batch editor through a script (an element added: the file has it; undo: gone from the loaded asset and the file;
  redo: back).
  The editor's own main window class is `MainWindow` (the name `EditorWindow` belongs to the public API).
- `Undo.RecordObjects(assets, name)` (2026-12-15, Unity's; a window dragging several assets' values at once): one step
  for all of them, through the edit tracker's group (the inspector's multi-object editing). Not checked with a real
  mouse.
- `EditorGUILayout.PropertyField` on an asset or an object inside one (2026-12-15): the edit was lost, the value changed
  in memory only, no undo step, the file not written. The widget's `InspectorContext.Track` began an edit of its
  context's `UndoTarget`, null in a script's window, which ended the record the script had begun just before the value
  was written. Now an asset passed as the target is the undo target itself (nothing to record by hand: the edit is a
  step and is written as it ends), and without a target `BeginEdit` leaves a record going on alone, so fields of a
  serialized class inside an asset count to the script's own `Undo.RecordObject`. Verified in a batch editor: a string
  and a vector of an asset set with `input`, each in the file, undone and redone one by one; the second case is built
  only.
- Scripts in any `Editor` folder under `Assets` build into `Game.Editor.dll` through a second generated project
  (`<Name>.Editor.csproj`, ProjectReference to `<Name>.csproj`, which excludes `Assets\**\Editor\**` and
  `Assets\**\Tests\**`; Tests folders are the third project, see `notes/automation/unit-tests.md`). Each project has its own obj
  folder (`Library/obj/<project>/`). Player builds compile only the game project.
- `Game.Editor.dll` loads into the same collectible `GameLoadContext` as `Game.dll`. Everything holding a type of it must
  be dropped in `EditorExtensions.OnDomainUnloading` (called from `EditorApplication.ClearTypeCaches`).
- Editor script components (2026-11-19, the user's ask for a generator that is "editor only": "there is the editor
  scripts' assembly: make it there, and make the build simply ignore such components in the scene"). A `Behaviour` in an
  Editor folder is a component like any other in the editor: `ScriptDomain.LoadDomain` registers `Game.Editor.dll` in
  `TypeRegistry` (unregistered in `UnloadDomain`; before, it was left out on purpose: "components there could not exist
  in a player"), so Add Component lists it, scenes and prefabs store it ("Type, Game.Editor") with its serializable
  classes, and it survives saving, reopening and script reloads. Without the assembly (its build failed) it loads as a
  `MissingComponent` with its data kept, as any missing script. Game builds leave such components out
  (`Building/EditorScriptComponents.Strip`, on documents as generic data, by the assembly name in the stored type):
  `GameBuilder.ConvertDocument` strips every scene and prefab it writes (log: "Scenes\Main.scene: 1 editor script
  component left out"; those on objects and those added to prefab instances), and `BuildDependencies.AddDependencies`
  strips before it collects types and references, so `CheckTypes` no longer reports them and what only they reference is
  not shipped. Not stripped: an instance's modifications of an editor component inside a prefab (they find no target and
  do nothing), editor types stored elsewhere (a ScriptableObject asset, a game component's polymorphic field: reported
  by `CheckTypes` as before). In the editor's play mode the component is there (it is the editor).
  Verified with scratchpad `edonly/test.ps1` of session 0ec30c68 (scratch project: an editor component with a list of a
  serializable class, a prefab reference and a scene object reference, on a scene object and inside a prefab): data kept
  over save + reopen and over a script reload; batch `-build` left one out of the scene and one out of the prefab, no
  built file holds the type's name, no Game.Editor.dll in the build, the player ran 40 frames and exited 0 with a clean
  log. `GameLoadContext` must
  not keep its own list of the assemblies it loaded: that kept the old context alive (leak warning after every
  reload); it resolves Game.dll for Game.Editor.dll through its `Assemblies`.
- Batch mode (since 2026-10-22) builds the editor project too when the project has editor scripts, loads both
  assemblies into one `ScriptDomain.GameLoadContext` (plain `Assembly.Load(byte[])` gives each its own anonymous
  context, so Game.Editor.dll could not resolve Game.dll) and lets `-executeMethod` find types of Game.Editor.dll
  (`BatchMode.editorScripts`; not registered in `TypeRegistry`). Since 2026-10-26 `-executeMethod` and `-listen` run
  inside a whole editor without UI (`BatchEditor`, see `notes/automation/editor-automation.md`): editor windows, menus and
  `EditorAutomation` work there; a plain `-build` keeps the light path.
- Whether the built scripts are current (editor start, batch mode; `ScriptDomain.IsAssemblyCurrent`): a successful
  build records the scripts it compiled next to its assemblies (`Game.dll.sources`, `Game.Editor.dll.sources`: a
  SHA-256 of every .cs under Assets with its size and modification time, and since 2026-11-23 of the module version ids
  of the engine, editor and test framework assemblies (a game built against another engine threw MissingMethodException
  where the engine's API had changed: New Frontier's tests after the move to the graphics device), taken when the build
  starts), and the build is
  current while the scripts give the same value and the generated projects are older than it (2026-10-25). Before, only
  the newest script time counted, so a deleted, renamed or moved script left the old types loaded ("Scripts are up to
  date"). A build without the record (older engines, an IDE build) is built again once. Running editors also rebuild
  on the file watcher's events; `dotnet build` itself drops deleted files (the SDK hashes its Compile items).
- Editor start with scripts newer than their build (2026-11-09, the user's report: components added since the last run
  logged as missing): they are built before the scene opens (`ScriptDomain.BeginStartup` starts the build,
  `StartupBuildRunning`, `FinishStartup` loads the result; log "compiling them before the scene opens"), so the scene
  opens with the new types. Before, the old Game.dll loaded, the scene read the new components as missing, and the
  build's reload followed. The editor's window keeps drawing meanwhile (see `notes/editor/editor-start.md`); batch mode waits
  (`Initialize`, `WaitForStartupBuild`). A failed build loads the old assembly as before (errors in the console, no
  second build until an edit).
- Windows with an `InspectorContext` of their own (Timeline, Animation, Input Manager) release it in
  `OnDomainUnloading`: the context keeps the scene it last drew with, and a Timeline opened and closed once held the
  unloaded scene, and with it the old scripts, through every reload ("still referenced ... timelineWindow.context.Scene").
  Reproduced and verified with scratchpad `storm/timelineleak.ps1` (CLI `open Timeline`, `close Timeline`, then a reload).
- The inspector forgets what it showed at a reload (`InspectorPanel.ClearTypeCaches`: `Shown` and the shown objects,
  2026-11-27, the user's report: "still referenced ... inspector (InspectorPanel).Shown (GameObject 'Player')", every
  component of the unloaded scene alive). `Shown` is set by each draw of the inspector and kept until the next one, and
  no draw came during the unload check: a maximized Scene or Game view draws alone (`DrawUI` returns before the
  panels), a minimized window draws nothing. The next draw finds the object again (the selection, a lock's ids). Built,
  not reproduced (it needs the GUI editor with a maximized view at the reload).
- Screenshots' own renderers (`WindowCapture`: a Scene / Game view captured at a size renders with a renderer of its own)
  are released at a reload (`EditorApplication.ClearTypeCaches` -> `WindowCapture.ReleaseViews`, 2026-11-09): their
  `LumenScene.lastMaterials` kept the unloaded scene's materials, and with them the old scripts. Verified: a sized
  `screenshot Scene` then play -> "Previous script assembly unloaded".
- Leak report: a context that survives its unload check (`ScriptDomain.VerifyUnload`, 40 GC passes in the
  background) is traced on the main thread (`ScriptDomain.Update` -> `LeakTracer`, `LELEngine.Editor/Scripting`):
  breadth-first from the static fields of the engine and the assemblies referencing it (closed generic base classes
  of their types included, so per-type pools like `EventBase<T>.pool` are seen), the editor instance and the
  runtime's hooks (AppContext events / data store, AppDomain, AssemblyLoadContext events, TimerQueue, thread pool
  queues, Console, the main thread), stopping at objects, types, members and delegates of the old assembly; a reverse
  walk gives every root its own shortest path. One warning entry (`ConsoleLog.Add`, all lines colored), e.g.
  `UIRuntime.frameDocuments[0] (UIDocument on 'Async').gameObject (GameObject 'Async').components[1] -> AsyncProbe`.
  Not visible to it: thread stacks (a script's running thread), GC handles, native callbacks, libraries' statics (not
  read: their static constructors could fail when run early); the warning then says so. ~60 ms on the probe project.
- The GC's own roots (2026-11-09, the user's ask after the tracer kept finding nothing: "make the leak's debug info tell
  you more"): `LeakRoots` (`LELEngine.Editor/Scripting`, package `Microsoft.Diagnostics.Runtime` = ClrMD 4.2, the editor
  only, approved by the user) takes a snapshot of the editor's own process the moment the unload check gives up
  (`DataTarget.CreateSnapshotAndAttach`, PssCaptureSnapshot: ~0.3 s with no frame drawn, the copy then read on the worker
  thread; the main thread's trace waits for the snapshot, as its walk would hold the old objects on the main stack in the
  copy) and searches it with ClrMD's `GCRoot` from every root to the objects of the old scripts' types (by their loader
  allocator handle, so List<OldType> and OldType[] count) and to the old loader allocator object (held by their `Type`s,
  methods, delegates). Second warning, one line per place: `stack of thread N (started in X), in Y.Method`, strong / pinned
  / ref-counted (COM) / dependent handles, the finalizer queue, or a static field named from the slot of the runtime's
  statics array (`StaticNames`: `ClrStaticField.GetAddress` of every loaded type), e.g. `static LightBuffer.giLights ->
  Dictionary<Light, LightBuffer+GIState>._entries -> ...Entry[][5] -> Light on 'Flash 6'.gameObject -> ... -> SpaceStorm
  on 'Space Storm'`. Left out: weak handles (ClrMD lists kinds it does not know, the runtime's weak interior pointers
  (kind 10), as roots) and roots the old loader allocator holds itself (the old scripts' own statics). Then the check goes
  on (GC passes every 250 ms for 10 s, every 2 s for 40 more) and logs `unloaded after all, N s after the reload` when
  the hold was only for a while. ~1.6 s for the search on New Frontier.
- Found with it (2026-11-09): `LightBuffer` kept the last frames' lights in its static GI tracking (`giLights` /
  `giSeen`, swapped each frame) and `shining`, so a light lit in the edit scene held that scene and the old scripts after
  a reload until two frames rendered in play mode, which took over the 4 s check (New Frontier's storm preview: the
  flash lights). `Light.OnDisable` / `OnDestroy` now call `LightBuffer.Forget` (out of the lists at once, the reach kept in
  `giGone` for the next frame's GI change), and `candidates` is cleared after use. Verified with scratchpad
  `storm/selectleak.ps1` (`-AllFlashes`, `-SetTime 0.754693`, `-Click -Button 'Next Strike'`: all three leaked, now
  "unloaded (4-5 GC passes)"); the report itself checked by switching the fix off for one run.
- Found with it (2026-11-26, the user's log: the previous scripts still held after a script reload): static buffers
  that kept their last use's results. `Physics2D.hitBuffer` / `colliderBuffer` (the queries that return one result or
  an array of their own: `Raycast`, `RaycastAll`, `RaycastNonAlloc`, `OverlapPoint(All)`, `OverlapCircleAll`,
  `OverlapBoxAll`, the shape casts) are emptied as soon as a query has read them (`TakeFirst`, `TakeAll`), and
  `VolumetricRuntime.dynamicSlots` after the march has set the dynamic lights: they held a trigger collider and a
  point light of the unloaded scene. A static buffer of a query or a pass is emptied after use, never left for the
  next call to overwrite. Built only; the reload not repeated.
- The same day, again: `Renderer.staleTargets` (the scratch list of target-texture cameras to free) was emptied only
  before use, inside a block that runs while any target camera is known: the last one freed (a preview camera of the
  unloaded scene) stayed in it for good. Emptied after use now, and `InvalidateSceneCaches` (scene replaced, editor
  reload) releases the target renderers at once (`ReleaseTargetRenderers`, also `Dispose`'s): they are keyed by the
  old scene's cameras, and an idle editor draws no frame that would free them. Built only.
- The report's names were off by one array slot (same day): ClrMD 4.2's `ClrReference.Offset` counts from after the
  method table pointer (measured: element 0 of an object[] at 8, a static's slot at the array's address + 8 + the
  offset; scratchpad `clrmdprobe` of that session). `StaticField` first looked up the array's address + the offset,
  the slot before, and named the neighbouring static (`static BuilderWindow.ScreenshotFolder -> List<RaycastHit2D>`, a
  string field, for `Physics2D.hitBuffer`); `Edge` printed element i as [i - 1] (element 0 as `[]`). Both use the
  measured base now; the example paths above were printed before the fix.
- Found with it (2026-12-16, a play session of WORKSTATION's, the user's report): "ObjectPicker.type -> Type
  ShipDefinition". The object field's Select window kept the type of the field it last opened for after it was closed:
  `ObjectPicker.Close` emptied the scene, the entries and the current value, not `type`, and `ClearTypeCaches` (before
  every unload) only called `Close`. `Close` now drops `type` too; `ObjectPicker.Reset` (from `ClearTypeCaches` and the
  project's close) also drops a selection no field took (`result`, which can be a script's object). A double click's
  selection survives `Close` as before, for its field to take on the next draw. Built; the reload not repeated (it needs
  the picker opened in the GUI editor).
- The snapshot refused on WORKSTATION (2026-12-16, the user's ask): "The GC roots of the old scripts could not be read
  from a snapshot of the process: InvalidOperationException: Could not create snapshot to process. Error 1450" (ClrMD's
  text for PssCaptureSnapshot's VA clone failing with ERROR_NO_SYSTEM_RESOURCES). Every leak report fetched from the
  portal (`sessions --remote`, all machines, the 12 sessions with warnings): WORKSTATION (RTX 5070 Ti, Vulkan, 32 GB) 6 of
  6 refused, at once ("snapshot 0 ms"), from 2026-11-27 (working set 1.9 GB) to 2026-12-16 (4.2 GB); SERVER-A8 (780M,
  Vulkan, 28 GB) 2 of 2 taken, in 7.2 and 7.5 s with 4.6 GB working sets. Measured here (scratchpad `snapprobe` of that
  session, ClrMD 4.2's `CreateSnapshotAndAttach` as the editor calls it): the clone is charged as much commit as the
  process's private memory while it exists (2 GB committed: the system's commit 30.07 -> 32.08 GB; 6 GB: 34.05 -> 40.07
  GB, the system-managed page file growing the limit from 38.28 to 41.15 GB, so it was taken); a native debugger
  attached (DEBUG_ONLY_THIS_PROCESS) changes nothing; a job's memory limit below the clone's charge ends the process
  with a stack overflow, not an error (not WORKSTATION's case). Likely, not proven: WORKSTATION's commit limit cannot
  take a second copy of the editor's private memory (a fixed or no page file); its private commit and limit were never
  recorded, and NVIDIA's mappings are not ruled out. Nothing on the web names this failure. The refusal's warning now
  says what it had to go on (`LeakRoots.Capture` / `MemoryState`): the error's text, the editor's private memory ("which
  the copy is charged again"), the system's commit and limit and the RAM, so the next one tells. Checked through the
  built editor (the text for a made-up refusal); a real refusal not seen here.
- Open windows are saved (type, ImGui id, serialized fields) before a reload, before play mode and as they change
  (`Library/EditorWindows.txt`), and restored on the next frame. Their capture runs before the scene unloads, since
  references to scene objects are only written for objects of the current scene.
- User callbacks run guarded: an exception is logged once per message, `ImGuiP.ErrorRecoveryTryToRecoverState`
  (with ImGui's own assert, log and tooltip switched off) closes the scopes left open, and an unbalanced
  Begin/Push is reported as an error.
- Test hook: `menuitem=N;Tools/Item|M;Window/Other` runs `[MenuItem]`s at frames N, M (with `touchscript=` for a
  reload, `playframe=`/`stopframe=` for play mode and `buildgame=` for a player build).

## Images from editor scripts: a texture in a window, PNG files (2026-12-20)

- Asked for by a game's generator window (it draws a preview of what it makes and bakes textures into the project):
  two things a game's editor scripts could not reach.
- `EditorGUILayout.Image(Texture2D, width, height)`: a texture drawn at a size, upright whichever way its rows are
  stored (`bottomUp`: imported images; a texture made from pixels has its top row first). An ImGui item (hover, its
  rectangle); a null or invalid texture takes the room only. The editor's own `EditorGui.Texture` (ImGui's texture
  reference of a `GpuTexture`) stays internal. A script's preview is a `Texture2D` made from RGBA pixels and given
  new ones with `SetPixels` (it uploads again on its next use).
- `ImageConversion.EncodeToPNG(rgba, width, height, bottomUp, compact)` and `EncodeToPNG(Texture2D, compact)` in the
  engine (`LELEngine/Assets/ImageConversion.cs`, Unity's name): the PNG writer that was the editor's internal `Png`
  (screenshots, impostor atlases, the progress bar's test shots now call it). Plain: unfiltered rows, the fastest
  compression. `compact`: each row with the PNG filter of the five that leaves the smallest sum of its bytes read as
  signed, RGB when no pixel is transparent, `CompressionLevel.Optimal`: for files kept in a project (a smooth 2048
  image with a dithered last bit: 2.2-3.3 MB). A filtered byte's size must not go through `Math.Abs((sbyte)x)`: -128
  throws (the first bake with it did).
- Verified through the game: its bake writes six 2048 faces with `compact`, the engine imports them as a cubemap and a
  scene draws them; its window's preview shows in a batch editor's screenshot.
- Found on the way: a batch editor's commands keep the windows they named among those whose code they run
  (`HeadlessUI.named`), and a script's window named once held the old scripts through every reload after ("still
  referenced ... HeadlessUI.named ... ScriptWindowPanel.Window"). `EditorExtensions.OnDomainUnloading` now drops the
  scripts' windows from it (`HeadlessUI.ForgetScriptWindows`). Verified in a batch editor: the script's window named
  by `elements`, a script's file time changed, `refresh`: "Previous script assembly unloaded (1 GC passes)", where the
  same steps gave the warning before.

## Pinging and moving assets from editor scripts (2026-12-18)

- `EditorGUIUtility.PingObject(target)` (Unity's): shows where an object is without selecting it, as a click on an
  object field does: a GameObject or component of the open scene flashes in the hierarchy, an asset or an asset's path in
  the Project panel (its folder opened, the row scrolled into view). Setting `Selection.activeAssetPath` alone selects
  the file for the inspector but leaves the Project panel where it was; a "Show Asset" button wants both.
- `EditorUtility.MoveAsset(from, to)`: an asset file or folder renamed or moved as the Project panel does
  (`EditorApplication.MoveAsset`: GUID kept, the open scene, selection and scene lists following, a scene's own folder
  along); an error message, or null. `AssetDatabase.MoveAsset` moves the files and the loaded assets only.

## Scene saved hook (2026-12-16)

- `ISceneSaved` (`LELEngine.Editor/SceneSaved.cs`, Unity's EditorSceneManager.sceneSaved): every class of the editor
  scripts that implements it (a constructor without parameters) is made and called with the scene and its path after
  the editor wrote a scene's file (`EditorApplication.SaveSceneTo`, so the menu's Save, Save As, the CLI's `scene save`),
  the scene still open; in the classes' name order. An exception is logged ("[Editor] Type, after X was saved: ...")
  and the save stands. Found the way build steps are (`IPreprocessBuild`). Made for a game's assets kept from a scene's
  contents (what a level holds, for code that runs while the scene is not loaded).
- Seen on the way (fixed the same day): opening and saving a scene with nothing changed rewrote prefab instances'
  `m_LocalPosition` / `m_LocalRotation` modifications by float noise, larger far from the world's origin (4e-4 under a
  parent at about (-1850, 0, -2700); 1e-5 near the origin). Not the scene's load or save: the navmesh carver moved every
  carving box / cylinder obstacle's transform to its carved pose and back through world space at every job, edit mode
  included (`notes/physics/navigation.md`, "Carving obstacles").
- Verified through a game: its hook wrote its asset at a CLI `scene save` (and the log line), its tests 953.

## Preferences sections, EditorPrefs, placement of new objects (2026-12-18)

- The user's ask: editor scripts add entries of their own to the Preferences window, listed below the editor's own after
  a line (a game's first one: its new objects on its own plane, on and off). Unity's API: a static method without
  parameters marked `[SettingsProvider]` returns a `SettingsProvider("Preferences/Name", SettingsScope.User)` with a
  `guiHandler` (or an override of `OnGUI`), `label` (the path's last part by default), `keywords`, `OnActivate` /
  `OnDeactivate` (another section chosen, the window closed, the scripts reloaded). `EditorExtensions` calls the methods
  at each script load (`AddSettingsProvider`; a provider of the project's scope only warns: the Project Settings window
  does not list them yet), sorted by path; `PreferencesWindow` lists them after a separator (a deeper path indented),
  remembers the chosen one by its path over reloads and draws it through `DrawSettingsProvider` (the window context of
  `EditorGUILayout`, the section's label width, ImGui's state recovered and the error logged once, as an editor
  window's `OnGUI`). Anchors `preferences:<label>` as for the editor's sections.
- `EditorPrefs` (Unity's: Get / Set Bool, Int, Float, String, HasKey, DeleteKey, DeleteAll): the scripts' values in the
  editor's preferences.json (`EditorPreferences.Prefs`, invariant text, saved a moment after a change, read back when
  another editor changes the file); automated runs keep them in memory only (no preferences file unless
  `preferencesfile=`). `DeleteAll` clears only the scripts' values.
- `ObjectPlacement`: where new objects go, `notes/editor/scene-view-drops.md`.
- Verified in a batch editor on a game (`open Preferences`, `click item:<label>`, `screenshot Preferences`): the game's
  section after the line, its toggle drawn and clicked; its placement on and off through the GameObject menu.
