## Volumetric objects: more lights, light into the GI (2026-11-16)

The user's three asks: the sun's Affects Volumes did nothing; many lights in a cloud (lamps of a station in a storm) no
longer got into it ("how far can the count go before performance drops?"); clouds should contribute to the GI, with
switches.

- The sun's switches: a cloud took its sun (`Sun` or the main light) as colour x strength x `SunStrength`, whatever the
  light's `AffectsVolumes` / `VolumetricStrength` said (only the other directional lights and the local lights honoured
  them). `VolumetricObjectBase.SunRadiance` is the sun's light on the cloud now (zero with `AffectsVolumes` off, times
  `VolumetricStrength`); the march and the GI's media volume read it.
- Live or baked is each light's own setting, `Light.Mode` (`LightMode` Live, the default, / Baked; under Volumes, shown
  with Affects Volumes; `VolumeMode` / `LightVolumeMode` until 2026-11-19, see "Lights without a limit"), never the
  engine's choice (2026-11-17, the user's rule: "nie dawać silnikowi decydować"; until then the longest ranges took the
  live channels, so a shield's short break flash near the game's storm joined the
  baked lights and reworked all 22 of them as it came and as it went: 8 and 2 ms of GPU in one frame each, a hitch in
  combat). `MaxLights` 8, `MaxBakedLights` 64; `GatherLightSlots(slots, baked)`: live = the cloud's own `Lights`, the
  scene's other directional lights, then the Live scene lights that reach the shape in `Light.Active` order (the order
  they were enabled: a light that comes later never takes another's channel); live lights past the 8 channels are left
  out of that cloud (`VolumetricObjectBase.LiveLeftOut`, a warning once per cloud, and the inspector's line says how
  many). A script that makes a light sets its mode right after `AddComponent`: clouds gather their lights when the
  frame renders, so it is never in the wrong set for a frame. Baked = the Baked lights that reach the shape, nearest
  first, summed with their colours into one RGBA16F texture at the transport's resolution (`VolumetricData.LightsC`;
  `VolumetricLightTransport.shader` variant `VOL_BAKED`, 16 lights a dispatch, later pages add to the texture; build
  phase `Baked` after `Lights`). Any change of a baked light (place, range, colour, intensity, coming or going:
  `VolumeLightSlot.BakedColor` is in `LightsHash`) reworks its part: in place when the boxes fit the frame's budget
  (`TryUpdateLightsInPlace`: the lights are matched by their `Light`, in any order; a light that came adds the box it
  reaches, one that went the box it reached, each box baked again with the lights there are now; one box around all of
  them or one each, whichever is fewer voxels; `BakeRegion` bakes every light reaching a box), else as a build in the
  background. A change of the live set (a light's mode switched, a live light coming or going) is a build in the
  background. A build that only changes one kind keeps the other's textures (`KeepLive` / `KeepBaked`). The inspector's
  line (`Describe`) counts both and their textures. TestGame's lamps (`vollamps=N`) are Baked, `vollamplive=1` Live.
- Dynamic lights (`LightMode.Dynamic`, 2026-11-17, the user's ask: lights moving every frame with each bullet):
  worked out in the march (`VolumetricMarch.shader` variant `VOL_DYNAMIC_LIGHTS`), with nothing made beforehand, so they
  move, come and go every frame for nothing. `VolumetricObjectBase.GatherDynamicLights` (each draw, per cloud and camera):
  the Dynamic lights whose range reaches the shape, the nearest to the camera first, at most `MaxDynamicLights` 128
  (the rest left out, warned once); `VolumetricRuntime.SetDynamicLights` writes them into a std140 uniform buffer on
  binding 8 (`VolDynamicLights`: local position + range, radiance x volumetric strength + source radius, spot direction
  + cos outer, spot scale; orphaned per cloud). The pixel's ray first keeps up to 16 (`VOL_DYNAMIC_PER_RAY`, eight-bit
  indices packed in a uvec4) whose range sphere it crosses inside the shape and in front of the scene; every step that is
  not an empty block adds `VolDynamicStretch` for each of them, at the end of the step (after its own light: fewer
  registers live): the light it scatters along a stretch of the ray from where the last stretch ended (an empty block
  moves that to where the ray leaves it) to the end of the step's cell of the grid without the jitter (t - jitter dt ..
  + dt), so the stretches are the same every frame and nothing of it moves with the jitter. The scene light of the
  transport (falloff fade^2 / (d^2 + r^2) in world units, cone, e^-tau + glow e^-0.15 tau, tau from two samples at 1/4
  and 3/4 of the way at the level of their spacing; the transport takes five): 1 / u (u = b^2 + x^2 in units of the
  range) integrated exactly over the stretch (one arctangent for the angle the stretch spans), and fade^2, the cone, tau
  and the density (with the detail's erosion) at the stretch's centre of light (the 1 / u-weighted mean); the light
  through the cloud in front is the step's, raised back over the step with its density. Their light goes to the march
  target's third attachment (`FragDynamic`, RGBA16F, added the first time a cloud has dynamic lights) and the composite
  adds it after the temporal filter (`volDynamic`, unit 3, `volDynamicActive`), upsampled as the rest.
  Not in the transport (`GatherLightSlots` skips them) nor in the cloud's light in the GI (the media volume). The
  march's variants are 16 now (`MarchProgram(hq, lights, baked, dynamic)`), a preset's 8 made together. The inspector's
  line counts them ("N dynamic").
  - Ghosting (2026-11-17, the user: "tragiczny ghosting" behind New Frontier's PhotonBullet light, range 72, source
    radius 0.1, in the Flight storm, VolumetricObject at full resolution: even steps of ~28 units): the first version took
    one sample of the light a step, so a small light's peak was hit or missed by up to half a step (per-frame noise of
    hundreds of percent), the temporal filter's 3 x 3 clamp opened to that noise and kept the old glow for ~10 frames
    (HistoryWeight 0.9). Now nothing of a dynamic light goes through the history (no trail by construction), and the
    exact integral keeps it smooth without it: frame-to-frame change around the resting bullet 10.6 -> 1.1 mean, p99
    55 -> 6 (0..255). The exact integral is also brighter where steps are long against the light (the old per-step weight
    T (1 - e^-k dt) under-counts light at a point: ~0.85 of it in TestGame's lamp scene; Dynamic is now ~1.1x Live
    there, was 0.94x). Tried and dropped (in the
    march's comment): working each light out once after the march (two sides or six equal-angle segments), which either
    needed the light through the cloud kept along the ray (a profile of 8 knots: +0.1 ms on every ray of the cloud) or
    missed the clumps (two density samples a light: holes, a third of the light).
  - Noise (same day, the user's screenshots of dither and squares in lit clouds, "jeszcze gorzej"): a cheaper version took
    the density from the step's own sample (except for the stretch holding the peak) and let steps without cloud hand
    their stretch to the next: both move with the jitter, and with no temporal filter on this light that showed as dither
    and as the occupancy blocks' squares. Hence the grid without the jitter and the density at every stretch's centre of
    light. TestGame's lamp in the clumpy storm: frame-to-frame change 0.4 (0..255, temporal filter on).
  - Its cost (TestGame, 780M, 1280 x 720, the clouds' draw over no lights; the GPU shared with another process, so the
    absolute times vary run to run): the lamp +0.29 ms, 64 tracers +1.0 ms (the first version: +0.06 / +0.17 to +0.35).
    New Frontier's Flight with the bullet 15 units from the scene camera (its reach covers the view), an earlier
    version of the fix: 7.3-7.9 -> 7.9-8.1 ms. Tried for less, no gain or worse: the third target is free; reading the
    density only at the peak (cheaper, but the noise above); evaluating only steps with cloud (as cheap, twice the
    noise); stretches merged to two voxels (dearer: a second call site); a midpoint rule for far stretches; the fade's
    polynomial integral replaced by fade^2 at the centre of light (kept: simpler).
  - Verified (TestGame, night, the storm from inside): the same lamp (`vollight=3`) Live and Dynamic: the frames look the
    same, Dynamic 0.93-0.94 of Live's light (the two-sample tau). Tracers (`volbullets=N`: lights of range 6 crossing
    the storm at 60 u/s, `volbulletshadows=0` their Volumetric Shadows off): the clouds' draw (`Transparent.Volumetrics`,
    780M, 1280 x 720) 0.76 ms with none, +0.14 / +0.26 / +0.44 ms with 16 / 64 / 128; 20 lamps Dynamic 1.07 ms against
    0.90 Baked. CPU: +1.2 ms a frame for 64 moving lights, of which ~0.65 ms is `UpdateLightTransmittance` (each moved
    light's six-way cloud transmittance for surfaces, for the up to 32 lights that shine): bullets should have Volumetric
    Shadows off. The rest is per-light bookkeeping (light list, slots).
- The march's lights are compile-time variants (`VOL_LIGHTS`: the two live textures, `VOL_BAKED_LIGHTS`: the baked one;
  `VolumetricRuntime.MarchProgram(hq, lights, baked)`, a preset's four made together): a fetch switched off by a
  uniform in the loop still cost 0.14 ms of 1.45 on the 780M (the driver flattens the branch).
- `VolumetricRuntime.UpdateLightTransmittance` (each light's six-way transmittance through the clouds, on the CPU) is
  worked out again only when its key changes (the light's place and range, the clouds in reach: which, their
  `CloudVersion`, transform, glow, density; `Light.CloudTransmittanceKey`): it was 144 voxel samples per light and
  cloud every frame, 1.6 ms of the CPU for thirty lamps in a storm.
- Measured (780M, 1280 x 720, TestGame `volumetrics=1 volbig=1 gi=0 camera=0,17,2 look=0,14,42`: a storm of 11.6 M
  voxels marched at half resolution filling the view): no light lit 1.16 ms; the eight live channels lit + 0.06-0.11 ms
  (two fetches a step); the baked texture + 0.1-0.2 ms for any number of lights (9 / 30 / 60 lamps: 1.85 / 1.88 /
  1.86 ms against 1.77 with eight live), 13 MB there (16.5 MB for a 400 x 90 x 400 cloud). More live channels would
  have cost a texture of that size and about 0.05 ms per four lights, and 0.7 voxels of work per light and voxel on
  every rework. A baked light that changes costs its box: thirty lamps of range 9 pulsing every frame 2.1 ms in the
  `Volumetrics` pass, of range 3 0.7 ms; steady ones nothing, and the CPU went from 2.43 to 1.89 ms a frame with thirty
  lamps (the transmittance key). So baked lights suit lights that stay as they are; ones that flicker should be Live
  or the cloud's own. With the storm's own lights lit or dark and eight
  scene lights or fewer the frames are the commit before's bit for bit (TestGame `gi=0 volumetrics=1 volflash=0|2
  camera=0,17,2 look=0,14,42 dumpframe=400`: max 0 of 255).
- TestGame: `vollamps=N` steady scene lamps on rings in the storm (`vollamprange=`, default 9), `vollamppulse=1`
  their brightness changing every frame, `volflash=0|2` the storm's own lights dark / lit all the time.

Clouds in the GI:

- Switches: per object `ContributeGI` (on) and `GIContribution` (0..10, how much of its light the GI takes; 0 still
  hides); project `GlobalIlluminationSettings.VolumesInGI` (`VolumeGIMode` Off / Fast / Accurate, default Fast),
  `VolumeMediaSides` (on: a cloud as it looks from the reader's side, below), `VolumeMediaResolution` (64, 16..128)
  and `VolumeMediaReach` (8); a light's `AffectsGI` / `IndirectStrength` count for the cloud's sun and the live lights
  (`SetCloudLightUniforms(..., forGI)`, `VolumeLightSlot.IndirectStrength`; the baked lights' texture holds their sum:
  they count as seen).
- The media volume (`Volumetrics/VolumetricMedia.cs`, `Rendering/Passes/VolumetricMediaPass.cs`: Frame scope, after
  the shadow pass, one per renderer, published as `Lighting.Media`): a world-aligned cube of voxels, made again every
  frame. It covers the contributing clouds' boxes within `VolumeMediaReach` GI volumes around the GI volume's centre
  (clouds far larger than the GI volume count: New Frontier's storm is 4000 units, its GI volume 384); the voxel is
  that box's longest side over one less than the resolution, rounded up to a quarter of a power of two (a cloud that
  turns keeps its voxels; with all of the resolution the voxel more the cube needs doubled its side for one in ten
  sizes of cloud), the cube's side a power of two, the part in use in its middle (`MediaBinding.Used`, uniform
  `giMediaUsed`: the coarsest levels are centred on the clouds; with them in a corner the one voxel of the top level
  stood half the texture off), on the voxel grid (fixed in the world: nothing swims when a GI volume follows the
  camera).
  - `VolumetricMedia.shader` (one dispatch per cloud over the voxels its box covers, adding to the clouds before): the
    cloud's light as the march has it (sun with its orders and the scene's shadows, other directional lights, ambient,
    the GI it receives or the sky, emission, live and baked lights) at the phase's mean, the detail at its mean (the
    detail texture's coarsest level: thin clouds are much thinner drawn than their voxels say), times `Exposure` and
    `GIContribution`; a = how much of a path across the voxel the cloud covers (1 - e^-depth), rgb premultiplied.
    A second texture (`MediaSun`): of that light the directional lights' luminance (w) and that times the mean cosine
    of its scattering towards the light (xyz).
  - Levels, not a box filter (with box-filtered coverage a small thick cloud became a wide solid one in the coarse
    levels: thirteen times its light in wide cones). A level's voxel is the clouds in it as seen from outside, from
    each of the six sides: `FacePlus` / `FaceMinus` (RGBA16F, levels above the finest) hold the luminance seen from the
    + and - side of x, y, z (premultiplied by what is covered) and in a the coverage along x and along y; `Media` the
    mean light (rgb, its colour from the eight voxels below, scaled to the looks' mean) and the mean coverage of the
    three axes (a, so along z = 3 a - the other two); `MediaSun` from the eight below. The looks and coverages are the
    means of columns (`VolumetricMediaColumns.shader`): rows of finest voxels along each axis put together front to back
    from both ends (light from either end, coverage), a level's columns made from the level below's (two end to end)
    and as thin as two finest voxels, or a sixteenth of the level's voxel from where that is wider (the top levels'
    voxels would average thousands: 0.27 ms for the top level's one voxel). The first version put the eight voxels
    below one in front of the other: that takes the front voxel's coverage as spread evenly over its face, while a
    cloud's parts lie behind one another (an opaque ball covered 1.37 times its outline; a flat storm seen from its edge
    showed two thirds of every part through the one in front: its dark side 5 times too bright). Checked:
    `LEL_MEDIA_LOOKS=1` logs the six looks and three coverages from the finest voxels (CPU) and from the top level:
    exact with full columns; with the thin ones the storm's within 4-30 % (its darkest side 0.0082 for 0.0063, the
    mean 6 % over).
- Reading it (`Engine/GIMedia.glsl`): `GIMediaRead` (the level whose voxels are as large as the footprint, fractional;
  a path n voxels of that level long lets (1 - coverage)^n through, n at most 1, counting only the stretch's length
  within the part in use along the cone and, where that part is thinner than the voxel, a crossing of it as one: a
  coarse voxel is as large as all the clouds and its filter reaches a voxel further, so a stretch that ended above a
  flat storm took it in, and the next one again), the phase put back for the direction as a Henyey-Greenstein lobe of
  the stored mean cosine, once per cone at its first cloud; `GIMediaSegment` (a wide cone: the mean over its
  cross-section, and where that is thick a walk along its middle, front to back, halving its steps down to a voxel,
  whose light replaces the mean: a thick cloud shows its near side; a narrow cone: the walk alone); `GIMediaStride` (a
  stretch is 1.25 cone diameters, jittered 0.7-1.3 with the pass's cone jitter: equal stretches drew shells around
  every surface point); `GIMediaRange`; `GIMediaApply`.
  - Sides (the wide reads, from the second level on, `VolumeMediaSides`, uniform `giMediaSides`): the three looks the
    read faces and the three coverages blended by the squares of its direction's parts; their ratio is the clouds'
    light from there, the root of the coverages' squares so blended what they cover (an ellipsoid's outline: exact for
    one and a ball, a box shows up to 1.4 times more between its axes). Two more fetches a wide read.
  - A footprint larger than the whole volume reads the volume as one, as the cone sees it from its start: the share of
    the cone's solid angle the volume's face takes (face^2 / distance^2 / (2 pi (1 - cos half angle)) / 1.03), whole
    within 0.7 of the cone's angle from its axis and down to nothing at 1.3, seen from the cone's start towards the
    volume's middle (which side shows), and along the cone the share of the volume's length the stretch covers. The
    planar share it replaced (the cone's cross-section where it is read, fading over the footprint) took a 30 degree
    cone's angle as small (a flat storm read from up to 90 degrees off the axis) and the fast gather's 60 degree cone at
    a third of a ball's light; the fade along the axis took a small cloud in at 0.65 (stretches are longer than it).
- Voxel cone tracing: Accurate = the resolve's `GI_MEDIA` variant (`GIResolvePass`, three more programs, started ahead
  while the scene has volumetric objects: `Lighting.MediaAlongCones` / `MediaAlongConesExpected`): `ConeMedia` reads the
  next stretch ahead of the cone's samples, `ConeEscape` goes on through the clouds beyond the GI volume before the sky.
  Compiled in, because the reads switched off by a uniform cost an eighth of the resolve. Fast, and always the volume's
  bounces (`VoxelInject.shader`, `VoxelBounceCells.shader`) = `ApplyCloudsToGather` / `ApplyCloudsToCone`: one cone of
  sixty degrees either side of the normal (and one along the reflection), counted where the gather's own cones got out
  past the surfaces, in place of the sky there. Materials that trace themselves (transparent ones, effects, the
  cameras of a stack other than its lighting camera) take the clouds in the same way (`ApplyMediaToIndirect` in
  `Engine/VolumeLighting.glsl`). Reading the clouds along the bounces' cones cost 0.8 ms on New Frontier's Flight.
- Lumen: the screen probes' rays (`ProbeTrace.shader`: `TraceSurfaces` + `GIMediaApply`) and the radiosity rays
  (`CardRadiosityProbes.shader`) put the clouds in front of what they reach (`SampleRadianceCache` has an overload
  that returns how far that is). The radiance cache itself holds no clouds: the clouds' own GI reads its SH, and their
  light would come back to them. For the same reason `VolumetricData.UpdateGI` switches the media off for its cones.
- Texture units 23 to 26 (`Lighting.MediaTextureUnit`, `MediaSunTextureUnit`, `MediaFacePlusTextureUnit`,
  `MediaFaceMinusTextureUnit`; `Lighting.SetMediaUniforms`); the materials' further textures start at 27 (13 a material
  on 32-unit GPUs); a context with fewer than 27 units gets no media volume.
- Known answers (TestGame `volumetrics=1 night=1 linear=x voltest=N camera=0,7,-9 look=0,0,0`,
  `VolumetricTestScene.BuildLightTest`: a black, opaque cloud that gives off 1 over a grey plate of 0.5; `linear=x` = no
  tonemapping, exposure x; the plate's light in pixels 600..680 x 300..360 over what it should be; scratchpad
  `vol/known.ps1` of session 72b68768):
  1 a ceiling 240 x 6 x 240 (plate 0.5): voxel cone tracing 0.58 Accurate / 0.50 Fast, Lumen 1.13;
  2 a ball 6 across 10 above (0.045 under it): voxel cone tracing 0.82 / 0.70, Lumen 2.81; the same ball as an emissive
  mesh (4) 0.67, so cloud and mesh agree within the method's own error (Lumen over-reads small bright things: 1.9 for
  the mesh);
  3 the ball at 20: 0.99 (voxel cone tracing Accurate), 2.58 (Lumen).
  Before the columns and the solid-angle share: 0.48 / 0.31 / 1.17, 1.07 / 0.71 / 3.0, 1.25 / 3.0.
- A cone's read against the truth (`mediaview=1`: the volume itself, 2: as a cone reads it, `mediaaperture=x`, `mediafaces=0`
  without the sides; `VolumetricMediaDebugPass`; scratchpad `vol/conecheck.ps1`: the drawn picture's light over the
  sky integrated over the cone's solid angle through the frame's middle, pixels weighted by cos^3 of their angle,
  TestGame's camera has a 75 degree vertical field of view) for the storm alone (`volflash=2 night=1 linear=2.5
  volstormonly=1 look=0,10,42`, lit from inside near its top), a 0.577 cone: from its dark side (`camera=0,40,150`)
  0.72 with the sides, 2.07 without; from its lit side (`camera=0,40,-70`) 0.71 / 0.91; from above (`camera=0,130,41`)
  1.16 / 0.53. Without the sides the dark side read brighter than the lit one (it is half as bright). From above,
  narrower cones read less (0.71 at 0.1, 0.58 at 0.3: the coarse levels). A glowing ball (`voltest=2 night=1
  linear=0.8 camera=0,10,-25 look=0,10,0`): a Lumen ray (0.18) 0.90, a 0.577 cone 0.87.
- What it does not do: the coarse levels under-read a cloud as narrow cones see it (0.6-0.7, above), and an opaque layer
  thinner than the cone is wide (the ceiling). The sides blend by the squares of the direction's parts: seen at an
  angle, a flat cloud's top counts less than the share of it a camera sees (from 15 degrees above its edge 0.07 of the
  weight, where a box's faces would give it 0.22; the dark and the lit side still read alike, 0.71-0.72). Voxel cone tracing
  and Lumen differ by up to three times on small bright clouds. The fast gather has a cloud's light from all of the half
  space at once.
- Costs (780M, measured while another process used about half of the GPU, so high): the volume 0.2 ms (kernel) + 0.35-0.40
  ms (levels) a frame in TestGame (three clouds; uncontended the levels took 0.2), 0.08-0.14 + 0.31-0.45 ms on Flight
  (one); 9.7 MB at 64 (four RGBA16F textures and the columns), 128 about 2.5 ms and 80 MB. Resolve, TestGame
  1280 x 720 at half resolution (`camera=0,1.6,6 look=0,1.6,20` in the fog / `camera=0,40,150 look=0,10,42` afar): 1.89 ->
  2.04 Fast / 3.43 Accurate, 0.17 -> 0.17 / 0.21; the sides cost nothing measurable. Without contributing clouds
  nothing: the frames of lumen / vct / vct trace=voxel / gi=0 / materials=1 and the storm without GI are the build's
  before the media volume (max 1-2 of 255, `dumpframe=400`; the storm with `gi=0` bit for bit), and the volumetric
  scene's with `volgiout=0` within its run-to-run difference when both are paced by the display (`vsync=1`: the fog's
  detail drifts with the clock, so unpaced builds of different speed differ by 59 of 255).
- `LEL_PASS_STATS=1`: every renderer logs its passes' GPU times every 120th frame (`[PassStats]`), in the editor's
  views and in players (not in batch screenshots: their frames are drawn back to back and the queries are not in yet).
- Verified besides: the three trace modes (Fast and Accurate) and Lumen without shader errors; New Frontier's Flight in
  the batch editor (the storm takes 8 + 13 lights, three views with and without the storm in the GI: +1-3 % on the
  station, no artefacts: that storm is dark, albedo 0.1, and its flashes light the cloud at 3 %) and in the editor
  (`LEL_PASS_STATS`, no errors), its 510 tests, and a batch build (17 material variants, 112 stage sources through glslang).
- TestGame: `volstormonly=1` (of the clouds only the storm lights the GI: one thick cloud without the others' light),
  `mediafaces=0` (`VolumeMediaSides` off).
