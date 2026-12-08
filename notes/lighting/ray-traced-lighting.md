## Ray traced lighting: Lumen without distance fields, traced shadows and reflections (2026-11-23, branch `vk-rtlight`)

- The ask (the optimization pass around hardware ray tracing): Lumen without the distance fields under hardware ray
  tracing, ray traced shadows (local lights had none on surfaces), ray traced reflections of glossy surfaces, the
  quality items left by the first ray tracing work, settings, measurements. Only where ray queries run; OpenGL and
  `hwrt=0` are as they were.
- Lumen without distance fields (`Lighting.HardwareRayTracingActive`): the one place that decides whether the global
  field (and with it the meshes' fields) is built is `GlobalIlluminationSettings.DistanceFieldActive`, for both GI
  methods: a method that reads it (Lumen, VCT in an SDF mode) and `!Lighting.HardwareRayTracing ||
  Lighting.DistanceFieldRequested` (its rays not on the triangles, or something else asks for the field). The
  merged VCT work (`Lighting.VoxelRayTracingActive`, `SceneRayTracingActive`) reads the same rule.
  `GlobalDistanceFieldPass` releases the field and returns early when it is false (and updates VCT's scene under
  `VoxelRayTracingActive`); `LumenScene.Update` (fields while `!SceneRayTracingActive || DistanceFieldActive`) then frees
  the mesh field atlas (`ReleaseDistanceFields`) and makes objects without fields: an object is its renderer's own
  (absolute) scale (a negative component: the mirror in the object's placement since 2026-11-24,
  `notes/lighting/ray-tracing-third-round.md`), rows without a field get a field box 1e8 away (a field composed meanwhile, for a request, leaves
  them out while their fields build); `SurfaceCachePass` places the GI volume and updates Lumen's scene (section
  `RayTracing.scene`). What read the fields, now from the rays: the object at a screen
  trace's hit (`SceneObjectAtSurface`: a short ray back along the pixel's normal, reach 0.1), the radiance cache probes'
  validity (`RadianceCacheTrace` marks a ray that meets a back face with red -1, the RT variant of
  `RadianceCacheResolve` takes a probe with a quarter of its rays or more on back faces as inside geometry; outside the
  volume as before), the far field's clearance (`RadianceCache.glsl` under `LEL_RAY_QUERY`: false when a probe's depth
  towards the point ends within the occlusion margin of it, a wall next to the point; the caller traces on), the
  surface cache debug view (its RT variant finds the object by a ray). Still read the field, so they ask for it
  (`Lighting.RequestDistanceField`, kept `DistanceFieldRequestFrames` = 300 frames after the last ask, built from the
  next frame): the SDF debug view (VFX systems that sample it trace the triangles instead since 2026-11-24:
  `notes/lighting/ray-tracing-third-round.md`). VCT's SDF modes are not
  Lumen: unchanged. Where the vk-sdfvct passes must look: `GI.DistanceFieldActive` in `GlobalDistanceFieldPass.Execute`
  / `ReleaseUnusedResources` (as today), and `LumenScene.DistanceFields` may be null (only `SetUniforms`, `Delete` and
  the TestGame probe read it).
- Quality of Lumen's rays: rays start just off the surface (`SceneRayOrigin`: screen probes 0.02, card texels
  0.005 + 0.001 x the scaled-local distance (their half-float positions), then Wächter and Binder's offset) instead of
  half or one field voxel; after a screen trace the triangles are traced from one march step before where it stopped;
  back faces give no light (`SceneHitRadiance`); hits read interpolated vertex normals (`TraceSceneRay`).
  VK_KHR_ray_tracing_position_fetch: the device asked for it only with `LEL_VULKAN_ENABLE=positionfetch` (bottom levels
  carry AllowDataAccess, the RT variants then get `GL_EXT_ray_tracing_position_fetch` and `LEL_RAY_POSITION_FETCH` and
  read the hit triangle's corners from the structure): measured no gain (lumen ProbeGather.trace 1.30 / 1.30 ms, lights
  1.54 / 1.54; the interpolated normals read the pool's vertices anyway) and this machine's validation layer (1.3.290)
  rejects its SPIR-V capability (VUID-VkShaderModuleCreateInfo-pCode-08739). On by default since 2026-11-24 where the
  GPU has it and no validation layer is on (`notes/lighting/ray-tracing-third-round.md`).
- Traced shadows (`Rendering/Passes/RayTracedShadowPass`, after the geometry prepass; `Lighting.RayTracedLocalShadows`,
  `RayTracedDirectionalShadows`): the view's renderers that cast shadows (not impostors: their surface is not their
  mesh) as a top level of their own (`SceneTopLevel`, real transforms, binding 1); per pixel of the prepass's depth a ray
  to each traced light that reaches it (`Engine/RayTracedShadowTrace.shader`): local lights with a slot
  (`LightBuffer.ShadowSlots`: at most `ShadowedLocalLights`, the lights with `Light.CastShadows` nearest the camera; a
  light keeps its slot; params.w of the list), the shadowed directional lights; hard shadows: one ray to the light's
  centre; soft shadows (since 2026-11-24, the user's rule above: nothing over frames): `RayTracingSettings
  .SoftShadowRays` rays (default 4, at most 8) to points of the light's disc of `SourceRadius` facing the surface (a
  directional light: its cone of `DirectionalLight.AngularDiameter`), one per stratum of the disc, shifted by the
  pixel's hash and turned by its 4 x 4 dither index, the same in every frame, then `Engine/RayTracedShadowFilter.shader`
  (Gaussian radius 2 over the same surface, `RayTracedShadowPass.FilterRadius`). No history, no reprojection, no motion
  vectors read: a still scene's frames are equal (TestGame `gi=0 lights=1 night=1 animate=0`, 8 frames dumped in a row:
  at most ~100 bytes of 2.7 M differ by 1), a moving light or surface shows what this frame traced. Before (2026-11-23 to
  24): one ray a pixel to another point each frame, accumulated over up to 16 frames (4 on moving surfaces) with a
  reprojected history and a slot's channel starting again when its light changed: it brightened while things moved and
  settled at rest, which the user rejected. Mask: RGBA8 2D array, the local slots' layers then one of the directional
  lights; the rays' RGBA8 array and the surfaces' R32UI word (`Engine/HistoryMeta.glsl`, normal 8 + 8 bits) for the
  filter. Cost (Intel Arc iGPU of the Core Ultra 7 155H, 1280 x 720, `gi=0 lights=1 night=1`: four lamps, four rays):
  trace 1.89 ms, filter 0.78 ms. The lit materials (`Lit`, `LitTextured`, `Impostor`) read it through
  `Engine/RayTracedShadows.glsl` (Vulkan only: `LelLocalLightShadow`, `LelDirectionalShadowRGB`) for draws of the
  lighting camera's view (`Lighting.RayShadows`, bound by `SetRayShadowUniforms`); transparent surfaces and other views
  kept unshadowed local lights and the maps, and with directional shadows traced the shadow maps were still drawn for
  transparent surfaces, particles and clouds (since 2026-11-24 transparent surfaces trace theirs and the maps are drawn
  only for what reads them: `notes/lighting/ray-tracing-third-round.md`).
- The traced shadows flickered in the editor's Scene view, not in the game's camera (the user's report, 2026-12-08):
  patches of a surface's own shadow coming and going with every small move of the view. The trace read its pixels'
  points back from the depth through the inverse of the whole view-projection, and started its rays
  `DepthRayBias` (0.01 + 0.001 x the view depth) off them along the normal. The Scene view's camera has near 0.05 and
  far 100000 (a game's camera here near 1): with a standard (not reversed) float depth the error of a point read back
  grows as 1 / near, and at coordinates thousands of units off the origin it was larger still. Measured with the
  engine's `Matrix4` and the vertex shaders' order of products (`projectionMatrix * viewMatrix * model`): up to 2 units
  behind the surface at a depth of 100 in the Scene view (the bias 0.11), changing sign with camera steps of 0.01, and
  0.15 at the game's near 1 with coordinates of 10000. Two parts of it: (1) the read-back's own float rounding (w's
  rounding times the coordinates' size), (2) the rasterized depth itself (the clip position's z and w rows differ by
  (f + n) / (f - n) and round apart at large coordinates; no read-back can remove it). Now (`Engine/DepthReadBack.glsl`,
  its uniforms `Rendering.DepthReadBack.SetUniforms`): the point is read back relative to the camera
  (`LelReadBackPosition`: the view without its translation times the projection, inverted in double; the view depth from
  the depth with the projection's near and near / far: `near / ((1 - d) + d * near / far)`, exact for d past one half;
  the ray from the near plane's point, where w does not cancel), which halves (1); and the rays start
  `LelDepthPositionError` (4 x 2^-24 x z (z + the point's largest coordinate) / near) back along the pixel's ray towards
  the camera (`LelDepthRayStart`), where nothing is since the camera sees the surface, then `DepthRayBias` along the
  normal as before. The factor 4 from 320,000 random points (near 0.05 to 1, coordinates to 20000, depths 3 to 1250):
  at most 3.5 needed beyond the base 0.01. A game's camera (near 1, depth 180, coordinates ~2000) pulls back ~0.09; the
  Scene view at depth 100, coordinates 3000, ~1.5. The same read-back and start (the user's yes, the same day): the
  traced reflections (`Engine/RayTracedReflections.shader`: a start inside the surface reflected the surface itself), the
  screen probes (`Engine/ScreenProbes.glsl` `ReconstructPosition`: anchors, placement, integration, screen trace hits;
  `Engine/ProbeTraceCore.glsl`: the probes' rays start at `LelDepthRayStart` in both the ray query and the distance field
  paths, a screen trace hit's object is looked for as far as the depth's error, at least `ScreenHitReach`, and
  `LinearViewDepth` is the exact form: `2nf / (f + n - z (f - n))` took two numbers of the far plane's size apart; the
  pass's `cameraClipPlanes` is gone). Not changed: VCT's resolve (`Engine/GIResolve.shader`, the main GI: its cones'
  start points still read through the whole inverse; not asked), the debug views. Verified: `dotnet build`; the
  shadows', reflections' (with and without tiles) and probe trace's ray query variants and all twelve screen probe
  shaders compiled to SPIR-V by shaderc as `VulkanProgram.Compile` does; the probe shaders and the shadow trace's
  stand-in through the editor's `ShaderValidator` (OpenGL 4.5, three kinds of GPU) and linked by NVIDIA's OpenGL driver
  in a hidden context; a broken probe failed in each. Not looked at in the editor.
- Traced reflections (`Rendering/Passes/RayTracedReflectionPass`, after the screen probe gather;
  `Lighting.RayTracedReflections`: Lumen with hardware ray tracing): per resolve pixel below `ReflectionMaxRoughness`
  one ray of the surface's GGX lobe (visible normals; the mirror direction below 0.05) through Lumen's top level, lit
  from the surface cache at a front face, black at a back face, the sky past the GI volume; a sample held to 4 x (the
  probes' reflection + 1); accumulated over 1 (mirror) to 24 frames by roughness (3 on moving surfaces);
  `Engine/RayTracedReflectionFilter.shader` smooths it (radius 0..2 by roughness) and blends it into the probes'
  reflection over the last quarter of the range; it becomes `GI.ResolvedSpecular`.
- Settings: `RayTracingSettings` (`ProjectSettings.RayTracing`, Project Settings > Lighting > Ray Tracing; read every
  frame): Local Light Shadows (on), Shadowed Local Lights (8), Directional Light Shadows (off), Soft Shadows (on),
  Reflections (on), Reflection Max Roughness (0.4). Lumen's own rays stay `GI.HardwareRayTracing`. Console:
  `[RayTracing] Shadows: local lights traced (up to 8 at once), directional lights by shadow maps, soft by the lights'
  size | reflections: glossy surfaces traced (roughness up to 0.4)` when it changes, or why not. TestGame: `rtshadows`,
  `rtshadowlights`, `rtsunshadows`, `rtsoft`, `rtreflect`, `rtrough`, `rtbudget` (bottom level triangles a frame).
  (Settings added since, and the console line's longer form: `notes/lighting/ray-tracing-third-round.md`; Soft Shadow Rays
  (4) with the shadows' history gone, 2026-11-24, TestGame `rtsoftrays`, the console's `soft by the lights' size (4 rays
  a pixel, nothing over frames)`.)
- Verified (780M, Vulkan 1.4.315 / 2.0.353; scratchpad of session 2a1d1c21, `rtlight/`: `vktest` (vktest-final's tests
  on this worktree, plus `updateSwapped` (a top level updated with other bottom levels, custom indices and masks),
  `dataAccess`, `positionFetch` (the corners against the CPU's; with `LEL_VULKAN_ENABLE=positionfetch` and no
  validation: equal), `meshStructures` (the budget: built in the order a | b | c | d e)), `rtdump.ps1`, `rtperf.ps1`,
  `viz.ps1`): device tests 577 results, 571 equal, 6 known, 0 different, no message of the validation layer with and
  without sync validation, also with `LEL_VULKAN_DISABLE=rayqueries`; TestGame's 18 scenes on Vulkan with `hwrt=1` and
  with `hwrt=0 rtshadows=0` under validation without messages; `hwrt=0` within the base build's own run-to-run
  difference from `dumps/vkC-rt0` (max 1-6, mean <= 0.005, both builds); sync validation on lumen, materials, lights,
  outdoor, impostors (`hwrt=1`), lumen and lights with `rtsunshadows=1`, gi0 / lights with `hwrt=0` (traced shadows
  without Lumen's rays): only SYNC-HAZARD-WRITE-AFTER-READ of the back buffer's present blit against a later layout
  change, which the build before this work shows too (materials, gi0 with lights; it comes and goes with timing; gone
  since: `notes/device/vulkan-queues-submissions.md`);
  OpenGL's check 0 different, and every scene within OpenGL's own run-to-run difference of the build before (max 0-6);
  `sdfview=1` under hardware ray tracing (the field asked for and built from the next frame), `cacheview=1` (objects
  found by rays). Not checked: the settings in the editor by eye, a scene where meshes appear while it plays (the
  budget through the device tests only), New Frontier.
- Again with the voxel GI work merged (`brutal-port` 71d1cf1; one rule for the fields, above): the 206 shader programs
  build on both APIs; TestGame's 18 scenes on Vulkan under validation without messages, `hwrt=1` within max 1-8
  (mean <= 0.005) of the tree before the merge except vct (the merged voxel GI's own change), `hwrt=0 rtshadows=0`
  within max 1-5 of `dumps/vkC-rt0` except vct (max 11, mean 0.06: the conservative voxelization); the voxel GI's
  scenes (`sdfvct/vct-scenes.txt`: voxel and SDF modes, `hwrt=0|1`, night, materials, statics) within max 1-2 of
  that work's own `final-vulkan` dumps; sync validation on lights, vct, materials without messages; OpenGL's check
  0 different; the device tests 577 results, 571 equal, 6 known, 0 different, no validation message.
- What it changes in the picture (frame 400 against `dumps/vkD-rt1`, of 255): lights mean 4.05 (max 77, 16.6 % of
  pixels over 8), lumen 2.26, nogpudriven 2.26, materials 2.67 (max 239), refraction 2.09, suns3 1.92, outdoor 0.79,
  anim 0.50, impostors 0.25 (max 221), volumetrics 0.10, vct / gi0 / the rest 0. Lumen's GI is darker by 1-8 levels,
  most on floors and in corners (less light leaks): in the lights scene back faces black ~0.9 of the mean, the rays
  starting just off the surface (not half a voxel) ~1.1, the probes' clearance test 0.3 closer to the field's than
  none, interpolated normals ±0.4, the rest the field-free probe validity and object lookup. Traced shadows: mean
  0.45 in lights (the blue spot's light off the bench behind the pillar, soft shadows under the bench), the same as the
  maps within their penumbrae for the sun (`rtsunshadows=1` against the maps: mean 0.06-0.15). Reflections: the
  metal spheres of materials and the impostor scene's cars reflect their neighbours sharply (max 239).
- What it costs (780M, 1280 x 720, frame-on-GPU / CPU render ms; the GPU shared with two other sessions, so each figure
  is the least of 2-s `[Stats]` windows over three rounds, `rtperf.ps1 -Shared`; columns: the build before / this
  work / with `rtsunshadows=1` / with `rtshadows=0 rtreflect=0`): lumen 7.00 / 6.93 / 7.70 / 6.51, materials 6.77 /
  6.96 / 8.02 / 6.67, refraction 8.22 / 8.22 / 9.15 / 8.07, lights (night) 7.24 / 8.23 / 8.46 / 7.26, lights by day
  8.59 / 9.59 / 10.02 / 8.33, suns3 7.63 / 7.76 / 8.74 / 7.40, outdoor 3.76 / 4.09 / 4.69 / 3.72, impostors 3.34 /
  3.59 / 4.10 / 3.17, impostors with lights 3.31 / 4.09 / 4.38 / 3.38, volumetrics 4.41 / 4.60 / 5.15 / 4.50,
  volumetrics with 4 lamps 4.46 / 4.97 / 5.36 / 4.29, `gi=0` with lights 1.63 / 2.62 / 2.87 / 1.73. CPU render 0.6-3.1
  ms, within its noise. Per pass: `ProbeGather.trace` 1.60 -> 1.29 (lumen), 1.69 -> 1.41 (materials), 1.88 -> 1.57
  (lights), 0.66 -> 0.57 (volumetrics): no field to sphere trace before the triangles, the radiance cache and surface
  cache unchanged within 0.02; `RayTracedShadows.trace` + `.filter` 0.73 + 0.21 with the four lights of the lights
  scene (night or day, also without Lumen), 0.18-0.24 + 0.12-0.13 with the lamps of vollamps / implights;
  `RayTracedReflections.trace` + `.filter` 0.18-0.31 + 0.10-0.13 (0.30 together even where few pixels are glossy:
  a pass over the screen); the traced sun 0.48-1.10 + 0.20-0.40 on top of shadow maps of 0.9-1.45 ms. So: Lumen with
  traced shadows and reflections costs about what Lumen cost with fields (+0.1..+1.0 ms where there are lights to
  trace), and pays the shadows of local lights, which had none.
- Directional lights stay on shadow maps by default (`DirectionalLightShadows` off): traced they cost 0.7-1.5 ms more on
  the 780M and the maps cannot go (transparent surfaces, particles, clouds and tinted shadows read them), and the
  picture differs from the maps only at the penumbrae (mean 0.06-0.15). Worth it where the maps are poor (a sun over a
  wide view with fine shadows) or when transparent receivers move to rays too. (Since 2026-11-24 they are traced on
  discrete GPUs by default and the maps are drawn only for what still reads them: `notes/lighting/ray-tracing-third-round.md`.)
- Memory (1280 x 720): freed the global field's 16 MB (4 levels of 128^3 half floats) and the mesh field atlas (8 MB
  at first, up to 32 as it grows); added the traced shadows' mask and history, 32 MB a layer of four lights (51 MB with
  the sun's layer), and the reflections' history, 28 MB (both RGBA16F accumulation, two frames, plus their metadata;
  they scale with the screen). The mask is made once a light is traced; the reflections' history whenever they are on
  (released when they go off). (Smaller since 2026-11-24: `notes/lighting/ray-tracing-third-round.md`.)
- Left then, done since (`notes/lighting/ray-tracing-third-round.md`, 2026-11-24): transparent surfaces' unshadowed local
  lights, the surface cache's directional shadows from the maps, the shadow maps drawn while the sun is traced and
  nothing receives them, mirrored objects in Lumen's field-less rows, the reflection pass's floor where little is
  glossy and the histories' formats, position fetch by default. Still: the settings not seen in the editor, New
  Frontier not run on this branch.
