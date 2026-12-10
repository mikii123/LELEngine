## MaterialPropertyBlock, [PerRendererData], ICustomRenderer (2026-10-31)

- Game effects belong in the game's repo, not here (the user's correction, 2026-10-31): a plume component written for
  one game was moved out; the engine keeps only the general features it needed (below).
- `MaterialPropertyBlock` (`Shaders/MaterialPropertyBlock.cs`, Unity's): float / int / vector / color / matrix / texture
  / float[] / vec4[] values by uniform name, written in place (no allocations when a block is updated every frame).
  `Material.SetUniforms(program, block)` uploads the material's values, then the block's (textures on the units after
  the material's: `TextureProperty.Bind`, `FloatProperty.UploadFloat` are the shared upload helpers). Names outside the
  shader's Properties block stay in the program for the next draw (a material uploads only declared names): shaders
  declare their per-renderer values with `[PerRendererData]` (`ShaderProperty.PerRendererData`; the material editor
  leaves them out and says how many there are).
- `MeshRenderer.SetPropertyBlock` / `GetPropertyBlock` / `HasPropertyBlock` (a copy, not serialized, as Unity): applied
  by the transparent pass and the per-object opaque draws (`Render`, `RenderSubMesh`); a renderer with a block leaves
  the GPU-driven buckets (`GpuScene.BuildTables`: per object, like shaders without an instanced variant). Depth, shadow
  and GI passes draw geometry only and ignore it.
- `MeshRenderer.forceRenderingOff` (2026-11-21, Unity's): while set the renderer draws nothing, as if disabled, in
  every list the frame builds (`Renderer`'s partition: cameras, shadow maps, GI; a static batch hides its part,
  `StaticBatch.Refresh`), and the scene view's clicks pick through it. A property over a `[NonSerialized]` field: never
  saved, the component stays enabled and the object active. For what a script hides for a while without changing the
  object's own state: an edit-mode preview that puts something else in a mesh's place used to have only `enabled` /
  `SetActive`, which a scene or prefab saved meanwhile (or the edit scene kept across play mode) took with it. Nothing
  puts it back but the script (a scene reloaded from its file, or after a script reload, has it off). Verified with a
  game's edit-mode preview in a batch editor (scene view captures: the hidden meshes gone while set, drawn again when
  cleared, the scene never marked changed) and its tests (the renderer stays `enabled`); not exercised: a static
  batch's part hidden this way.
- `Rendering/ICustomRenderer.cs`: a component (a game's script too) that draws a mesh it builds itself, shaped by its
  shader from per-draw values: `Material` and `PrepareDraw(out mesh, out block, out boundsMin, out boundsMax)`
  (false: nothing this frame). `TransparentPass.CollectCustomRenderers` takes them from the frame's behaviours on the
  camera's layers (active and enabled, a material whose program links), `GeometryPool.Prepare`s the mesh (code-built
  meshes are fine) and adds one entry each at the centre of its bounds (sorting; grab rectangles from the local bounds
  with the world matrix); drawn with the component's transform and the block on top of the material, no shadows, no
  GI. The inspector lists the material in the component's material section (`InspectorPanel`).

## Overlay materials (2026-12-10)

- The ask: a mesh renderer given a material that lays an animated layer over its own geometry (a glow, a heat, a
  shimmer of the air over it), drawn optimally; engine changes allowed. There was no way to draw a renderer again
  (no `DrawRenderer`, materials past the sub-mesh count are never drawn); the workaround was a twin child renderer per
  part, which does not follow the source's LOD level by itself.
- `MeshRenderer.AddOverlay(material, block = null)` / `RemoveOverlay` / `HasOverlay` / `HasOverlays` / `OverlayCount` /
  `GetOverlay`: runtime only (`[NonSerialized]`, never saved). Each overlay is drawn in the transparent pass, in its
  material's queue, over every sub-mesh whose own material is opaque (not the glass), with the renderer's transform and
  the overlay's own values (`block`, copied as `SetPropertyBlock` copies; given again, the same material only takes
  new values). It draws wherever and whenever the renderer does: `Renderer.Partition` puts a renderer with overlays in
  the camera's transparent list (`HasTransparentParts || HasOverlays`) after the same checks as any (layers,
  `forceRenderingOff`, the host's hidden objects, `LODGroup.IsHidden`: an overlay goes with its LOD level, an impostor
  showing hides it), and `TransparentPass.Collect` adds its entries after the frustum test (`CollectOverlays`; entry
  `Overlay` true: `DrawMaterialEntry` sets the entry's block, not the renderer's). The renderer's own opaque parts keep
  their path (GPU-driven where they can be): the overlay adds draws, it changes nothing of them. A part of a static
  batch leaves the batch when it gets one. Sorted where the renderer is, after its own transparent parts among equals.
- Lying on the surface: the overlay's geometry is the mesh's, so a shader that writes `gl_Position` as the opaque
  passes do (`invariant gl_Position;`, `projectionMatrix * viewMatrix * modelMatrix * vec4(vPosition, 1.0)`) lies on
  it under `ZTest LEqual`; a hair of depth pulled towards the camera (the outline shader's way, `clip.z` from a pushed
  view position) keeps it from flickering where the instanced prepass rounds differently.
- An overlay with `GrabPass <FloatProperty>` reads the scene as drawn before it: one copy of its pixels per draw that
  reads, so a distortion overlay belongs on one renderer of an object (its largest part), not on every part. The
  readable rectangle is the mesh's bounds widened by the material's float (not the block's): a block can scale the
  shift down, never past the material's value. A vertex function that pushes the surface out past the mesh's bounds
  clamps its lookups at the rectangle's edge (keep the push small).
- An overlay on an impostor's renderer draws on the surface the impostor shows from far: its shader uses the
  impostor's includes ("Drawing over an impostor" in `notes/rendering/impostors.md`).
- A grab overlay bends the scene through the object's own surface, the object too: it reads as the object's shape
  warping, not as something given off it (a game's heat shimmer went from such an overlay to sprites emitted off the
  surface for that).
- Verified by a game's tests (overlays on every real part of a model, an impostor variant on its impostor, all of them
  gone after) and screenshots of a batch editor (the layer on the meshes and on an impostor from far; a grab overlay
  warping the scene over and round the meshes at ten times its strength, while a game used one). Not measured: the cost
  of many overlaid renderers.
