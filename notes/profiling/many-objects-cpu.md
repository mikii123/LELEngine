## Scenes of thousands of objects: the per-object CPU costs (2026-12-21)

- The ask: a strategy game's benchmark scene (~3,900 units, ~37,000 components, ~12,000 drawn parts) "as fast as it
  can go, a bit of everything, without much loss of picture" (the user). Found with play sessions' hitch reports and
  then a CPU sample of the editor's main thread (below); what the engine spent per object every frame:
  - `Scene`: `Update`, `LateUpdate` and `FixedUpdate` were called on every running component (renderers included, with
    a Stopwatch each while a session records). `Behaviour.Callbacks` (`FrameCallbacks`): the per-frame callbacks a
    component's class overrides, by reflection once per class (a `ConditionalWeakTable`, so a game's script assembly
    still unloads; a `new` method hiding the virtual one does not count, as before it was never called).
    `RebuildIfDirty` sorts the running components into `updating`, `lateUpdating`, `fixedUpdating` (their order kept)
    and the loops go over those, the same checks inside (enabled, not dead). `Scene.ListsGeneration` counts the
    rebuilds of every scene's lists and the changes of the loaded scenes.
  - The passes looked through every behaviour of the frame's list for their few: the trails and custom renderers
    (`TransparentPass`), PostRender (`PostRenderCallbackPass`, every behaviour's, empty ones too), the UI documents
    (`UIRuntime.CollectDocuments`). `Rendering/BehaviourIndex`: the list sorted once by kind (by list, weakly), again
    when `ListsGeneration` or the list's length changed; every check of before is still made per item. The lists come
    from `SceneManager.GetRenderLists` (a scene's lists are new instances at every rebuild).
  - Found after it (2026-12-21, the user's leak report after a script reload: "GC roots that hold the old scripts ...
    static UIRuntime.frameBehaviours -> List<Behaviour> (dependent handle) -> BehaviourIndex.Cameras -> ..."):
    an index lives as long as its list, and two lists were static scratch lists refilled while several scenes play
    (a game's DontDestroyOnLoad scene after a scene change): `UIRuntime.frameBehaviours` (the UI's input over every
    playing scene) and `SceneManager.combinedBehaviours` (the render lists). Emptied after use, their indices still held
    the cameras, documents, trails and custom renderers they last sorted out, and the scripts' old assembly behind
    them, past play mode and a script reload. Now the UI's input takes each scene's documents from the scene's own list
    (`UIRuntime.AddDocuments`, then one stable sort by order: the same order as before) and has no scratch list; the
    combined render lists are emptied and their index forgotten (`BehaviourIndex.Forget`, `SceneManager.ReleaseCombined`)
    as soon as one scene or none is loaded again and when every scene is unloaded. Verified on a scratch project
    (`-executeMethod`): two playing scenes, a camera in one, the UI's input over both or the combined lists sorted out,
    the scenes unloaded: the camera still referenced on the build before (3 of 3 cases), let go after (3 of 3).
  - `Transform.LocalMatrix`: scale x rotation x translation put together at once (the rotation's rows times the scale,
    the position below) instead of two 4 x 4 products: the same numbers (the products add only zeros), a fraction of
    the work; `LocalToWorld` is built from it up the hierarchy at every read.
  - `GpuScene.BuildTables`: the instances' world and normal matrices on all cores (`WriteMatrices`: each instance's
    own matrices from its transform; the rest of the instance and the motion's dictionary in order, on the main
    thread); the normal matrix of an affine model from its 3 x 3's cross products instead of a general 4 x 4 inverse.
    Profiler sections inside `GpuScene.Build`: "collect, buckets", "instances written", "upload".
  - `Material.Program` (asked for several times per part per frame, by `RenderState` and the shadow / transparency
    checks): a shader with keyword properties searched its property list by name for each; `KeywordProperty` looks at
    the entry where it found it last time first (whatever changed the list, that entry's name is checked).
- Measured (780M, Vulkan, the benchmark, its project's settings, one run each): 23.2 fps (1 % low 16.0) before these;
  matrices and normal matrices in parallel 27.5 (17.6); the keyword lookup 27.8; the callback lists and the index
  30.7 (24.0), `FixedUpdate` 0.4 -> 0.0 ms, `Transparent` 6.1 -> 2.8 ms a frame. Pictures (TestGame `animate=0
  dumpframe=400`, `gi=vct` and `gi=0`, before / after): max 1/255 and 0, as two runs of the same build. Without
  `animate=0` two runs of one build differ (max 141-222: the scene moves by the clock), so such an A/B says nothing.
- Then (same day): `GpuScene.Facts` works a material out once a build (its program, instanced variant, standard values
  only, casting shadows, its index in the table: `Material.gpu*` fields stamped with the build), not for every part;
  `GameObject.ActiveInHierarchy(pass)` keeps each object's activity for one pass over the scene (the list rebuild:
  every component of every part went up to the root). 30.7 -> 35.0 fps (1 % low 25.5), `GpuScene.Build` in slow frames
  24 -> 12 ms. A first try numbered the materials before the table's empty entry 0 was added: a null in the table, the
  editor gone at the first frame (`Upload`); the entry is added at the build's start now.
- Still per object every frame (the next candidates): `Renderer.Partition`, `Scene.RebuildIfDirty` whenever an object
  is made or destroyed (a battle: every frame), the per-part pointer chasing that is left.
- Then (same day, second round): the passes over every renderer or component spent their time in cache misses (a
  renderer, its object, its materials list, its transform: several lines each, ~150-400 ns a renderer on the 780M's
  shared memory), which more cores hide (the matrices on all cores were already 0.8 ms of the build's 11). So they are
  split into facts read on all cores, in runs whose lists are joined in order, and the decisions taken in order on the
  main thread from flat arrays:
  - `GpuScene.Gather`: per renderer its sub-meshes with indices (material, layer bit, shadow / block / receive flags),
    its mesh, whether mirrored, world and normal matrices, last frame's matrix; then on the main thread the queue
    (`Material.IsTransparentIn(stamp)`: once a material a pass, the keyword variant is never asked off the main
    thread), the mirrored mesh (`Mesh.Mirrored`, made on first use), `GeometryPool.Prepare`, `Facts`, the buckets;
    then `WriteInstances` on all cores. Holds no renderer after the build (the arrays cleared).
  - `ObjectMotion`: the record (last frame's matrix) is kept in the renderer (`MeshRenderer.motionRecord`, more views
    in `motionRecords`, a released view's place reused: `Renderer.Dispose` calls `Motion.Release`), not in two
    dictionaries looked up twice a renderer a frame (2 ms); safe for different renderers on different threads.
  - `Renderer.Partition`: `PartitionFacts` (layer bit, left out, several parts, overlays, batched, the one part's
    material) on all cores; the lists in order on the main thread. `HiddenObjects` is asked on several threads.
  - `Scene.RebuildIfDirty`: runs of 1024 components on all cores from 4096; the activity memo is one int (`pass` or
    `-pass`), so two threads working a parent out write the same value. It also fills the passes' `BehaviourIndex`
    for the new running list (`BehaviourIndex.Fresh`, `Listed`, `Add`): the index's own sort looked at every
    component again after each rebuild (2.2 ms). The cameras drawing into textures are found through the index.
  - Below the thresholds (2048 renderers, 4096 components) the same code runs on the main thread alone.
  - Measured in slow frames (hitch reports, the benchmark): `GpuScene.Build` 11.4 -> 3.7-4.7 ms, `Partition` 3.5 ->
    1.2-1.8, the list rebuild 6.2 (13.4 once) -> 2.3; the render's CPU time per frame 16.3 -> 7.1 ms (the first 40 s,
    before the machine got hot). Whole frames were not comparable that afternoon: the box serving the measurements
    (an APU sharing its power with containers, a video codec busy, 85 C) slowed every pass of later runs by up to
    half, those not changed included; compare a play session's `cpu_system_pct` against `cpu_process_pct` and the
    fixed-cost passes (bloom, post process) before reading a GPU or frame time.
  - Pictures (TestGame, as above, `gi=vct` and `gi=0`): max 1/255 and 0; again with the thresholds at 1 and runs of 3
    renderers / components (the parallel paths): 0 and 0. The game's 42 unit tests passed.
- The GPU scene's tables were uploaded into a new storage of a new size every frame in a battle (8-10 ms now and then):
  dynamic buffers' storages are taken by capacity now (`notes/device/vulkan-uploads-memory.md`); `GpuScene.Build` in
  slow frames 7.8 -> 4.4 ms.
- CPU sampling recipe: `dotnet tool install -g dotnet-trace`, then during play `dotnet-trace collect --process-id
  <editor> --profile dotnet-sampled-thread-time --duration 00:00:00:20 -o x.nettrace` and `dotnet-trace convert
  x.nettrace --format speedscope`; the main thread is the profile with `Program.Main`; the leaf frames are
  `CPU_TIME` / `UNMANAGED_CODE_TIME` (take the deepest managed frame); `Thread.PollGC` time is the sampler stopping
  the threads, not GC.
- Fixed 2026-12-24 (nightly review): `Behaviour.Callbacks` took a public method that hides the callback (`new void
  Update()` in a class below one that overrides it, C#'s CS0114 case) as the class's answer, so the scene stopped
  calling the override above it, which the virtual call had run before the callback lists. `Overrides` now walks the
  classes up to `Behaviour` and finds the override the call reaches, skipping the hiding methods (a hiding method itself
  is still never called, as before).

## Shared materials, shadow casters and small VCT grids (2026-12-24)

In a scene with 2,354 GPU-driven renderers and 5,268 instances the whole static view took just
120 draw calls. The CPU still selected keyword variants for each material slot several times
while preparing the lists, ray tracing and lighting. One assembly had 1,568 shadow casters using
35 materials.

- Use `Material.NewStamp()` once per uninterrupted traversal on the main thread. `VariantIn`
  shares the keyword program and queue decision between slots. Start fresh for the next traversal
  so a change of keywords or queue between views takes effect immediately. Partition checks both
  queues in one walk. The shadow TLAS reuses the caster indices chosen for BLAS preparation.
- `LumenScene` resolves colour and emission once per material during the table upload. The slot
  weights remain per renderer. The bounds, object table and ray instances share each object's
  placement within the same scene update. VCT with ray queries uses this path too.
- `VoxelGIPass.KeepInGrid` filters only the voxelization lists, after checking static invalidation.
  It uses the same padded world bounds as dynamic clearing. Keep off-grid objects available to
  rays and grid shadows. `GridShadowMap` uploads an instance when the first light sees it.
- With traced sunlight a volume only requires the scene's cascades when it receives shadows.
  Changing that flag on a live volume restored the full maps. The volume's own lighting and
  self-shadowing are independent.

Two before/after runs in the batch editor, Vulkan on RTX 3080 Ti, VCT, hardware rays, 2880 × 1620
internal to 1920 × 1080 output, two frames in flight. The stationary view without simulation took
7.22 → 3.64 ms median between frames (120 → 116 draws). CPU partition took 0.76 → 0.12 ms,
ray-traced shadows 2.51 → 0.55 ms and the GI scene update 1.75 → 0.96 ms. With camera motion the
GPU cost of static voxelization fell from 1.30 to 0.39 ms. With directional ray tracing disabled
the stationary view took 4.63 → 3.97 ms. One still matched exactly and a second differed by at
most one 8-bit step. In a separate scene the moving view took 6.17 → 4.13 ms and the stationary
view 3.80 → 3.78 ms with two frames in flight. These measurements exclude display sync.
