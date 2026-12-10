## Build steps of the editor scripts (`IPreprocessBuild`, 2026-12-09)

- The ask: a game needed some of its assets to ship changed in a build only (a field set on a set of assets the
  project's own data decides), while the editor keeps them as they are. Unity's `IPreprocessBuildWithReport` is the
  pattern; the engine had no hook a project's code could run in a build.
- `IPreprocessBuild` (`LELEngine.Editor/Building/BuildPreprocess.cs`, public): a class of the editor scripts
  (Game.Editor.dll) implementing it is made (a constructor without parameters) and called before every game build, on
  the editor's main thread (it may load assets), by `CallbackOrder` (default 0), then by its full name. It gets a
  `BuildPreprocess`: the build's scenes (the start scene first), Release or not, `Log(line)` into the build's log, and
  `Edit<T>(asset)`: a copy of a ScriptableObject asset (`ScriptableObject.Instantiate`, the asset's name kept) that the
  build ships in place of the asset's file. Every step asking for the same asset gets the same copy. The project's asset
  is not touched, in memory or on disk.
- `BuildPreprocess.Run(editorAssembly, settings, log)` runs the steps, writes each copy as a JSON document
  (`Documents.WriteObject`), destroys the copies and puts the documents into `BuildSettings.EditedDocuments` (by asset
  path). An exception in a step, or a step that cannot be made, fails the build before anything is written ("Error: the
  build step X failed (...); nothing was built."). The log names every step ("Preprocess: X") and the assets shipped
  changed.
- `GameBuilder.Build` converts an edited asset from its document instead of the file (`ConvertDocument`'s `content`;
  on a failed conversion the edited JSON is written as is, never the original file) and logs how many of the edited
  assets it shipped ("the others are not part of the build"). Only an asset the build ships anyway is written: the
  dependencies are collected from the files, so a reference a step adds is not followed.
- Who calls it, each on its main thread before the build: the Build button (`ProjectSettingsWindow.StartBuild`, before
  the distance fields and the build task), `TestHooks` (`buildgame=`) and batch `-build` (`BatchMode.BuildGame`). The
  light batch path (`-build` alone) now loads Game.Editor.dll too, into the same `GameLoadContext` as Game.dll
  (`CompileScripts`), not registered in `TypeRegistry`; a whole batch editor (`-executeMethod` / `-listen` with
  `-build`) uses its own loaded editor scripts.
- Verified (2026-12-09) on a game project with one step editing eight ScriptableObject assets: a light batch `-build`
  ran it on the main thread ("Preprocess: ..." in the log, "Shipped 8 of the 8 assets the build steps changed"), the
  built documents (read back with `Documents.Convert` to JSON) held the change, the project's files did not. Not
  checked: the Build button and `buildgame=` (same call before `GameBuilder.Build`), a failing step.
