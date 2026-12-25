## Volumetric objects (clouds, fog, storms; 2026-11-07)

- Two components, both `VolumetricObjectBase` (`LELEngine/Volumetrics`, `[ExecuteAlways]`, every setting): `VolumetricObject`
  for volumes seen from outside (marched at `Resolution` Half, even steps, `MaxSteps` 64) and `VolumetricObjectHQ`, which
  also looks right from inside (Full resolution, `MaxSteps` 160, steps growing with the distance: `NearStepScale` 0.02,
  `MinStep` 0.25 voxel). Both march with a jitter (interleaved gradient noise, a golden-ratio offset per frame) under a
  temporal filter (`TemporalFilter`, `HistoryWeight` 0.9: reprojected at the march's light-weighted mean distance
  (`FragDistance`) through the previous view-projection and the object's previous transform, the history clamped to the
  3 x 3 range; the editor keeps refreshing until a history held 32 frames, `SettleFrames`; a history is continued by
  its renderer's own frame count, `Renderer.FrameIndex`: the volumetric pass's shared count went up once per renderer,
  so an editor drawing its scene and game views in one frame restarted every history each frame). The history is checked
  as the GI's screen probe history is (`ProbeIntegrate.shader`, 2026-11-08): a second target (RG16F: log2(1 + the light's
  distance), 0 = no light; the frames it holds); of the four history texels around the reprojected point only those
  whose light lay within 20 % (`HistoryDistanceTolerance`) of this pixel's distance from last frame's camera count,
  weighted bilinearly, a partial match for fewer frames; a new value weighs 1 / n up to 1 / (1 - `HistoryWeight`); the
  history target is cleared whole each frame. Before, the history was read blindly with one bilinear fetch: where an
  asteroid in front of New Frontier's storm had hidden the cloud (the march stops there: no light, alpha 0), moving
  sideways uncovered cloud whose history was that emptiness, the loose 3 x 3 clamp (the asteroid's empty texels are in
  the box) let it through, and see-through blue outlines trailed every asteroid. A/B against the commit before on the
  same flight (a worktree of it built apart): outlines gone, the cloud as smooth (neighbour difference 0.55 both, 1.0
  without the filter). Without it a reduced
  resolution shows the dither raw: the user found it unacceptable at Quarter (2026-11-07), so it is on for both presets.
- The user's direction (2026-11-07): general, physically consistent features that can each be tuned and switched off
  come before matching New Frontier's Unity look ("too much likeness to NF, too little functionality").
- Settings: `Shape` Box / Cylinder (axis local y) / Sphere (ellipsoid) with `Size` in local units, the boundary's fade and
  wandering (`SideSoftness`, `CapSoftness`, `Top/Bottom/SideRoughness`); `Noise` Perlin / Billow / Ridged / Worley /
  PerlinWorley, `NoiseSize` (local units of the big shapes: a bigger shape holds more of the same cloud), `Octaves`
  (capped down to about three voxels), `Roughness`, `Warp`, `Seed`, `Coverage`, `Softness`, clumps (`ClumpSize` x noise
  size, `ClumpCoverage`, `ClumpSoftness`); `Density` (optical depth through one noise size of full cloud), `ShadowReach`
  (x noise size); detail (`DetailStrength`, `DetailSize`, `EdgeBand`, `DetailShade`, `DetailWind`: a tiling 96^3 texture
  eats the edges); lighting (`Sun`, `SunStrength`, `ReceiveShadows` + `ShadowStrength`, `SkyStrength`,
  `AmbientStrength`, `OwnAmbient` + `AmbientColor`, `Albedo`, `PhaseG`, `MultipleScattering`: second and third orders at
  half and quarter optical depth, emission, `Exposure`, `Opacity`); GI (`ReceiveGI`, `GIStrength`, `GICellSize`,
  `GIUpdateFrames`); lights (`SceneLights`, up to 8 `Lights` inside: `VolumeLight` position, core radius, colour,
  intensity; `LightGlow`); quality (`VoxelSize` kept when the shape grows, up to 256^3 voxels and 512 per axis, then the
  voxel grows; `StepSize` in voxels; `TemporalFilter`, `HistoryWeight`; `RenderQueue`).
- A light of its own: `Sun` may be a disabled `DirectionalLight`, which lights only the cloud (the scene's main light is
  its first enabled one): a backdrop's own sun, but then no scene shadows (a light that is off has no shadow maps).
  Since 2026-11-14 the scene's other directional lights light a cloud too, through the lights' transport (see
  `notes/lighting/directional-lights.md`); `SceneLights` off keeps them out.
  `OwnAmbient` replaces the scene's flat ambient light by `AmbientColor`.
- Scene shadows (`ReceiveShadows`, `ShadowStrength` 1 = the sun fully blocked): per step one comparison in the cascade
  of the sun's the point falls in (`VolSceneShadow`, faded out towards the shadow distance, lit outside the cascades),
  on the sun term only; only for a cloud whose sun casts shadows (one of the shadowed directional lights; before
  2026-11-14 only the main light, `Sun` null or `DirectionalLight.This`). The scene's
  shadow `Distance` must reach the cloud: New Frontier's Flight went from 250 to 600 (its storm lies 200-450 units from
  the camera; before, the shadows existed and were never seen there).
- GI (`ReceiveGI`): a coarse grid in the object's space (`GICellSize` voxels a cell, at most 64 a side, a full pass over
  `GIUpdateFrames` frames, `VolumetricGI.shader`): per cell the GI's light from the six local axes (VCT: one cone of
  aperture 1; Lumen: the radiance cache's SH, `SampleRadianceCacheSH`; outside the GI volume or without GI: the sky),
  each dimmed by the cloud towards that side (openness 0.08 + 0.92 e^-tau/2 within `ShadowReach`), stored as a
  first-order SH in two RGBA16F textures with linear filtering (A = the mean radiance, B = the luminance's directional
  term 5/12 sum L e). The march scatters it towards the eye with the phase, a + g (b . ray) (b's colour from a), x
  `GIStrength`, in place of the sky term (`SkyStrength` applies while the GI is off or unavailable:
  `VolumetricRuntime.SceneGIAvailable`). The grid update is ~0.1 ms (`Volumetrics` pass).
- Moving lights (2026-11-08): when the same lights stay in the same slots and only move (or change reach, cone), the
  transport is worked out again only in the box of where the changed ones reached before and reach now, in the drawn
  textures and at once (`VolumetricData.TryUpdateLightsInPlace`, the kernel's `volRegionMin` / `volRegionMax`; at most 2 M
  voxels and a third of the grid, else the whole transport); a light's part is zero outside its reach, so the result is
  the whole build's (TestGame `vollight=2` moving then still against `vollight=3` still: max 1 / 255). A whole rework
  (a light entering or leaving the reach, the set changing) writes into a kept spare pair of textures instead of making
  new ones. Before, every frame of a light moving in a cloud's reach made the whole transport again in a new pair of
  textures (~25 MB for New Frontier's storm, made and dropped per frame). Measured (TestGame `volbig=1 vollight=1 gi=0`,
  a storm of New Frontier's voxel count): the volumetric pass 0.70 -> 0.21 ms, GPU 1.70 -> 1.16 ms a frame. The user
  reported the editor slowing down and stuttering badly while dragging a light into the storm's reach; in New Frontier's
  editor neither engine stuttered in four reproductions (a lamp moved by a script and dragged through the gizmo's path,
  `dragselected=`, ranges 60 and 600: 16.7 ms frames throughout), so that report is not reproduced yet. In play mode the
  frame time doubles during the storm's flash bursts whatever the lamp does (Lumen's surface cache: the eight flash
  lights, range 2500, change every frame).
- Scene lights (`SceneLights`): `Light` components whose range reaches the shape take the transport's slots left after
  the cloud's own `Lights`, whatever their intensity (a flash going dark keeps its slot: no rework when it flickers);
  `Light.VolumetricStrength` scales what the cloud takes (see `notes/lighting/local-lights.md`). Since 2026-11-16 the lights past the
  eight slots are not dropped: the longest ranges keep the slots and the rest are baked into one texture (next
  section).
- Made on the GPU from the settings (`VolumetricData`, compute shaders in `ShaderLibrary/Engine/Volumetrics`), unless
  kept (see "Made clouds kept" below):
  density R8 with mips (`VolumetricGenerate.shader`, noise in `VolumetricNoise.glsl`), occupancy (densest voxel per 4^3
  block plus a voxel's border: the march jumps empty blocks), lit RGBA8 with mips (density, sqrt(sun optical depth / 16),
  ambient openness: one fetch a step; `VolumetricLight.shader`), the lights' transport at half resolution (2 x RGBA16F,
  linear, `VolumetricLightTransport.shader`: an own light's core 1 / (1 + (d / r)^2) x e^-tau + glow (four times as wide)
  x e^-0.15 tau; a scene light's physical falloff in world units, its cone and (e^-tau + glow x e^-0.15 tau), held times
  (range / 4)^2 so half floats keep it; their intensity and colour stay free every frame: `VolumeLightSlot.Color`), the
  GI grid, the shared detail. Work goes in
  z slices within `VolumetricRuntime.WorkPerFrame` (8 M voxels a frame, at most 1 M a dispatch) into new textures that
  swap in when complete: a changed shape or noise rebuilds after the settings held 0.2 s (edit mode), the sun turning
  against the object relights (at most every 0.1 s), a moved light reworks its transport. Seed offset: `new
  Random(Seed)` x 1000, the same numbers on any .NET. A transport voxel counts 1 + 0.7 x lights voxels of the budget
  (`TransportCostPerLight`; New Frontier's eight flash lights took 68 ms of the 780M in one frame, now spread over two).
- Made clouds kept (2026-11-08, the user asked whether the volumes could load faster, in parallel, and be stored for
  builds as textures are): measured on New Frontier's storm (12.6 M voxels, 780M), opening Flight made it with 70-94 ms of
  the GPU's generate kernel and 37-87 ms of its light kernel over 3 frames, entering play mode made it again (the editor
  unloads the scene and loads a copy), leaving play mode once more; a player made it at its first frames (586 ms of
  generate on a first run: the noise kernel compiles then). `VolumeCache` (engine) keeps them:
  - Keys that stay the same across runs and machines (`VolumetricObjectBase.DensityKey`: SHA-256 of
    `VolumeFile.GeneratorVersion`, every setting the density depends on and the grid; `LitKey`: the density key plus
    Density, ShadowReach, NoiseSize, TauMax; the sun is stored beside the lit voxels and compared within `SunTolerance`).
    .NET's HashCode (ShapeHash and co.) is seeded per process: never a file key. Bump `GeneratorVersion` when the
    generate or light kernels change what they make.
  - GPU: `VolumetricData.Dispose` parks a complete cloud's density, occupancy, lit voxels and CPU copy
    (`VolumeCache.Park`, kept `ParkSeconds` 120, at most `MaxParkedBytes` 768 MB); the next object's first build takes
    them (`TryAdopt`: drawn at once when the lit key and sun fit, else relit), then works out its lights' transport.
    Play / stop in the editor: `[Volumetrics] Space Storm: kept ... (nothing made)`.
  - Files (`VolumeFile`, ".lelvol"): density R8 and lit RGBA8 at level 0 with the lit key and sun, in chunks of 8 z slices
    compressed apart (Deflate, written and unpacked in parallel; the storm's 63 MB in 25 MB); mips and occupancy are made
    after the upload. `VolumeCache.Folder`: the editor's `Library/VolumeCache` (`Writable`: a cloud the GPU made, still
    drawn `WriteDelay` 1 s later, is read back through pixel buffers and a fence, no stall, and written on a worker thread;
    files unused 30 days or past 2 GB go when a project opens), a player's `Data/Volumes`. An object read from a document
    starts its file's read at once (`ISerializationCallbackReceiver.OnAfterDeserialize` -> `Prefetch`, the loading
    thread included), so it runs beside the rest of the scene's load; its first build takes it (`WaitForFile`) and
    uploads it at most `UploadBytesPerFrame` (32 MB) a frame (phase `Upload`); the CPU copy for `DensityAt` comes from it.
    `Rebuild()` always makes the cloud. Frames of the storm made and read: identical bytes (scene view dumps).
  - Builds: `VolumeBaker` (step 4b' of `GameBuilder`) lists the volumetric objects of the build's scenes (prefab instances
    too) and Resources prefabs as detached copies (`DocumentValues.FromNode`, prefetch suppressed), copies their files from
    `Library/VolumeCache` into `Data/Volumes`, and makes the missing ones' density when it has the GL context (batch:
    `MakeDensity`; the player lights them: the lit voxels need the scene's sun). Log: `Volumes: 1 clouds (1 from the
    editor's cache, 0 made now), 23.8 MB.` `GameLoader` sets the folder before the scene is read.
  - Empty clouds are never kept (2026-11-23, the user's report: New Frontier's storm did not show from the editor's
    start until any of its settings changed): its file in `Library/VolumeCache` held only zeros (density and lit
    voxels, 800 KB for 16 M voxels), written from a readback that failed under some earlier state of the Vulkan port
    (not reproduced: the port's readbacks now give the made cloud, checked on the Intel iGPU). Every start read the empty
    cloud; a change made a new key, so a made, visible cloud; going back to the settings read the empty file again.
    `VolumeFile.IsEmpty` (no voxel above 0): `VolumeCache.Write` skips such a cloud and `ReadFile` drops such a file (the
    editor deletes it), so the cloud is made and written again. Checked with `LEL_VOL_DEBUG=1` in a hidden editor on
    Vulkan: the empty file dropped, the storm made (54 % of its voxels cloud) and written, read from that file at the
    next start; the march's centre texel equal made and read (0 before).
  - Measured: editor open from the file 31 ms of the GPU for the upload (mips and occupancy included) instead of 108-180 ms;
    play and stop nothing; the player (warm shader cache) storm ready 471 ms after its build began (upload 36 ms) against
    1081 ms made (generate 586 + light 77 ms), and no density readback. Each object's first cloud logs
    `[Volumetrics] <name>: made|read from its file|kept ... in N frames, T ms`; `LEL_VOL_PROFILE=1` adds every phase's GPU
    time (the GPU drained around each step: measuring only) and the readback's.
- Drawing: `VolumetricPass` (Frame scope) advances the builds; `TransparentPass` sorts each volume with the other
  transparents (centre distance, `RenderQueue`; the camera's culling mask applies); `VolumetricRuntime.Draw`: the opaque
  depth at the march's resolution (`VolumetricDepth.shader`, checkerboard of nearest and farthest), the march
  (`VolumetricMarch.shader`, variant `VOL_HQ`; RGBA16F colour + R32F distance), the temporal filter, the composite
  (`VolumetricComposite.shader`: nothing where the shape's entry is behind the scene, 2 x 2 depth-aware weights at
  reduced resolutions, premultiplied). The march samples on units 0..5 and the GI grid on 6 / 7 (`GIAUnit`, `GIBUnit`)
  and keeps the lighting's units free (shadow map 15, transmittance 10, GI sky 16); the GI grid's compute pins
  `RadianceCacheSH` 12, `RadianceCacheAtlas` 13, `GlobalSdfObjectIds` 8, `giSkybox` 16: every sampler type needs a unit
  of its own (two types on one unit fail the dispatch).
- API: `Ready`, `DensityAt(world)` / `DensityAtLocal(local)` (CPU, trilinear from the R8 voxels, read back once per
  build), `EvaluateDensity(localPoints, densities)` (the noise exactly at those points through the generate kernel's
  `VOL_POINTS` variant, a GPU round trip: picking places by density without the voxels' 8-bit ties), `Transmittance(from,
  to, samples)` (CPU, through the voxels), `Rebuild`, `Describe` (grid, memory, state), `GridFor`, `CloudVersion`
  (2026-11-09: a number that changes whenever another density is drawn, `VolumetricData.DensityVersion`, made or taken
  from a kept cloud; 0 while not ready: scripts placing things by density redo them on a change without hashing the
  `DensityKey`, a SHA-256).
- Editor: `VolumetricObjectInspector` below the fields (Describe, what the preset does, Rebuild) and the selected object's
  shape as a wire outline in the scene view while the component is expanded; `EditorApplication` keeps refreshing
  while builds run (`VolumetricRuntime.NeedsRefresh`).
- Gotchas: `half`, `near`, `far`, `exit` are reserved in GLSL; the occupancy jump keeps the pixel's step phase
  (`range.x + (ceil((exit - range.x) / step - jitter) + jitter) x step`): restarting at the block's face drew contour
  lines; a cloud under a black scene ambient and no sky shows only its sunlit side; the ACES display transform crushes
  dark volumes (about 0.21 x in the toe) and saturates them, so content from gamma-space shaders needs its albedo and
  lights matched against reference frames, not converted.
- Debug: `LEL_VOL_DEBUG=1` logs every completed build (grid, filled share) and every 120th frame the draws' rectangles
  and their march's centre texel (a readback: it stalls).
- TestGame `volumetrics=1` (`VolumetricTestScene`: a storm cylinder with two flickering lights, an HQ fog bank box, a
  glowing sphere with a light inside, a ridged wisp at a quarter resolution); `volcube=1` a cube in the fog, `volhq=1` the
  storm as the HQ preset, `volgi=0` the volumes without GI, `voltemporal=0` without their temporal filter, `vollight=1` a
  lamp (scene Light) flying through the storm (2: stopping at 6 s, 3: still), `volbig=1` the storm with New Frontier's
  voxel count; editor hook `dragselected=N;dx,dy,dz;frames` drags the selection through the gizmo's path; `vsync=1`
  paces TestGame by the display as the editor is (motion tests at a game's frame rate, with `autocam=1` and `dump=N`).
- Measured on this machine's AMD Radeon 780M (OpenGL, 1280 x 720): the four test volumes 0.33-0.43 ms, inside the fog bank
  0.35 ms, HQ at the dense storm's centre 2.5 ms (5.1 ms with `MinStep` 0.1, the same image); a backdrop cylinder of
  3740 x 892 x 3740 at 10-unit voxels (12.6 M voxels, about 69 MB) filling a 1253 x 709 view 0.54 ms, 0.61 ms with its
  8 lights lit. TestGame lumen, vct, gi=0, refraction, materials against the commit before: identical (max 1 / 255;
  trails differ from run to run).
- Since 2026-11-07 (temporal filter on both presets, scene shadows, GI, scene lights, RGBA16F transport) that backdrop
  (New Frontier's storm, Lumen) costs 0.90 ms calm and 1.04 ms with its 8 flash lights lit: the temporal filter 0.08 ms,
  GI + shadows 0.18 ms, the rest the wider transport and the distance target; the GI grid 0.11-0.15 ms in the
  `Volumetrics` pass. TestGame lumen, vct, gi=0, refraction, materials against the commit before: identical (max 2 / 255).
- A start scene's clouds before its first frame (2026-12-19): the objects enable with the scene's lifecycle, after the
  loader's warm-up frames, so the first frame showed without its fog and the cloud came in four frames later (235 ms on
  the 780M with cold programs, 25 ms warm). `VolumetricRuntime.CompleteClouds`, set by the player for its first frame,
  finishes every cloud (its file waited for, at most 5 s) before that frame draws, behind the splash screen. Scenes loaded
  later still fill in over frames (a longer activation would be a hitch). Seen: frame 1 of a built game's menu has its fog.

## Preparing cached volumes before activation

On Vulkan, `ViewPreparation.Add(scene)` queues enabled volumes from an inactive scene. Each Step gives
one volume a turn, rotating through pending files. `VolumetricData.PrepareUpload` polls the existing worker
read and uploads up to 1 MiB of whole slices (at least one slice). It reads the incoming sun without
registering any objects. Parked clouds and missing files use the usual activation path.

The first live update checks the shape, lighting settings and sun again, gathers the current scene's lights
and finishes any remaining slices, mipmaps, occupancy and lighting. Rebuilding or changing the settings
invalidates a staged upload. `ReleaseResources` also disposes unfinished textures when a prepared scene
is cancelled before Awake.
- Fixed 2026-12-25 (nightly review): a cache file in `Library/VolumeCache` whose header was fine but whose chunks
  could not be read (truncated, corrupt) made `VolumeFile.Read` return null, so the cloud was made on the GPU, but
  `HasFile` reads only the header, found the keys matching and never wrote the cloud over it: every open read the bad
  file, failed and made the cloud again (110-180 ms for a storm). The editor deletes such a file now (`damaged`), as it
  did an empty cloud's, and a chunk's negative length is caught as damage instead of faulting the read's task.
