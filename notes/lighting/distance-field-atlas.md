## Mesh distance field atlas: shapes, settling, freeing, growing (2026-10-24)

- `DistanceFieldAtlas` (`Rendering/DistanceField`) keys fields by mesh and shape (`ShapeKey`: |scale| / its largest
  component, thousandths; every uniform scale is (1000, 1000, 1000)), built at that shape (`MeshDistanceField.Shape`,
  bounds and distances in shape units). `LumenScene` draws a field at `UniformScale(scale, shape)` (the largest u with u
  x shape inside the scale on every axis: the scale's largest component for its own shape, smaller for a borrowed one):
  the object table's bounds, padding and mesh bounds are times u (`SceneObject.Scale` = shape x u), and `atlasSize.w` =
  u multiplies the sampled distance in `SceneObjectDistance` (Engine/SceneObjects.glsl, the only atlas read). Surface
  cache cards keep the scale they were laid out for (`SurfaceCardSet.Scale`, the capture's `objectScale`).
- `LumenScene.ResolveField`: a renderer seen for the first time gets its shape's field (built when missing); after its
  shape changes it builds none until the shape held `ShapeSettleSeconds` (0.25 s of `Time.timeD`; frame counts settled
  at the extremes of a sine at 1000 fps), meanwhile it takes the atlas's field of the new shape if there is one, else
  keeps its previous one (`IsValid`), else has none. States per renderer (`fieldStates`), pruned when renderers go.
  Before: effects scaling every frame (New Frontier's flashes, 0.5 -> 2) made a field per frame (and a GPU readback
  each) until the 1024 slices were full, then "Atlas full" once per new scale, and later meshes got no field.
- Room: slices come first fit from a free list (merged neighbours). No fit: the fields unused for `EvictAfterFrames`
  (30) frames are freed (`IsValid` false; the copy kept on the mesh re-uploads them when needed again), then the texture
  doubles (`Grow`: new texture, glCopyImageSubData, `[SDF] Distance field atlas grown to N slices`) up to `MaxDepth` =
  min(4096, GL_MAX_3D_TEXTURE_SIZE) (32 MB); then the request fails, warned once (`ReportFull`), and fails at once for
  the rest of that frame. `GLCapabilities.Max3DTextureSize`. Old `.sdf` files and caches stay valid: a key always meant
  a field built at key / 1000 (`BakedDistanceField.ShapeKey`, same file layout).
- Verified: TestGame frames vs. before (animate=0): VCT max 2 of 255 (mean 0.024: shape quantization, half floats in
  shape units), Lumen within run-to-run noise; 13 fields instead of 14 in the room. `sdfatlas=1` (`SdfAtlasProbe`):
  30 shapes grow the atlas to 2048, 30 other shapes a second later reuse the room of the first (no growth), 120 more
  grow it to 4096 and warn once (99 fields, 64 objects without), a box whose shape changes every frame builds no field
  for 3.5 s and one 0.25 s after it holds. New Frontier's Flight scene firing for ~500 frames: 4 fields, no warning.
- Builds in chunks, over frames (2026-11-20, the user's report: the editor crashed right after a Mesh Baker bake of a
  few hundred models, twice). The bake wrote its .mesh (~5 M triangles, a flat 44 x 6 x 44 field), then the field's build
  was one dispatch of every texel against every triangle, one thread per texel: 11,616 threads looping 5 M triangles
  ran for seconds, Windows reset the driver (System log `nvlddmkm` 153, WER `LiveKernelEvent` 141 = TDR) and NVIDIA's
  GL driver ended the process (0xc0000409 in nvoglv64.dll). Now (`Engine/SdfBuild.shader`): a work group of 64 threads
  per texel, each taking every 64th triangle, folded in shared memory (unrolled: no barrier in a loop), so a flat field
  fills the GPU; a dispatch takes one chunk of the triangles (`PairsPerDispatch` 2^27 texel x triangle pairs; chunks of
  whole 64s of triangles, 3,072-byte aligned ranges, every bound range under GL's 128 MB storage block minimum), every
  texel's nearest squared distance and winding kept between chunks in a per-build buffer, the last chunk writes the
  atlas; chunks are flushed once `FlushPairs` (2^24) pairs went to the GPU since the last flush (since 2026-11-23: a
  long chunk on its own, the small fields of a load together with the frame; every chunk was a submission of its own on
  Vulkan). On Vulkan the work group's lanes fold with subgroup operations (`subgroupMin` / `subgroupAdd`, then the
  subgroups' results: one barrier instead of five; OpenGL keeps the shared-memory folds). A frame spends at most
  `PairsPerFrame` (2^27; its first chunk always runs),
  the smallest build first (`BeginFrame` continues them); `GetOrBuild` / `Find` give a field only once `IsBuilt` (the
  renderer keeps its previous field or has none meanwhile, as for a settling shape); a build nobody asked for in
  `EvictAfterFrames` frames is dropped (its slices free); eviction skips builds going on; a build whose field another
  atlas kept on the mesh meanwhile takes that copy. `BuildsOverFrames = false` (the build's `DistanceFieldBaker`) runs a
  build whole, still in short dispatches. Triangles are uploaded per build a block at a time from the mesh's vertices and
  indices (`GetTrianglePositions` keeps its copy on the mesh for good). Chunk boundaries depend only on the field and the
  mesh, so a field is the same bit for bit however the frames cut it. Fields differ from the old single-thread sums only
  in the winding's rounding (the sign is read at 0.5 of a whole turn): the editor's cache stays valid.
- Verified with scratchpad `SdfCheck` of session f827bec7 (real driver, hidden context; RTX 5070 Ti): icosphere, box,
  box at shape (1, 0.25, 0.5), torus, open quad, a 4-chunk icosphere all equal to a CPU reference in doubles (0 signs
  differ, distances within half-float precision, < 1e-3); over frames == at once, a second build bit-identical; 5.12 M
  triangles over an 800-wide disc (44 x 6 x 44, 59.5 G pairs): 445 dispatches over 445 frames, a frame median 1.46 ms,
  max 11 ms, the first frame 115 ms (the 245 MB upload), 64 sampled texels equal to the reference; a 327,680-triangle
  build dropped after 30 frames unasked (slices 44 -> 0). glslang (`ShaderValidator`, scratchpad `GlslangCheck`): 0
  errors, 0 warnings. Not run: the editor itself (the bake again), the 780M (expect several times the frame times).
