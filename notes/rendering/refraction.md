## Refraction: GrabPass, LitTransparent / ParticlesUnlit REFRACTION (2026-10-24)

- Render state line `GrabPass On | Off | <FloatProperty>` (`ShaderRenderState.GrabPass`, `GrabOffsetProperty`), per
  variant like the others: Unity's per-object GrabPass. Right before such an object draws, `TransparentPass` copies the
  scene drawn so far (opaques, sky, the transparent objects before it) into `SceneGrab` (`Rendering/SceneGrab.cs`):
  RGBA16F, rgb the HDR color, a the linear eye depth of the opaque surface (`Engine/SceneGrab.shader`, texelFetch of
  SceneColor + SceneDepth under a scissor per rectangle), bound on texture unit 21 (9, the GI resolve normals unit, on
  contexts with fewer units). Made on the first copy, follows the target size, freed in `ReleaseSceneReferences`.
  The user chose (2026-10-24) the per-object grab over one copy before the transparents: refracting glass must see the
  glass and particles behind it; the cost of more copies was accepted.
- A grab variant always draws in a transparent queue: `Finish` lifts a declared opaque queue to GeometryLast + 1, and
  `Material.renderQueue` does the same for an override.
- Copies are planned per frame (`TransparentPass.PlanGrabs`, only when an entry grabs): every entry's drawn rectangle =
  its bounds projected (mesh bounds x LocalToWorld, VFX system bounds; the whole screen when unknown or crossing the
  camera plane); a grab entry reads that widened by the largest shift its offset property allows
  (`SceneGrab.Widen`: sqrt(2) x strength x |projection| / 2 / nearest w, plus a texel; `GrabPass On` reads the whole
  screen). It joins the latest copy (its rectangle is copied with it) while nothing drawn since overlaps what it reads,
  else a new copy is taken before it; overlapping rectangles of one copy merge (`MaxCopyRects` 16), more than
  `MaxDrawnRects` 32 draws since a copy collapse into their bounding box. Off-screen grab entries take no copy.
  Stats: `TransparentPass.Grab.CopyCount` / `CopiedPixels`; TestGame `stats=1` prints `grabs N (px)`.
- `Engine/GrabPass.glsl` (uniforms set by `SceneGrab.SetUniforms`: lelGrabTexture, lelGrabRect (uv of the readable part,
  the lookups are clamped to it), lelGrabScreen, lelGrabDepth (eye depth = (z*x + y) / (z*z + w) from the projection's
  depth rows, row vectors: x = M44, y = -M43, z = M34, w = -M33), lelGrabAxisX / Y (camera right / up x projection
  scale / 2)): `LelGrabEyeDepth`, `LelGrabUV`, `LelSampleGrab`, `LelSceneRefraction(bend, strength)`. `bend` is the
  normal map's tilt as a world vector across the surface (tangent x n.x + bitangent x n.y, length <= 1); the lookup moves
  against it (light entering glass: a convex bump magnifies) by strength world units at the fragment's distance
  (x gl_FragCoord.w: the same world size at any distance and resolution). Depth mask (the user's original ask: only
  what is behind refracts): keep = saturate((grab depth at the shifted spot - fragment depth) / strength), and a second
  lookup at offset x keep when below 1, so surfaces in front (drawn opaque before, or closer than the shift) are never
  pulled in and no seam shows where the surface meets geometry behind it.
- `Engine/LitTransparent.shader`: `[Toggle(REFRACTION)] Refraction`, `NormalMap` (in the variant it shapes the lighting
  too), `RefractionStrength` (world units, 0.1). The variant: `Blend Off`, `ZWrite On` (the nearest surface wins where
  the object overlaps itself, as Unity's refraction shaders), `GrabPass RefractionStrength`; output = behind x (1 -
  opacity) + scattered x opacity + reflected (the blended look, refracted). Cull Off objects draw back then front faces
  with one grab (the front faces overwrite).
- `Engine/ParticlesUnlit.shader`: `Refraction`, `NormalMap`, `RefractionStrength` (x alpha), `RefractionBlend` (Unity's
  Distortion Blend: own color where alpha - blend > 0; 0.5). Per blend mode: Alpha / Premultiply blend the refracted
  scene normally; Additive adds (behind - scene here); Soft Additive and Multiply switch to `Blend One One` and add
  (their blend over the refracted scene - scene here); Opaque goes to queue GeometryLast + 1. 74 keyword combinations.
- `Material.SetUniforms` uploads declared defaults for numeric properties a material lacks (`ApplyMissingProperties`,
  `ShaderProperty.DefaultValueProperty`; Color / Emissive / Roughness keep `ResetStandardUniforms`): a program keeps
  uniform values between draws, so an old material (saved before the shader gained a property) showed the previous
  material's value. The material inspector shows those effective values.
- Limitations: transparent objects in front that sort before the grab object are in the copy without depth (they can
  be refracted); triangles of one draw read the same copy; screen space: what is off screen or hidden is not there (the
  shift falls back to the unshifted pixel, a thin seam beside foreground objects). VFX graph outputs have no refraction.
- Verified: TestGame `refraction=1` (`BuildRefraction`: bumpy pane with a red post in front, bumpy sphere, haze and
  additive particle quads; procedural normal maps): with the mask the post stays sharp, without it (keep = 1) it smears
  into the glass as in Unity; 3 copies for 4 grab objects. Probe project (scratchpad `RefractionProbe`, editor script
  calling `ShaderValidator` through reflection): all 74 variants pass glslang and link on GL, render states per variant
  as above; a batch build lists exactly the used variants in ShaderVariants.txt; an old LitTransparent material shows
  Refraction Strength 0.1 in the inspector. Default room vs. HEAD build (animate=0): differences below run-to-run noise.
