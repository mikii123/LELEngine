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
  shift falls back to the unshifted pixel, a thin seam beside foreground objects). VFX graph outputs refract since
  2026-11-30 (below).
- Verified: TestGame `refraction=1` (`BuildRefraction`: bumpy pane with a red post in front, bumpy sphere, haze and
  additive particle quads; procedural normal maps): with the mask the post stays sharp, without it (keep = 1) it smears
  into the glass as in Unity; 3 copies for 4 grab objects. Probe project (scratchpad `RefractionProbe`, editor script
  calling `ShaderValidator` through reflection): all 74 variants pass glslang and link on GL, render states per variant
  as above; a batch build lists exactly the used variants in ShaderVariants.txt; an old LitTransparent material shows
  Refraction Strength 0.1 in the inspector. Default room vs. HEAD build (animate=0): differences below run-to-run noise.

## VFX graph outputs refract (2026-11-30)

- The user's ask: an effect's blast wave should bend the scene from its graph, as a material with GrabPass does, not
  from a mesh and a shader beside it. Textured outputs (quad, mesh, strip) got the settings `Refraction`,
  `RefractionStrength` (world units, the largest shift, 0.5) and `RefractionBlend` (0.5), and with Refraction on the
  input `Normal Map`: the same meaning as Engine/ParticlesUnlit's (the strength is scaled by the fragment's alpha;
  the particle's own colour shows over the bent scene where its alpha passes the blend, 1: never).
  `VfxOutputDescription.Refraction` is on only for blended outputs outside the half-resolution layer (the copy exists
  only in the transparent pass, at full resolution): Opaque / AlphaClip, LowResolution, point and line outputs
  ignore the setting.
- The fragment (`VfxCodegen.EmitRefraction`, `#include "Engine/GrabPass.glsl"`): the map's tilt (sampled on the
  Main Texture's coordinates, the flipbook frame too) along the world directions the texture's u and v grow in,
  taken from the screen derivatives of `v.worldPos` and the uv (no new varyings: any orientation, angle, UV
  rotation, mesh or strip has them), into `LelSceneRefraction(bend, strength x alpha)`; then `mix(behind, colour,
  own)` for Alpha and Premultiplied, and for Additive `colour x own + (behind - scene here) x (1 - own)` (added to
  the scene as it is: the bent scene comes in as the difference). Strength and blend ride in `vfxFragmentParams` z
  and w. No map connected (a constant without a texture): the particle is a lens, a dome over its face
  (`sin(pi r)` from the middle: flat there and at the rim); a property without a texture binds
  `Texture2D.normalTexture` (`TextureSlot.NormalDefault`): no shift.
- The pass: `VfxDrawEntry.Refraction` / `RefractionStrength`; `TransparentPass` makes such an entry a grab entry
  (`PlanGrabs`: its drawn rectangle from the system's bounds, read widened by the strength), takes the copy before it
  when it starts one (then `VfxRuntime.InvalidateDrawState`: the copy leaves its own program and state) and hands the
  grab to `VfxInstance.Draw(..., grab, readable)`, which sets the grab uniforms on the output's program. Drawn with
  no grab (outside a transparent pass) a refracting output draws nothing.
- Bounds (found on the first run: vertical streaks under a large quad, its lookups clamped to a copy a few pixels
  wide). A system's automatic bounds were its particles' positions with a margin of a tenth of their span plus 0.5:
  one shockwave quad 100 units wide at one point had a box of a unit, and the copy is taken inside the bounds. The
  update kernel of a system with a refracting output now widens the bounds by each particle's reach
  (`VfxCodegen.BoundsIncludeSize`: 0.7072 x size x the largest scale, half a quad's diagonal; size and scale are
  loaded in that kernel then). Only those systems: the others' update reads nothing more. Sizes changed in the
  output context (Size Over Life there, velocity stretch) are not in the bounds: growth there has to stay within
  the stored size, or the system needs Manual bounds. The limitation that remains for every system: the drawn
  rectangle of a non-refracting output with large particles is still its positions' box, so a later grab can join a
  copy taken before such an output drew.
- Verified in a batch editor on a project's effect graph (one growing quad flat on a plane with a ripple map, 45
  patches a second with a noise map, both Additive with blend 1, in a queue before the effect's other outputs):
  the scene's rocks and hulls bend with the wave and the patches, the effect's own later outputs stay crisp, no
  streaks once the bounds held the size; the graph compiles without messages. Not checked: mesh and strip outputs
  with refraction, a refracting output with soft particles or lighting, Vulkan, the cost (a copy of the bounds'
  rectangle per refracting output a frame, shared while nothing draws over it in between).
