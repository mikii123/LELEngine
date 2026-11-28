## Voxel GI and distance fields on Vulkan: conservative coverage, ray-traced cones (2026-11-23, branch `vk-sdfvct`)

- The ask: VCT was the slowest scene on Vulkan (11.05 ms against OpenGL's 9.16): find where the time goes and fix it;
  conservative rasterization for the coverage voxelization where the device has it; VCT's distance field parts through
  the scene's top level where the device has ray queries (no distance fields then, as Lumen under ray tracing); the
  distance field build for when it is still needed; settings and switches.
- Conservative rasterization (API): `RenderState.ConservativeRasterization` (part of the pipeline on Vulkan: bit 32 of
  the pipeline key's state, `VkPipelineRasterizationConservativeStateCreateInfoEXT` overestimating, no extra size) and
  `DeviceCapabilities.ConservativeRasterization`. Vulkan: VK_EXT_conservative_rasterization where the GPU has it and
  overestimates by half a pixel at most (`VulkanDeviceConservative.cs`; `LEL_VULKAN_DISABLE=conservative` makes a
  device without it); a device without it (OpenGL always: its picture stays as it is) ignores the state.
  Every other pipeline of a device with the extension names `DisabledEXT` outright (since 2026-11-24): Intel's Windows
  driver (Arc iGPU of the Core Ultra 7 155H, 101.8132) kept rasterizing conservatively after the voxelization's
  pipeline for pipelines that did not chain the struct at all (the user's report: Conservative Voxelization on made the
  whole editor slow and its text smeared). Seen in TestGame `gi=vct animate=0` frame 600, conservative against
  multisampled: before the fix max 201, mean 0.30, 9288 bytes over 8, every triangle edge of the later passes (a cube
  face's diagonal, the faceted ball); after it max 11, mean 0.06, 4 over 8 (the voxels' own difference, as on the
  780M). The engine set and reset the state right; nothing of it reached other pipelines' keys.
- Coverage voxelization (`VoxelGIPass.VoxelizeCoverage`, `Engine/VoxelizeCoverage.shader` `LEL_VOXEL_CONSERVATIVE`):
  where `GlobalIlluminationSettings.ConservativeVoxelization` (default on; Project Settings > Lighting, the voxel cone
  tracing settings) and the device can, the pass has one sample and rasterizes conservatively: one fragment per voxel
  column a triangle touches, whose coverage is the exact area of the triangle inside the column (Green's theorem over
  the three edges clipped to the column, no loops or arrays), and whose depth, texture coordinates and normal are the
  triangle's at the column centre's clamped barycentric point (flat corners from the geometry stage: the centre of a
  touched column may lie outside the triangle). Elsewhere 8x multisampling as before (the covered samples / 8). The
  console's volume line says which (`conservative rasterization` / `8x coverage samples`); TestGame
  `voxconservative=0|1`.
- Ray-traced cones (`Lighting.VoxelRayTracingActive` = VCT runs, its trace mode is SDF Detail or SDF Cones, the
  distance field setting is on, and `Lighting.HardwareRayTracing`: the project's Hardware Ray Tracing, now read by both
  GI methods, and a device with ray queries). Then `GlobalIlluminationSettings.DistanceFieldActive` is false for VCT: no
  global distance field, no mesh distance fields (`LumenScene` collects its objects without fields: their own scale,
  mesh bounds in the table, `LumenScene.ReleaseDistanceFields`), and `GlobalDistanceFieldPass` only updates the scene
  (objects and top level, profiler section `GlobalSDF.rayTracing`). `Lighting.SceneRayTracingActive` (Lumen's or VCT's
  rays) is what builds the top level now (`LumenScene.UpdateRayTracing`, `Renderer.ReleaseUnusedGI`). The programs that
  trace (`GIResolve`, `VoxelBounceCells`, `VoxelInject`) have `LEL_RAY_QUERY` variants
  (`Engine/VoxelConeTracingCore.glsl` includes `Engine/SceneRayQuery.glsl` with them;
  `Lighting.SetVoxelRayTracingUniforms`): SDF Detail's near field is a
  ray (`TraceSceneRay`, the hit's triangle normal where the field's gradient was), an SDF cone's distance to the
  surfaces is the distance along its axis to the first triangle a ray along the axis meets (`SceneRayHitDistance`: one
  ray per cone, nothing read of the hit; the floor of each sample's opacity is the field's formula with that distance,
  the same band and coverage). The material shaders have no such variant: their per-fragment cones (transparent
  materials, cameras of a stack other than the lighting camera, `resolve=0`) are voxel cones then. (Both changed on
  2026-11-24: the distance is to the axis hit's plane, more rays a cone are a setting, and the materials have ray query
  variants for their own cones: `notes/lighting/ray-tracing-third-round.md`.) The console:
  `[VoxelGI] Cones: SDF cones through the scene's triangles (...)` or `... through the distance fields (why)`.
- Where VCT's time went on Vulkan (780M, per pass against OpenGL, TestGame `gi=vct`): the bounce passes (+0.5 ms
  each), all of it the bounce cells' cone tracing of the anisotropic mips with the distance field's floor (iso mips +
  SDF: equal to OpenGL; aniso + voxel cones: +30 %; aniso with one slab read instead of up to three: equal): the code
  AMD's Vulkan compiler makes puts every conditional slab fetch in a branch of its own with its descriptor loaded again
  before it and a wait after it (VK_AMD_shader_info's disassembly; OpenGL's code cannot be looked at, the same shader
  runs faster there). Not the 3D textures: none
  asks for 2D views any more, and the device bench (`VKTEST_VOLUME=1`, cubes and the 384 x 64 x 64 atlas, screen-like
  and 4^3-block-like reads) samples them as fast as OpenGL. Wave32 for compute (subgroup size control; the driver picks
  wave64) gained 8 % on that bounce, nothing beyond the run-to-run noise elsewhere: not kept. SPIR-V optimized by
  shaderc (performance) changed the registers by one or two: not kept. Fixed in the engine: the slab fetches are
  issued first and weighted after (`SampleAnisoLevel`: the resolve and the transparent materials 2.47 -> 2.25 and
  1.75 -> 1.58 ms on Vulkan, OpenGL unchanged), the anisotropic mip shader's per-thread axis index (scratch memory on
  Vulkan) replaced by constant indices per axis, the coverage shader's per-fragment component index the same. The rest
  of the gap is the colour attachments' missing compression (Shadows +0.3, GeometryPrepass +0.4, filter and post +0.15
  ms: `notes/device/vulkan-ordering-caches.md`).
- `LEL_VULKAN_SHADER_INFO=1|folder` (`VulkanDeviceShaderInfo.cs`): with VK_AMD_shader_info, every pipeline made prints
  its stages' VGPRs, SGPRs, LDS and scratch bytes (compute: the work group), and with a folder writes each stage's
  disassembly there.
- The distance fields where they are still built (OpenGL, no ray queries, Hardware Ray Tracing off, Lumen until its
  rays stop needing them): the global field's compose (`Engine/SdfCompose.shader`, static rebuild, scrolled slabs,
  dynamic regions) skips an object for a texel when the distance to the object's field box is already no nearer than
  the texel's nearest so far (`SceneObjectDistance` is never below it outside the box): no atlas read, and the same
  field (a skipped object could not have lowered the texel's distance; both APIs). The mesh field build: subgroup folds
  on Vulkan and fewer flushes (`notes/lighting/distance-field-atlas.md`). What could run on an async compute queue (none of it
  reads the frame's raster work): the mesh field
  builds, the compose passes, the top level's build; of VCT the region clears and the block compaction (the injection
  needs the grid shadow maps, the bounce the injection, the resolve the geometry prepass).
- Tried and dropped: tracing the bounce by compacted lists of the cells with geometry (full work groups instead of a
  block's 16 of 64): slower on both APIs and both trace paths (Vulkan, block dispatch -> compacted: SDF cones 1.63 ->
  2.63 ms a bounce, ray traced 0.82 -> 1.06): a compacted group mixes cells of several blocks and surfaces, every slab
  branch and every cone length is taken. Counting the ray's hit as a thin surface the cone passes (`|hit - distance|`):
  more light through walls (the day room +0.6 against +0.24 of 255 on average), not kept.
- Measured (780M, TestGame 1280 x 720 Debug, 900 frames hidden with a fixed step, the base build and this one run in
  turns three times; other sessions' engine processes shared the GPU, so each run counts its least disturbed second
  of the third on: scratchpad `sdfvct/passperf.ps1 -Aggregate Min`), GPU ms a frame, Vulkan before -> after (OpenGL
  after): vct 11.28 -> 9.15 (9.23), voxcoverage=0 10.70 -> 8.83 (8.79), voxmips=iso 7.28 -> 6.62 (6.64), voxmips=sh
  11.93 -> 10.78 (11.11), trace=voxel 7.36 -> 7.07 (5.97), trace=sdf 7.02 -> 7.25 (5.79), resolve=0 17.27 -> 9.38
  (15.45), bounce=0 7.59 -> 6.94 (6.54), static=0 12.19 -> 10.13 (9.97), hwrt=0 (the distance fields) 11.55 -> 11.27
  (9.62); lumen 6.79 -> 6.74, lumen hwrt=0 7.16 -> 7.05, lumen hwrt=0 animate=1 7.38 -> 7.37 (OpenGL unchanged in all,
  within 0.1-0.3). By pass (vct, Vulkan): a bounce 1.64 -> 0.83 (rays instead of the field's samples), GIResolve 2.30
  -> 2.70 (seven rays a pixel), Transparent 1.68 -> 0.72 (voxel cones in the materials), mips 0.34 -> 0.33; the field
  path (hwrt=0): GIResolve 2.34 -> 2.16, Transparent 1.74 -> 1.63, the bounce unchanged (1.64 -> 1.68, OpenGL 1.21).
  The coverage voxelization of everything every frame (static=0, `VoxelGI.dynamic`): 0.53 -> 0.51 ms (OpenGL 0.44);
  the same build with `voxconservative=0` 0.52, and the static voxelization every frame (`hwrt=0 staticrebuild=1`,
  `VoxelGI.static` with its clears) 2.75 multisampled against 2.79 conservative: the same cost. The static field's
  compose every frame (`staticrebuild=1`, `GlobalSDF.static`, against this build with the compose and build shaders of
  the commit before): lumen hwrt=0 1.20 -> 0.38 ms on Vulkan (OpenGL 0.42 -> 0.40), vct hwrt=0 1.16 -> 0.38 (0.47 ->
  0.43). The dynamic objects' compose (lumen hwrt=0 animate=1, `GlobalSDF.dynamic`) 0.09 -> 0.06 (OpenGL 0.07 ->
  0.05). The first second's field builds and compose (`GlobalSDF`, load): lumen hwrt=0 2.0-2.5 -> 0.10-0.18, vct
  hwrt=0 3.2-4.8 -> 0.02-0.09 (OpenGL 4.2-5.4 before and after: its flushes leave no gaps in the GPU's time; Vulkan's
  section had the GPU waiting between the per-chunk submissions). VRAM: VCT under ray tracing
  builds no global field (128^3 x 2 x (R16F + R16UI): 16 MB) and no mesh field atlas (8 MB at least), and adds the top
  level and bottom levels (0.01-0.02 MB in TestGame); conservative rasterization changes no memory (the accumulators
  are the same, the pass has no attachments).
- What the pictures do (frame 400, against the Vulkan frames of the commit before, of 255): conservative coverage alone
  (`hwrt=0`, `trace=voxel`): max 11-12, mean 0.06-0.08, nothing over 8 (slightly darker walls, brighter boxes: exact
  coverage instead of eighths); against OpenGL unchanged (OpenGL's driver ignores the multisampling, a covered column
  counts an eighth: max 105, mean 13.0 before and after). The ray-traced cones: vct max 50, mean 0.79 (2.5 % over 8),
  brighter along the room's edges and corners (a cone running beside a wall no longer counts it: the field did), a
  little darker on the floor under the objects; trace=sdf max 67, mean 0.87; the emitter-lit night room 3.0 darker on
  average (max 108: the field also counted the emitters a cone passed close by); materials=1 max 207, mean 1.3 (the
  reflective and transparent balls: their reflections' cones and the glass's own cones, voxel cones in the
  materials); resolve=0 max 44, mean 3.9 (every material traces voxel cones). OpenGL: every VCT variant and Lumen
  within max 1 of the frames before (their own run-to-run noise).
- Verified: the device tests (scratchpad `sdfvct/vktest`, vktest-final with `TestsConservative.cs` and the volume
  bench): 577 results, 571 equal to OpenGL's, the 6 known, none different, no message of the validation layer with
  synchronization validation; `conservative` (three triangles and two slivers in a pass without attachments, the
  fragments counted per pixel against the pixels worked out on the CPU: centres without it, every touched pixel with
  it; the state on and off in one frame) the same with `LEL_VULKAN_DISABLE=conservative`; every engine shader variant
  builds on both APIs (183 programs). TestGame on Vulkan with validation and synchronization validation: the 13 VCT
  variants, lumen, lumen hwrt=0, vct and lumen animate=1, vct staticrebuild=1, vct voxconservative=0, no message of
  core validation and none of what this work touched; one run of them had none at all, a second (the GPU shared with
  other sessions' runs) one or two SYNC-HAZARD-WRITE-AFTER-READ in about half the scenes: the back buffer's layout
  transition at the start of a frame after the present's blit read it (the blit not in the barrier's source), which
  the build of the commit before shows the same way (gi=0 too); gone since
  (`notes/device/vulkan-queues-submissions.md`: the layout changes back in the present's command buffer). OpenGL's check (`check.ps1`): 0 different. Not
  checked: the settings in the editor by eye (Hardware Ray Tracing now shown with VCT, Conservative Voxelization), a
  GPU without ray queries or without conservative rasterization (only the switches above), Linux.
- Left then, done since (`notes/lighting/ray-tracing-third-round.md`, 2026-11-24): the ray-traced cones' quality (the axis
  hit's plane, more rays a cone as a setting), the material shaders' per-fragment cones under ray tracing (their ray
  query variants), VFX collisions without the fields (rays), the GIResolve's rays (they stop where the field's term no
  longer counts). Still left: VCT's bounce through the distance field on Vulkan (the slabs fetched without branches was
  tried there: slower, not kept); the SDF debug view builds the field under ray tracing (it shows the field).
