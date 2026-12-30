## Scene loading

### Objects detached during unload

An earlier root's destruction callback may return a later root's child to a pool.
The newly detached root is missing from the original root list. `Scene.Unload`
finishes objects still owned by the scene before clearing destroy queues and
disposing physics. It also checks ownership before destroying a root from the
original list, since callbacks may move it into a surviving scene. Keep normal
resource release for inactive components. In particular, disabled visual effects
retain their GPU buffers until disposal, so skipping a detached effect could
retain a script assembly through the shared counter pool.

- `LELEngine/Mono/SceneManager.cs` (+ `SceneLoadOperation.cs`), Unity-like. `LoadScene(path, mode)` loads and
  activates now. `LoadSceneAsync(path, mode, allowActivation)` reads on a loading thread (the scene document and its
  assets inside an `AssetLoadScope`, no GL calls), then `SceneManager.Update()` prepares the recorded assets on the
  main thread (shader compiles, texture and mesh uploads) within `BackgroundLoadingBudget` ms per frame (at least one
  asset), then activates. With `allowActivation: false` the scene stays loaded but invisible (`IsLoaded`; nothing of
  it runs or draws) until `AllowActivation = true` / `Activate()`; scenes activate in request order (a held one holds
  the later ones, which still prepare). Also `Cancel()`, `UnloadScene(scene | path)`, `GetSceneByPath`,
  `MoveGameObjectToScene`, `DontDestroyOnLoad`, events `SceneLoaded` / `SceneUnloaded` / `ActiveSceneChanged`.
  Single unloads every loaded scene but DontDestroyOnLoad, Additive adds.
- A load cancelled while it still waited in the loading thread's queue (2026-12-15): the thread skipped it
  (`ReadNext`: `CancelRequested`) and nothing else touched it, so it stayed `Queued` in the list for good, and since
  scenes activate in request order, every scene asked for after it loaded and never activated (a game that cancelled a
  load and asked for the same scene again kept its player in a loading screen). Now `UpdateOperations` drops it
  (`SceneLoadOperation.TryDropQueued`: cancelled, `Completed` raised). The drop and the read's start take one lock
  (`gate`): a read that began first goes on and its scene is discarded as before; one that comes after finds it
  cancelled and reads nothing (`Read` returns). Test: a game's test holds the loading thread on a first load through
  `SceneManager.SceneRead`, cancels a second one in the queue and asks for a third: the third activates (it stayed
  `Loaded, 100%` before the fix).
- A cancelled load leaves the operations list before its `Completed` runs (2026-12-16), as a failed or activated one
  already did: the queued drop, the discards of a cancelled read scene in `UpdateOperations` and `UnloadScene` raised
  it first, so a handler that loaded or unloaded scenes changed the list under the loop (`UnloadAll` from a handler:
  `ArgumentOutOfRangeException` at the `RemoveAt` after it; an unload of an earlier load: the wrong element removed, a
  pending load skipped for the frame).
- Hosts call `SceneManager.Update()` and `UpdateScenes(dt)` every frame (all loaded scenes phase by phase, one
  fixed-step accumulator; each scene keeps its own Physics2D world), draw `GetRenderLists`, and set `Lifecycle`
  (`StartLifecycle(true)` in the player, Edit / Play in the editor). `Camera.main` and `DirectionalLight.This` go
  through `SceneManager.MainCamera` / `MainLight` (active scene first). `UnloadAll` releases no asset.
- Several loaded scenes (2026-12-13, found when a game first kept objects in DontDestroyOnLoad across a Single load:
  that scene is created on first use and stays first in the loaded list, the next scene after it):
  - The runtime UI's input went scene by scene (`Scene.BeginFrame` called `UIRuntime.ProcessInput(this)`), and a call
    with no panels clears the frame's UI events: the DontDestroyOnLoad scene, first and without panels, dropped every
    click and key before the scene with the UI saw them. Now `Scene.UpdateScenes` calls
    `UIRuntime.ProcessInput(scenes)` once a frame after every scene's pending starts, with the panels of every playing
    scene together (sorting order, then scene order); no playing scene (edit mode): nothing is touched, as before.
  - `Transform.SetParent` under an object of another scene moves the object with its subtree into that scene
    (`Scene.MoveRootTo`: its components get OnDisable and OnEnable, so physics bodies and per-scene registrations
    follow), as in Unity; it stayed in its own scene's lists before, drawn, updated and unloaded with a scene its
    parent is not in.
  - A move (`MoveRootTo`, so `MoveGameObjectToScene`, `DontDestroyOnLoad` and `SetParent` across scenes) takes the
    subtree's pending destroys with it (2026-12-15): a child or component destroyed earlier in the frame was taken out
    of the old scene's destroy queues and put in no other, and stayed in the new scene dead for good (no OnDestroy,
    resources never released); `Destroy(x, delay)` of a moved object stayed with the old scene and was lost when it
    unloaded. Now both queues' entries and the timed destroys move to the target scene. Not run in the editor.
  - The editor's Hierarchy and the CLI's `hierarchy` show play mode's other loaded scenes under the active one, each
    under its name (`notes/editor/console-preferences-theme.md`).
- GL work off the GL thread: `GraphicsThread.HasContext`; a `ShaderProgram` created without a context compiles on
  first use (`EnsureBuilt`), textures and meshes upload on first use (`Texture.Handle`, `GeometryPool.Prepare`);
  `InternalStorage.Sync` guards the caches. Unloading frees the textures and meshes no loaded or loading scene uses
  (`ReleaseUnusedAssets`, off in the editor; `GeometryPool` reuses freed ranges).
- Every load logs `[SceneManager] <path>: read N ms (textures N: N ms, meshes ..., per asset kind), GPU N ms in N
  frames, activated in N ms` (also `SceneLoadOperation.Summary`).
- A load for the running game reads through the prefabs it meets (2026-11-19, next section): what the game will
  instantiate later is loaded and prepared with the scene.

## Parallel variants in asynchronous scene loads (2026-12-24)

On devices with parallel shader compilation, a GPU-driven scene load expands instanced shader sources
on the reader thread. The context thread submits those programs within the preparation budget. If an
asset's base or instanced program is still building, the load yields and checks on the next update.
Synchronous loads still complete in the calling frame. A loaded scene can additionally be passed to
`Rendering.ViewPreparation` before activation to prepare actual graphics pipelines. See
`notes/device/vulkan-cpu-path.md`.

For a single-scene background load with baked navigation, `SceneLoadOperation` starts a worker that links
the baked tiles alongside GPU preparation. `Prepare` polls it before publishing `IsLoaded`. The worker
reads the bake without registering surfaces or running components. Dropping the load discards its private
worlds. Activation checks that the prepared data still applies. See `notes/physics/navigation.md`.

Vulkan also slices large uncompressed baked textures within the frame budget.
See `notes/device/vulkan-uploads-memory.md`.

## Live roots on scene activation

Subscribe to `SceneLoadOperation.Activating` before allowing activation. This callback runs on the main
thread after cancellation checks, while the old scene is still active and before the destination wakes.
`TransferRoot(source, replace)` discards an optional placeholder root in the destination and moves the
live hierarchy, including delayed destruction. Both arguments must be roots. Resolve any authored values
that should survive from the placeholder first. Cancelled loads never run this callback. Additive loads leave the source scene in place.

Components normally disable in the old scene and enable in the new one. Physics registrations depend on
that order. A started component implementing `IKeepEnabledOnSceneTransfer` keeps its enabled state across
a play-to-play transfer. UIDocument uses this to keep its live panel and visual tree. A pending Start
is still queued in the new scene. Ordinary object moves, scene unload and new scene starts keep their
usual lifecycle. Use `Completed` to access the new active scene and its registered navigation.
