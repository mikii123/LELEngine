## GPU particles (VFX)

- Runtime in `LELEngine/VFX` (graph asset, compiler, codegen, runtime, instance), shaders in
  `LELEngine/ShaderLibrary/Engine/VFX`, editor in `LELEngine.Editor/VFX`, scenes in `TestGame.Scenes/VfxTestScene.cs`
  (showcase) and `TestGame.Scenes/VfxStressScene.cs` (load test).
- Frame flow: `VisualEffect.LateUpdate` only queues (`VfxInstance.Simulate`); the renderer's first pass
  (`VfxSimulationPass` -> `VfxRuntime.RunSimulation`) runs the CPU half of every queued effect, packs every system's
  parameter block into one uniform buffer, then dispatches all systems in phases (frame kernel `VfxFrame.shader`,
  all initialize kernels, all update kernels, per GPU-event layer) with one barrier per phase. Until 2026-12-10 the
  phases were only counted (`EndPhase`): the devices put a barrier before every dispatch (GL `glMemoryBarrier` after
  each, Vulkan a write after a write on the shared counter pool); a phase's dispatches are now one group of
  independent dispatches (`CommandList.BeginIndependentDispatches`, `notes/device/vulkan-ordering-caches.md`).
- The per-system counters live in one shared pool (`VfxRuntime.CounterBuffer`, a 64-uint block per system). Their
  layout is defined three times and must stay in sync: `VfxCodegen.Counter*` (C#), `VFX_C_*` in `VfxCommon.glsl`,
  `C_*` in `VfxFrame.shader`.
- Generated GLSL must avoid reserved words: `active`, `half`, `output`, `input`, `filter`, `sample`, `common`,
  `partition` all fail to compile on NVIDIA.
- Debug switches (environment): `LEL_VFX_DUMP=1` writes every generated kernel and draw program plus the compile
  messages to `%TEMP%\LELEngine\VFX`; `LEL_VFX_DEBUG=1` logs every system's counters (spawn, alive, dead, draw
  arguments, alive bound) once per 60 frames; `LEL_VFX_CHECKSORT=1` reads every sort back every 120 frames and
  logs OK or FAILED (stalls, debugging only).
- Showcase: `TestGame.exe vfx=1`. `LEL_VFX_ONLY=puffs|fireworks|cubes|ribbons` runs one effect, `LEL_VFX_SOFT=0`
  and `LEL_VFX_SORT=0` switch soft particles and GPU sorting off.
- Load test: `TestGame.exe vfx=1 vfxstress=1 gi=0 exitseconds=12` prints `[VfxStress]` lines every two seconds
  (CPU per stage, GPU per pass, dispatches, barriers, bytes allocated). Parts: `vfxbig=N` (one N-particle system,
  default 1M), `vfxsorted=N`, `vfxsmall=N`, `vfxidle=N`, `vfxbehind=N`; 0 leaves a part out.
  `LEL_VFX_BIGSORTED=1` makes the big system alpha blended (sorted), `=2` alpha blended unsorted. In GPU-bound runs
  the driver's wait for the GPU shows up inside the simulation pass's "readback" time; that is not CPU work.
- Editor automation (`LELEngine.Editor.exe project=<path> ... screenshot=<folder> screenshotframe=N exitframe=M
  maximize=1`): `createvfx=N;<Assets/... .vfx>` writes the default graph, opens it and adds an effect to the scene;
  `vfxgraph=N;<path>` opens the window on an existing asset; `dumpview=N;<folder>` writes the scene view's own image.
  See `LELEngine.Editor/TestHooks.cs` for the rest.
- The editor's saved layout (`%APPDATA%\LELEngine\Editor\layout.ini`) leaves the scene view a few pixels tall on
  this machine; for scene-view screenshots back the file up, delete it for the run, and copy it back afterwards.
- `uint` uniforms must be set with `ShaderProgram.SetUint`: `SetInt` on a uint uniform is a GL error, the value
  stays 0, and an indirect dispatch sized from it hangs the GPU for seconds per frame.
- Stopped effects (2026-12-01, for pooled objects that let their particles live out their lives before they are put
  away): `VisualEffect.isFinished` (`VfxInstance.Finished`) is true when nothing is left to show: no spawner runs or is
  about to start (a play not simulated yet counts) and every system's `AliveUpperBound` is 0 (the last readback's count
  plus everything spawned since), so it turns true a few frames after the last particle died, never before;
  `aliveParticleCount` alone reads 0 in the frames before the first readback, with particles already alive. True while
  disabled or without a graphics context; false while frozen off screen (Simulate When Visible: the particles do not
  age), so a caller waiting on it needs its own way out (`Instance.Frozen`, a time limit). And `Stop()` now cancels a
  play still pending: `Play()` raises OnPlay at once and again at the next simulation (for graphs not built yet), so an
  effect played and stopped before its next simulation (a pooled object spawned and put away in one frame) had its
  spawners started after the stop and went on spawning. Particles that live as long as their effect (lifetime 1e9)
  do not end with a stop: the graph ends them itself (a custom code block on an exposed property setting
  `attr_alive = false`). Not covered by the engine's own tests; used and run (graphs built on Vulkan) by a game's.
- Added 2026-11-06 (ports of Shuriken effects need them): builtin `previousLocalToWorld` (`Operator.PreviousLocalToWorld`;
  uniform matrix slot 2 `vfxPreviousLocalToWorld`, `VfxEvalContext.PreviousLocalToWorld` = the transform of the last
  simulated frame, the current one on the first) and `Block.SpreadAlongPath` (Initialize: this frame's spawns spread
  evenly from the previous to the current emitter position, so a trail emitted per unit of distance does not bunch per
  frame); `Block.RandomForce` (Min / Max, PerFrame or PerParticle, World or Local); `Block.LimitSpeed` (Max Speed,
  Dampen as `1 - pow(1 - dampen, dt * 60)`); `Block.FlipbookOverLife` rewritten (Frame Count, Cycles, Start Frame;
  WholeSheet, or RandomRow with Rows: a sheet whose rows are variants). Quad and strip outputs: `UvRotation` (0 / 90 /
  180 / 270, turns the texture's u axis along the quad's up or the strip: wide spark textures on stretched quads) and,
  in Simple UV mode, `UV Scale` / `UV Offset` inputs (per particle, e.g. a custom attribute; Time x speed into UV
  Offset scrolls a beam); `VfxCodegen.EmitUv`.
- Output lighting `LitPerVertex` (2026-11-10, for SmokeOn's particle smoke): `VfxShade` (sun with its shadow map, ambient,
  the GI volume) runs in the vertex stage for a white surface (`v.lighting`, a new member of `VfxVaryings`, 1 for the
  other modes) and the fragment multiplies its colour by it; two-sided picks the side the camera sees (no
  `gl_FrontFacing` there); nothing in the shadow pass. Why: `Lit` evaluates the shadow map and the radiance cache
  probes for every fragment of every layer, so large overlapping particles cost with their area: SmokeOn's hover
  cloud (~690 lit quads) took 25 ms of `Transparent.Draw` on the 780M, 2.2 ms unlit, 0.4-0.6 ms per vertex. Verified
  on quads (Octagon, normal bending, soft particles) only; mesh and strip outputs and `CastShadows` with it are not.
- Output setting `LowResolution` (2026-11-10, blended outputs without ZWrite; `VfxOutputDescription.LowResolution`,
  `VfxDrawEntry.LowResolution`): `TransparentPass` draws every such entry, in their sorted order, into the layer of
  `Rendering/LowResolutionTransparency` at the place the last of them sorts: half the scene target's size, RGBA16F
  cleared to (0, 0, 0, 1) (alpha = what the scene shows through), Depth32F filled from the transparent pass's depth copy
  with the farthest of each 2 x 2 (`Engine/LowResolutionDepth.shader`); the draws use blend states 4-6
  (`VfxRuntime.SetDrawState`: the colour as usual, alpha x (1 - a)); `Engine/LowResolutionComposite.shader` lays it
  over the scene (Blend One SrcAlpha) from the four nearest texels weighted by the eye-depth match, so outlines in front
  stay sharp. Soft particles read the depth copy at `gl_FragCoord * 2` (codegen), points get half the viewport height.
  Profiler section `Transparent.LowResolution`. Order against other transparent objects is the layer's, not each
  particle's (HDRP's low-resolution transparency has the same limit). Why: SmokeOn's dense particle smoke (5-7k lit
  quads up to 10 m) cost 2-3 ms of fill at full resolution on the 780M, 0.5-0.6 ms in the layer.
- Materials in the same layer (2026-11-22): render state line `LowResolution On` (`ShaderRenderState.LowResolution`,
  per variant, so a `[Toggle(KEYWORD)]` and `#if KEYWORD` around it make it a material's switch; it sends a shader
  without a queue to Transparent). `TransparentPass` draws meshes, trails, custom renderers and static batch parts of
  such materials into the layer with the particle outputs, all in their sorted order (`DrawsLowResolution`, the layer
  laid over the scene where the last of them sorts); the per-entry drawing is one method for both
  (`DrawMaterialEntry(..., lowResolutionLayer)`), so the full-resolution path is the old one (frames of a large
  transparent scene before / after: max 2 of 255, as two runs of the new build). Only blends the layer can hold go
  there (`ShaderRenderState.DrawsLowResolution` / `LowResolutionProblem`): colour factors as the shader's with the
  target's factor One or OneMinusSrcAlpha and a source factor that does not read the target, no ZWrite, no GrabPass;
  `ApplyLowResolution` replaces the shader's alpha factors by Zero, (One for additive, OneMinusSrcAlpha otherwise), as
  the particles' states 4-6. Anything else draws at full resolution and the shader's load says why (`[Shader]
  LowResolution On in X draws at full resolution: ...`); so do the material's objects when there is no depth copy to
  build the layer from. `Engine/SceneDepth.glsl` reads the depth copy at `gl_FragCoord x lelSceneDepthPixelScale`
  (clamped to the copy; `SceneDepthTexture.SetUniforms(..., pixelScale)`: 2 in the layer), so `SceneDepth On` shaders
  need no change. Profiler sections `Transparent.LowResolution` (the layer's depth and its draws) and
  `Transparent.LowResolutionComposite` (the lay-over). Measured (RTX 3080 Ti, 3440 x 1318 with super sampling 2.25,
  300 large additive soft sheets over a field of rocks, the camera inside them): their cost against none 2.6-4.1 ms at
  full resolution, 1.3-1.7 ms in the layer (its depth and clear ~0.4 ms, the lay-over 0.2 ms); pictures against full
  resolution: mean 0.03-0.11 of 255, 0.2-0.3 % of the pixels over 2 (in the gaps between objects in front).
- A block's locals carry its salt (`triggerAmount_<salt>`, `randomForce_<salt>`): two blocks of one kind in a context
  compiled to a GLSL redefinition before; a CustomCode block opens its scope before its input declarations for the
  same reason (two CustomCode blocks declaring `Length` in one Update).
- A texture whose shape lives in alpha or packed channels with black RGB draws nothing through an additive output
  (`FragColor = rgb * a`); such textures come from shaders that compute the colour from the channels (KriptoFX's
  `Tint * G + Core * R`): bake that into the texture before using it in a graph.
- Outputs can refract (2026-11-30): settings `Refraction`, `RefractionStrength`, `RefractionBlend` and the input
  `Normal Map` on quad, mesh and strip outputs bend the scene behind the particles through the transparent pass's
  scene copy, as a material with GrabPass. How it works, the bounds a refracting system needs and what was
  verified: "VFX graph outputs refract" in `notes/rendering/refraction.md`.

## Culling by what is drawn, properties set cheaply (2026-12-10)

- Found reading a game's effects: systems were culled and frozen off screen by their particles' positions plus 10 %
  and half a unit, so a beam whose middle left the view vanished, flashes and halos of tens of units popped at the
  edges; a world-space trail whose old puffs had all left the view froze there and spawned nothing more while its
  emitter flew into the view (it arrived without its trail); a script setting the same number every frame re-baked
  every curve of the instance.
- Bounds hold the particles as drawn: every automatic system's update widens them by `vfxBoundsReach`
  (`VfxCodegen.BoundsReach`), the farthest of its outputs' `VfxOutputReach` (`VfxCompiler`): the output's blocks are
  followed when the graph compiles (each block's writes of size / scale / position / pivot seen by taking them out of
  the writer's written set before it runs, `FollowReach`): Size / Scale Over Life and Set size / scale with constant
  values compose a multiplier, an addition or a set value (a curve's largest magnitude, sampled 129 times); the shape's
  reach at size 1 (`FollowShape`: half a quad's diagonal, 1.5 for the triangle, a mesh's farthest corner) and half the
  speed times an AlongVelocity quad's Velocity Scale. Anything else (a value that is not a constant, Blend, custom code
  writing them, strips, lines, points, a pivot written anywhere) leaves the system's reach unknown
  (`VfxSystemDescription.ReachUnknown`): its bounds are positions only and the camera does not cull it by them
  (never frozen off screen, drawn in every view); a refracting one keeps the update's size for its scene copy, as
  before. In a game's 28 graphs every system but the strips' has a known reach.
- A system still spawning (a play pending or a spawner of its own running) is seen while a box of `EmitterReach` (2
  units) round its emitter is in the view, whatever its bounds of a few frames ago say (`VfxInstance.CollectDraws`).
- Properties: `VisualEffect.SetProperty` keeps a copy and tells the instance of that property alone (was: every
  override set again); a number equal to the one set changes nothing; `SetFloat` / `SetInt` / `SetBool` / `SetVector2/3/4` /
  `SetColor` change the override's value in place (no allocation; `SetInt` / `SetBool` allocated a value every call,
  the same number included, and a copy too for a new one, until 2026-12-15). The instance bakes its curves again only when a curve or
  gradient changes (`CurveVersion`, apart from `PropertyVersion`, which still has the values depending on properties
  worked out again).
- Verified by a game's tests (every graph compiles with a known reach but the strips; a beam's update reads its scale;
  a number set again changes no version, a new one no curve version) and the rest of its tests, and screenshots of a
  batch editor on Vulkan (780M): a graph with refracting outputs over code-drawn lightning, shots in flight. Not
  checked: an emitter flying into the view from off screen, a beam with its middle off screen, OpenGL, the cost.
- Manual bounds from exposed properties follow them (2026-12-19, nightly review): `UpdateManualBounds` compared the
  properties' version with `StaticVersion`, which `WriteParameters` had just brought up to date, so bounds whose center or
  size came from a property were worked out once and kept after the property changed (culled while on screen, frozen
  with Simulate When Visible). They keep their own version (`VfxSystemState.BoundsVersion`).
