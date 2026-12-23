## The GI's own draws from instance tables (GIDrawTable, 2026-11-25)

- The ask: VCT's voxelization and the GI's grid shadow map drew every renderer one by one from the CPU (a call per
  sub-mesh with its model matrix and, for the voxelization, its material's GI uniforms). `Rendering/GIDrawTable`: an
  instance per renderer in a table of `GpuScene`'s layout (`GpuScene.GpuInstance`, Engine/Instancing.glsl's
  LelInstance, binding 10; model matrix and mesh range only), draws written by the CPU into an indirect buffer, one
  `DrawIndexedIndirect` per batch, read by the programs' instanced variants. Its own table, not the GPU scene's: the GI
  draws its renderers (level 0 of every LOD group, out of the view too), which the cameras' tables do not hold.
- `VoxelGIPass`: a batch per material (`GISurface.SetUniforms` once per material), one table for the static cache and
  one for the dynamic renderers; `Voxelize.shader` / `VoxelizeCoverage.shader` read the placement through
  `LelModelMatrix()` and work the normal out from it as before. `GridShadowMap`: a batch per light of the casters the
  CPU culling keeps (`MeshRenderer.DrawsWholeMesh` / `DrawsSubMesh`: what `RenderShadowCastersWith` draws), the depth
  program's instanced variant; casters that draw their own shadow stay one by one. `LEL_GI_GPU_DRAWS=0`: the old path
  (also where `GpuScene.IsSupported` is false or a variant does not link).
- Pictures (TestGame frame 400, against the old path): Vulkan vct, static=0, voxconservative=0, staticrebuild=1,
  materials, impostors, lumen hwrt=0; OpenGL vct, static=0, lumen: within the old path's own run-to-run difference
  (max 1-4). `voxcoverage=0` max 6, mean 0.12: that voxelization's image stores are last-writer-wins, the draw order
  changed (by material).
- Measured (780M, Vulkan, 1920 x 1080, 875 renderers / 1705 opaque sub-meshes, two rounds each): everything dynamic:
  draw calls 2686 -> 153, render CPU 11.3 / 10.3 -> 8.4 / 8.0 ms (the VoxelGI scope 7.5-7.7 -> 4.8-5.4), GPU frame
  57.4 / 55.7 -> 47.1 / 46.9 ms (`VoxelGI.dynamic` 13.9 / 14.4 -> 8.2 / 8.2: the GPU had waited for the calls);
  everything static (only the grid map each frame): draw calls 981 -> 107, CPU the same within noise (Vulkan's
  per-draw cost is small with the recording thread; building the table costs about as much), `VoxelGI.shadow`
  4.49 / 4.51 -> 4.84 / 4.91 ms GPU. Kept on the tables by the user's choice (a discrete GPU with costlier calls is
  where it should pay; not measured there).

### The grid shadow maps' casters are the GI's (2026-12-21)

- Found in a strategy game's play sessions (thousands of small units, each with `ContributesToGI` off so that the
  volume does not voxelize them every frame): VCT still cost ~5 ms of render CPU a frame more than Lumen on an RTX
  3080 Ti, and the `VoxelGI` CPU scope reached 5-30 ms in slow frames: `GridShadowMap` built its caster table from
  every renderer that casts shadows (and culled each per light), so ~23,000 unit parts went into maps whose only use is
  the GI's light. Now a caster of the grid maps is a renderer that casts shadows and is in the GI
  (`GridShadowMap.Casts`: `CastShadows && ContributesToGI`, in the table, the one-by-one path and the casters that draw
  their own shadow); `MeshRenderer.ContributesToGI`'s summary says so (in the GI: voxelized, in Lumen's scene, a caster
  of the GI's grid maps; off, it still receives the GI and casts the camera's shadows). Scenes where everything is in
  the GI (the default) draw the same maps as before; renderers kept out (impostors set it off) no longer darken the
  GI's sunlight.
- Measured (780M, Vulkan, the game's benchmark scene: ~3,900 entities, 2,000 units a side, 150 s, its project's
  settings: GI 64^3, lighting every 2nd frame, SS 1.78): 14.0 fps (1 % low 8.9), render CPU 33-39 ms -> 18.4 fps
  (11.6), the run once each. Not measured: TestGame / New Frontier A/B (every renderer there is in the GI: the same
  casters). The editor lost the device (`vkQueueSubmit2` ErrorDeviceLost) at the first Game view render after the
  benchmark's Stop in the run with the change; the same scene had lost it on the user's NVIDIA card after a Stop with
  Lumen and without this change, five earlier Stops here did not. Not this change: a submission split between the
  queues freed memory its commands still used (fixed in e99d4e6, `notes/device/vulkan-queues-submissions.md`).
