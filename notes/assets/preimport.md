## Assets' full import before the project opens (preimport, 2026-11-25)

- The user's ask: after a project is chosen (and when the command line names one) a preimport that makes every cache the
  editor and play mode load assets from, so nothing is made at first use; the same full import for an asset added,
  changed on disk, given new import settings or reimported; an open with a complete Library only looks. Its screen: a
  small window of its own before the editor's window, looking like the progress bar (the user's correction: the first
  version showed the bar over the editor's window). Kept to what the game needs (the user: what can come later and the
  game does without may stay): models imported (Library/ModelCache, materials extracted), images baked as builds ship
  them (Library/TextureCache: `EditorTextureBakes.NeedsBake` / `BakeNow`), every mesh's distance field at the uniform
  shape, the one every unstretched renderer uses (Library/DistanceFieldCache: `DistanceFieldBaker.Store`
  `ModelFieldsCurrent` / `BuildModelFields`, record `models.txt`: model, stamp, field files). Not: thumbnails (the user:
  skip them), fields of stretched shapes, static batches, clouds. Shader binaries joined it on 2026-12-01
  (`Library/ShaderCache`, the shaders' errors in the Console: `notes/assets/shader-import.md`).
- `AssetPreimport` (`LELEngine.Editor/Project`): `FindWork` (models by `ModelAssets.FindOutdated` on the main thread,
  images and fields looked at on worker threads), `Run(title, overFrames)` under one `Progress` task: models on the main
  thread (material assets), images and fields listed again after them (an import extracts images and writes its meta
  file), then the images on worker threads (`ProcessorCount / 4` at once, 2..6; each bake spreads itself over the cores)
  while the fields build on the main thread in an atlas of their own (as a build bakes them). A summary line: "[Editor]
  Assets imported in N s: ...".
- Where: `AssetPreimport.Opening`, in two halves. `Begin` (`MainWindow.BeginPreimport`, called by `Program.RunEditor`
  as soon as the project is known: the first thing for a command line's project, right after the chooser for a chosen
  one) shows the bar and reads the asset index and looks at every asset (counted on the bar: "Looking at the assets",
  then the import's own count) on a worker thread, while the editor makes its preferences, reads the project's
  graphics API and makes its window and device (the user's correction: with many assets the bar came only after the
  index and the look). `Finish` in `MainWindow.Create` (the window made hidden, its context current, before
  `placement.Restore` shows it) waits for the look and imports; `ChooseProject` after File > Close Project runs both at
  once (`BeforeOpen`) before `OpenProject`. What the imports loaded (materials, their shader, textures read from the
  images) is dropped with `InternalStorage.Clear`. Its bar is `ProgressOverlay.Standalone`: the same panel (560 x 70 at
  96 DPI, the scale of the monitor under the mouse: `GetDpiForMonitor`, GLFW initialized first for the process's
  per-monitor awareness) as a window of its own (layered, a taskbar button, never activated) in the middle of that
  monitor, painted by the bar's thread (started without the editor's window; `Start` with it gives the owner later),
  shown at once (no `ShowDelay`). Not a GL window of its own: a second OpenGL context shares nothing with the editor's,
  so the shaders and materials a model import makes would die with it. Then the editor opens the project as
  before; its step "Importing assets" (was "Importing models") skips its look right after `BeforeOpen` (`TakeImported`),
  else runs it with its own bar over the window (hidden runs: `hidden=1` has no window to show). Batch editors (no UI)
  import models only, as before: a build bakes what it ships, and a CI's fresh Library would bake every image and field
  of the project, the fields on a software renderer.
- After the start: `RefreshAssetsIfChanged` -> `ImportChangedAssets` (over the files the watcher saw written, the
  whole project only when that is not known file by file: `notes/assets/files-changed-on-disk.md`, 2026-12-05; loaded
  models reload as before; the look shows no bar, the import fills the "Importing changed files" one), texture Apply (per image, before
  `TextureAssets.Reimport`), model Apply (one and several, before the scene's reload), the Project panel's Reimport of an
  image (forced: `TextureBaker.Forget`, then the bake). The bakes on a load's worker thread or in the background stay for
  a texture loaded before its import (changed while the editor was in the background).
- Verified on a scratch project (batch `-createProject` plus TestGame's 17 images and 11 models; Debug, Intel Arc iGPU):
  OpenGL 6.7 s before the editor's window (11 models, 17 bakes, 11 fields), then the load 449 ms with the step's look 34
  ms; Vulkan 7.2 s, the step 4 ms (skipped). The bar's window shown (its log line: "The progress bar's own window shown
  N ms after the process started") at 1958 ms when begun in `MainWindow.Create`, 1039 ms when begun first in
  `RunEditor` (a bare `-help` process takes 100-300 ms), the editor's window and device at 8.4 s; `progressshots=` frames of the small window ("Importing assets of PreProj
  94 % 5 s", "Textures/MRARSpec.png (38 / 39)"); an image added and another's meta file changed, CLI `refresh`: 2 bakes
  in 0.4 s; the inspector's Apply of Max Size 128: baked in 0.1 s, then reimported from it; a model's Apply (Scale Factor
  2, hidden editor): imported and its field built in 0.2 s. Not checked: a large project (the look's time with a complete
  Library, five 4K bakes at once in memory), a project chosen after File > Close Project, another DPI or monitor.
- Distance fields only for a GI that can read them (2026-12-19): with voxel cone tracing by voxel cones the import makes
  none (`EditorApplication.ImportedFields`, `DistanceFieldBaker.NeededBy` before the project opens); the rule and the
  builds' side: `notes/platform/player-build.md`.

## One Library for several checkouts (2027-01-01)

- The user's report: a worktree whose `Library` is a junction to the main checkout's did not use its caches. The junction was
  followed, the stamps did not match: git had written the files with CRLF in the worktree and LF in the clone, and every
  file's time differs between checkouts. Textures counted the meta file's raw bytes, distance fields those and the model's
  (an .obj is text too), models the source's size and time. Of one project, in the worktree, 619 models, 751 images and the
  fields of 604 models were to be made again; now none, and none either when the two are opened in turn.
- What counts is what a file holds (`FileContents`): a text file as its text with LF, a binary one (a zero byte in its first
  8000, git's rule) as it is. The library cache server's keys come from the same, now for models in text formats too.
- So that contents are not read at every open, a cache keeps the sizes and times of up to 8 files known to hold them, one
  for each checkout: lines after the first in `TextureCache/*.ktx.stamp`, `ModelCache/*.lelmodel.stamp` (the source's size and
  time in the import's own stamp, its contents, then the other files), several lines a model in
  `DistanceFieldCache/stamps.txt`. Stamps of an earlier engine count with either line ends and are left as they are, so
  that engine goes on using the same Library.
- A model imported by an earlier engine has no record of its contents: the checkout it was made in writes it at its next open.
  A worktree opened before that imports the models once.
- Still made again when another checkout had the Library last: the scripts (`ScriptAssemblies`, their sources and the engine
  are the checkout's own), static batches, shader records, thumbnails: seconds. Two branches with different contents under one
  GUID take turns in its one cache file. Two editors with one Library at the same time were not tried.
- Checked by counting what the import would do (old and new engine, both checkouts, in turn), with one digit of an .obj changed
  at the same size and one import setting: exactly those two were found; a batch test run with a shared Library.
