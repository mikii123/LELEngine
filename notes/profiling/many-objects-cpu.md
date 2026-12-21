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
- CPU sampling recipe: `dotnet tool install -g dotnet-trace`, then during play `dotnet-trace collect --process-id
  <editor> --profile dotnet-sampled-thread-time --duration 00:00:00:20 -o x.nettrace` and `dotnet-trace convert
  x.nettrace --format speedscope`; the main thread is the profile with `Program.Main`; the leaf frames are
  `CPU_TIME` / `UNMANAGED_CODE_TIME` (take the deepest managed frame); `Thread.PollGC` time is the sampler stopping
  the threads, not GC.
