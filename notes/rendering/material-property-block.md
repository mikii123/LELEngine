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
