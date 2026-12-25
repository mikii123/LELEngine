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
- `Camera.OpaqueConeRays` (2026-12-24, now serialized for overlays, on by default): off, the opaque surfaces of a camera without the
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

## Background view

The optional `Camera.BackgroundCamera` references an Overlay camera. Its mask takes a subset of the
base camera's layers. A disabled camera, a texture camera or an empty intersection leaves the original
stack intact. When active it draws first, including the sky, with the base field of view, its own
transform and clips. Parent it under the base to share motion. The base draws the remaining layers
with fresh depth. Regular overlays follow. The lighting camera, callbacks, post-processing and UI
stay with the original stack. Non-receiving background meshes alone do not request shadow cascades.

Normally the views share colour. An enabled `ICameraComposite` component on the background camera can
request a separate HDR colour and depth target at a fraction of the output size. The renderer owns
and reuses these buffers. The component provides the full-screen shader and uniforms, optionally
using an intermediate pass at source size. The final draw covers the foreground target before opaque
geometry and the depth prepass. `ViewPreparation.Add(Scene)` queues the corresponding pipelines.
Art controls and shaders belong in the consuming project. No additional frame history.

### Multisampled opaque background

`ICameraComposite.Samples` defaults to 1. The renderer selects a supported count no higher than the
request from `DeviceCapabilities.HdrSampleCounts` (the intersection for sampleable RGBA16F and
Depth32F). No opaque geometry skips the extra target. Rasterisation through the sky uses the selected
coverage count at the same shading dimensions. `Engine/ResolveMSAA.shader` reads colour and depth with
`sampler2DMS` and averages them into the ordinary target before transparents. At a mixed silhouette
the averaged device depth is an approximation for fog and soft particles. Foreground depth stays separate.
The reduced camera's shader controls, spatial filter, colour and choice of sample count belong to its
consumer. `ViewPreparation` queues the matching opaque and sky variants and the single-sample resolve.

Checked the 4-sample path on Vulkan and OpenGL, with 1-sample foreground attachments before the ordinary
SSAA resolve. In Vulkan validation checked toggling coverage on/off, resizing, resolving before fog and
the sky-only path. Additional colour and depth storage at four samples costs 48 bytes per source pixel.

Validated a stack with a background, a lighting view and another overlay under Vulkan validation.
At 960 × 540 output and 2.25× SSAA, a 0.25 scale gave 240 × 135 and 1.0 gave 960 × 540, while
the foreground stayed at 1440 × 810. Tested changing scale, bypassing the intermediate pass, mask
exclusion, a disabled background and volumetric objects using both views' depth buffers.
