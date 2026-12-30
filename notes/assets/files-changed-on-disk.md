## Files changed on disk: what reloads in the editor (2026-10-31)

- The user's ask: every kind of file changed outside the editor must come back in by itself. Audited and verified in
  a live editor (scratchpad `MergeProbe`, `ReloadProbe.Setup` / `SetupMore` / `Report` via CLI `exec`, files
  edited by PowerShell). The asset watcher (debounced 0.5 s) runs `RefreshAssetsIfChanged` -> `AssetDatabase.Refresh`
  (also drops the meta cache: import settings are read again), then each cache below; the settings watcher runs
  `RefreshSettingsIfChanged`; `ScriptDomain` has its own watcher.
- Changes on disk import when the editor is in front (2026-11-18, the user's ask: reverting files one by one in git or
  an IDE broke the editor, which imported every step: builds of half-reverted scripts, scene reloads and merges of half
  the change). `EditorApplication.ImportsPaused` (asked once a frame, `EditorFocus.IsInFront`: on Windows the foreground
  window belongs to the editor's process, so the Audio Studio, the UI Builder and its own dialogs count; elsewhere the
  main window's focus): the watchers only note changes, and `RefreshAssetsIfChanged`, `RefreshSettingsIfChanged`,
  `ReloadSceneIfChangedOnDisk`, the start of a script build (`ScriptDomain.Update(startBuilds)`) and the inspector's
  prefab preview wait. Back in front everything imports together ("[Editor] Back in front: importing the files changed
  meanwhile"), as Unity's Auto Refresh. Waiting changes are not busy work (`IsBusy`, CLI `wait idle`).
  Verified with scratchpad `bgimport/test.ps1` of session 0ec30c68 (scratch project, another process's window put in
  front): in the background a new script written three times (the middle one does not compile) and the scene's camera
  renamed on disk: nothing for 4 s; in front: one build without errors and one scene reload; in front a change imports
  at once; in the background `refresh` imports at once.
- Automated and batch runs wait too (2026-11-19, the user's correction: they imported in the background, so an agent's
  edits one file after another each started a build that the next edit made useless). They are never in front: a
  command is the automation coming back to the editor. Every CLI command but `quit`, `help` and `refresh` first calls
  `EditorApplication.ImportPendingChanges` ("[Editor] A command came: importing the files changed meanwhile"), and
  `refresh` / Assets > Refresh / `EditorAutomation.RefreshAssets` call `ImportChangesNow` (also compares the scripts on
  disk with the last build, `ScriptDomain.BuildChangedNow(checkFiles)`: a file written a moment ago). Either starts an
  import on request (`importingOnRequest`): the editor imports as in front until nothing is left (`ImportWorkLeft`:
  changes noted, a build running or waiting, the open scene's reload; `IsBusy` counts the scene's waiting reload too), so
  a command followed by `wait idle` sees every change loaded. Test hooks that write files (`touchscript=`,
  `replacetext=`) call `RequestImport` (the next frame imports). The command runs at once, not after the import: wait
  for `Busy no` before reading what changed. `pauseimports=` is gone.
- Scripts changed while a build runs (2026-11-19, same correction): the build is not loaded ("[Scripts] Scripts changed
  while they compiled: that build is dropped, the next one compiles every change"; `ScriptDomain.buildOld`, checked
  against `startedSources` = `SourceStamp(project, true)` when the build started; the watcher's late word about a file
  the build already has clears `sourcesChanged`), so the scripts reload once. It is not killed: measured on a 300-file
  scratch project, `dotnet build` killed 1.2 / 2 / 3 s in still wrote obj/Game.dll 1.0-5.8 s later, with
  `-m:1 -nodeReuse:false` as well (the compiler server, VBCSCompiler, compiles on after its client dies);
  `UseSharedCompilation=false` would stop that but costs 3-4 s per build. And a compile that ends after a script was
  written leaves obj/ newer than that script, so MSBuild (dates only) skipped the next compile and the old code loaded
  as the new one: this was already so before (an edit during a build could leave old code loaded, silently), and showed
  as soon as builds were dropped. `StartBuild` now deletes the obj/ assemblies (`ScriptBuilder.IntermediateAssemblies`)
  when the scripts changed since the last build and none is newer than them (`CompiledLooksNewer`; also a file put back
  with an older date), and for Rebuild Scripts (`RequestBuild(true)`), so the compile runs.
  Verified with scratchpad `bgimport/test2.ps1` (fresh project, 300 scripts, builds ~3 s, an automated editor only
  watched through its stdout): a checkout of 300 scripts + the scene in the background imported nothing for 4 s, one
  command gave one build, one domain reload and one scene reload; three writes (one broken) the same, loading the last;
  a second write 0.3 / 0.8 / 1.5 / 2.2 s after a build started: that build dropped, one reload, the last version loaded
  each time (before the forced compile: the 0.8 s case loaded the first version); 3.5 s (after the build ended): two
  builds, as it should. Hooks: `touchscript=` + `replacetext=` with no command: one script reload, one scene reload.
  Batch `-listen`: nothing in 5 s, `status` imported, the new version loaded.
- A game build that finishes during play mode or a test run, then a test script changed (2026-11-30, found when a
  test ran against the game's old code): the game's build records its sources at once (`RecordSources`, the record
  describes Game.dll on disk) but its reload waits (`pendingReload`). The next build judged the game current by that
  record alone (`IsAssemblyCurrent`), so it was tests-only, and when it too finished during play it replaced the
  waiting reload: after play only the tests were swapped, the old game stayed loaded with new tests. Now
  `StartBuild` does not build the tests alone while a game reload waits (`gameWaits`): the build is a whole one
  (MSBuild finds Game.dll current and copies it), and its result loads the game and the tests after play; and a
  tests-only result arriving while a game reload waits only gives that reload its tests (`OnBuildFinished`), never
  replaces it. Compiled only (`dotnet build` of the editor); not run. To check: in play mode change a game script and
  let it build, then change a test script and let it build, end play, run the tests: they see the new game code.
- A batch build can update the shared DLLs and source records while another editor has older
  assemblies loaded. `ScriptDomain.StartBuild` now requires the game source stamp of the live
  domain (`loadedSources`) to match before choosing a tests-only build. A deferred reload carries
  its own stamp in `BuildResult.GameSources`. If scripts and UI change together, the editor waits
  for a successful game build before applying the UI, after the domain swap and before restoring
  the scene. A tests-only build lets the existing documents take the UI changes once idle.
  That deferred reload is import work (`UIReloadReady`, 2026-12-29 nightly fix): an editor that is not in front (an
  automated one) runs it at the next command, and `IsBusy` holds `wait idle` until it is done. Before, a tests-only
  build that waited for play mode or a test run to end left the reload stuck: by then imports were paused again and no
  command resumed them, so the documents kept the old UXML and USS until another file changed.
- `UIDocument.RebuildTree` tracks UXML cloned during the build, including in custom controls
  constructed before attachment. `UIAssets.ReloadChanged` parses the changed files together, then
  `UIRuntime.ReloadDocuments` rebuilds each affected document once. A style-only edit invalidates
  styles and keeps the existing controls. The UI Builder also uses this path through `NotifyReloaded`.
- Verified with a live batch editor and a second process building the same scratch project.
  The original editor picked up the nested label, style and new script version. Keyboard submit
  and pointer clicks reached the new button. Editing tests alone kept the same game instance.
  A deliberately broken game build kept the last working UI until the next successful build.
- The refresh looks at what was written, not at the project (2026-12-05, the user's report: a progress bar and a
  freeze at every save of a scene, a prefab or an asset). The asset watcher told only "something changed", also for
  the editor's own writes, and `RefreshAssetsIfChanged` then read every meta file again (`AssetDatabase.Refresh`) and
  ran the assets' import's look over every model, image, material and graph. Now the watcher notes which files
  (`ChangedAssets`, `LELEngine.Editor/Project`): a Changed event gives the file's path; Created, Deleted, Renamed, the
  watcher's Error (events lost), more than 256 files, `ImportChangesNow` (Assets > Refresh, CLI `refresh`, the test
  hooks) and a file of a kind not known here (a shader's include, a model's side file) give `Everything`: the whole
  look, as before. `ChangedAssets.Take` (main thread; the flag is cleared before, the notes are made before the flag
  is set) sorts the written files: a meta file -> its asset, and the index is read again (`Set.Index`; it also drops
  the meta cache); a model -> looked at (its import and its fields depend on the file and its meta only); an image ->
  every image of its folder is looked at (a cubemap's faces and a volume's slices are files of one folder:
  `TextureAssets.GetSourceFiles`); .shader, .material, .vfx -> the shaders' look, over the whole project (it lists
  every unit anyway, and only a whole look drops the errors of units that are gone); scenes, prefabs, .asset, scripts,
  .uss / .uxml / .svg, fonts, clips, controllers, timelines, physics materials, audio -> no import's look at all
  (`ChangedAssets.NotImported`). The rest of the refresh is as it was (the caches' stamps: UI assets, ScriptableObjects,
  shaders, materials, textures, VFX, clips, prefabs, audio, the open scene's check), so a file changed outside still
  reloads whatever its kind.
  Measured on New Frontier (7,426 files under Assets, Flight.scene open; Debug editor, 780M, hidden, the frame trace's
  slowest frame of the refresh, three rounds each): the whole look 423-452 ms (what every save cost before); a
  ScriptableObject's file written 13-14 ms; a material's 70-72 ms (the shaders' look reads every material file).
  Verified on a scratch project (hidden editor, files written from PowerShell, a command each time): an image's
  pixels written -> 1 image baked; its meta file written -> baked again; a model written -> imported and its field
  built; a material and the open scene written with the same bytes -> nothing imported; an image added -> its meta
  made and it baked; an object renamed in the scene's file -> the scene reloaded with the new name. Not checked: the
  GUI editor in front (the watcher's own timing instead of a command), a six-file cubemap's face written, a checkout
  of thousands of files (falls to `Everything`).
- Already worked: `ProjectSettings/Project.json` (`ReloadSettingsFile`, every field), `ProjectSettings.asset`
  (`ProjectSettings.Use`), models (`ImportChangedModels`), prefabs (`PrefabCache.ReloadChanged`, instances rebuilt),
  ScriptableObjects (`ScriptableObjectAssets.ReloadChanged`), .uss / .uxml (`UIAssets.ReloadChanged`), audio clips and
  the project's audio (`ProjectSettings/Audio.lelaudio`, through the settings watcher: `RefreshAudioIfChanged`, made
  or deleted too, not while the Audio Studio holds unsaved edits), game / editor / test scripts (domain reload), the open scene (see `notes/assets/scene-changed-on-disk.md`).
- Did not, now do (all in place: the loaded objects keep their identity, so scenes, components and windows holding
  them follow; one console line "[Editor] Reloaded (changed on disk): ..." from `EditorApplication.ReloadChangedAssets`):
  - shaders and their includes: `ShaderProgram` keeps the files it read (`ReadStages(..., files)`: the .shader and
    every include) and their stamp; `SourceChanged` / `Reload()` read the file again into the same object
    (properties, render state via `ShaderRenderState.CopyFrom`, instancing support), delete the GL program and start
    a new build, and reload the keyword variants and the instanced variant in place (a failed instanced variant may
    link now). `InternalStorage.ReloadChangedShaders` then gives the loaded materials of those shaders the properties
    they gained (`ResetToShaderDefaults(false)`). A shader that does not build logs "[Editor] ... does not build" with
    its log (the old program is gone: the objects draw nothing until the file is fixed, then they come back).
  - materials: `InternalStorage` stamps material files when loaded / registered / saved (`Material.Save` ->
    `MaterialWritten`), `ReloadChangedMaterials` -> `Material.ApplyBytes` (built-in engine materials skipped).
  - images: `TextureAssets.Entry.Sources` (the image files of the asset: one, six faces or volume slices, plus the meta
    file) with their stamp; `ReloadChanged` -> `Reimport` (import settings changed in the meta file too; same shape:
    the texture object is kept). UI images (`LoadForUI`, png / svg of UI documents) keep stamps too and read the file
    again into the same `Texture2D` (they ignore import settings).
  - physics materials 2D, VFX graphs, animation clips, animator controllers: `AssetFileStamps` (new, internal: the
    stamps of one cache, `Note` on load / save, `Forget`, `Moved`, `ReloadChanged(loaded, apply, tag)`), applied with
    `Documents.ReadObject` into the object / `ApplyBytes` (which bump `Version` and raise `Changed`: VFX programs
    recompile, animators re-bind).
- Not covered: fonts (.ttf, `UIAssets` fonts have no stamps), a prefab open in prefab mode changed on disk.
- A domain reload drops the clip / controller caches (a report after a script change reads them fresh: Version 1);
  check in-place reloads in a round without script changes.
- Verified (live editor, Release build): texture 64 -> 32 -> 16 -> 4 px (material's and component's references, the
  UI image too), maxSize in the meta 8 -> 2, material color, shader property added (material got it) and the fragment
  output changed (screenshots: magenta, cyan; GPU-driven instanced variant), a syntax error logged and recovered,
  ScriptableObject, physics material, clip length / controller duration / graph zoom (Version 2 / 2 / 3), model
  bounds, prefab field, gravity in ProjectSettings.asset, StartScene in Project.json, an editor script edit.
