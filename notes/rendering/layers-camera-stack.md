## Layers and camera stack

- `GameObject.layer` (0..31); `LayerMask` lives in `LELEngine/Mono/Layers.cs`: built-in names 0..7, user names 8..31
  in `ProjectSettings.Layers` (Project Settings > Layers; `LayerMask.LayerToName` reads the live settings). Fields of
  type `LayerMask` draw as a mask dropdown (`FieldDrawer`).
- `Camera`: `RenderType` Base / Overlay, `CullingMask`, `ClearDepth` (overlay), `Stack` and `LightingCamera` (base;
  drawn by `CameraInspector`). `SceneManager.MainCamera` = first enabled base camera (hosts render it with its stack);
  `Camera.main` = that stack's lighting camera (null `LightingCamera` = the base camera).
- `Renderer.RenderFrame` renders the stack: passes by `RenderPass.Scope` (Frame once with the lighting camera's
  context: VFX simulation, shadows, SDF, surface cache, radiance cache, voxel GI; then per camera EveryCamera:
  opaque, VFX opaque, transparent; LightingCamera: prepass, screen-space GI, callbacks, debug; BaseCamera: sky; then
  Final: post-process, UI). One pass over the renderers splits them per camera by mask; `GpuScene` is built once from
  all cameras' opaque renderers, each instance holds its layer bit (`refs.z`), `InstanceCull.shader` tests the
  `layerMask` uniform (uint: `SetUint`). `EnsureCameraCulled` re-culls only when view-projection or mask change.
- GI: only the lighting camera's view reads the screen-space GI (`Lighting.ScreenGIView`); other cameras get
  `giResolveMode` 0 (voxel cones) or 2 (Lumen radiance cache probes, `GetProbeIndirectLighting` in
  `VolumeLighting.glsl`, SH sampler on unit 17 `OpaqueProbeSHTextureUnit` so no 2D sampler shares its unit). Shadow
  casters and GI contributors are the lighting camera's layers. VFX: `VfxInstance.Layer` (set by `VisualEffect`),
  depth for collisions captured from the lighting camera only.
- `Camera.OpaqueConeRays` (2026-12-24, runtime only, on by default): off, the opaque surfaces of a camera without the
  screen-space GI keep voxel cones where `RayTracingSettings.MaterialConeRays` would trace rays
  (`Lighting.RayQueryProgram`). For an overlay that takes over objects already on screen in the middle of play: it
  draws them with the lighting camera's own programs and pipelines (depth state is dynamic, not in the pipeline's
  key), so its first frame waits for none. With rays two materials' pipelines took 1,691 and 1,555 ms at that frame
  (Radeon 780M, `MaterialConeRays` Always, shaders new to the driver), without none was made. Transparent surfaces
  trace as in every camera. A `ViewPreparation` for such a camera takes no `overlay: true`.

## Filtering shared opaque buckets (2026-12-24)

`GpuScene` stores the union of the member layer bits in each `OpaqueBucket`, clearing it on reuse.
The opaque pass, the G-buffer's individual bucket draws and custom shadow draws skip disjoint buckets
before selecting programs or binding anything. Even an indirect draw of zero instances could otherwise
create a new graphics pipeline on the host. Indices and offsets stay unchanged. Mixed buckets still need
the GPU's individual layer and frustum tests. Verified mixed layers 11 and 31, all and empty masks, and
reuse on layer 0 in a Vulkan batch run. See `notes/device/vulkan-cpu-path.md` for preloading a view.
