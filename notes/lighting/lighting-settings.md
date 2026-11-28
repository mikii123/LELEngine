## Project Settings > Lighting: laid out by what each setting belongs to (2026-11-24)

- The user's ask: the lighting settings were a mess of categories; a feature's settings go when it is off; voxel cone
  tracing's settings fixed whole; Hardware Ray Tracing, which changes VCT, in VCT's category; foldouts; settings that
  change nothing fixed. Older notes that name "Project Settings > Lighting > Ray Tracing" or "Level of Detail" mean
  the places below now.
- Layout (`ProjectSettingsWindow.DrawLighting` and its `DrawShadows` / `DrawVoxelConeTracing` / `DrawLumen`, each field
  drawn by name through `FieldDrawer`, foldouts open at first; the settings classes have no [Header]s any more):
  GI Method; Shadows (Enabled; Shadow Maps: size, biases, cascades with their split bar right below, shadowed lights,
  the further lights' map and cascades only with more than one; Ray Traced, only with a Vulkan project: local lights
  (their count while on), directional (On Discrete GPUs while Directional Light Shadows is off), Skip Unneeded Shadow
  Maps while a directional light may be traced, Transparent and Soft Shadows while anything is, Soft Shadow Rays while
  soft); then the method's section only. Voxel Cone Tracing: Volume (Resolution 32-256 and the grid shadow map's size
  as drop-downs, the update intervals, Soft Voxel Shadows), [Cones since the same day, the user: "to not use SDFs I
  must set tracing to SDF?"; then "more technical, not like part of a sentence": two choices, `ConeVisibility` /
  `ExactSurfacesSource`: Cone Occlusion = Voxel / Hybrid / Exact (the field `TraceMode` VoxelCones / SdfDetail /
  SdfCones, names kept for the documents), then Geometry Source = Hardware Ray Tracing / Global SDF
  (`HardwareRayTracing`; OpenGL: a line saying Global SDF), the field's foldout "Global SDF"], Voxelization (coverage's settings only with it), Mips
  (Anisotropic Mip Levels only for anisotropic mips), Bounces (Bounce Cells only with bounces, Bounce Cone Layout only
  without cells), Cones (Trace Mode, SDF Detail's distance only for it; for the SDF modes Hardware Ray Tracing with
  VCT's own description, then Cone Rays (SDF Cones) and Material Cone Rays while on, or a Distance Field foldout while
  off: resolution, band, Max Steps only for SDF Detail, the one VCT mode that sphere traces), Screen-Space Resolve (its
  scale, filter and the jitter cell only with it), Volumetric Objects (the media volume's settings only while they are
  in the GI; Accurate only with the resolve, else on / off). Lumen: Ray Tracing (Hardware Ray Tracing; Reflections and
  their roughness, Surface Cache Shadows while on), Distance Field while off (with Dynamic Update Interval: Lumen's only
  use of it), Surface Cache, Screen Probes, Probe History, Radiance Cache (the fallbacks of the history counts only at
  0, their details only while on), Volumetric Objects (on / off: Lumen takes Fast and Accurate the same). With
  Hardware Ray Tracing on, the distance field's settings are hidden (GPUs without ray queries still trace a field with
  them: a line under the switch says so). Level of Detail moved to the Graphics tab.
- Fixed settings: `DistanceFieldEnabled` removed (off it turned VCT's SDF modes into voxel cones, which Trace Mode
  says, and left Lumen without rays); `RadiosityRays`, `ProbeFilterRadius`, `ProbeChangeThreshold` removed (read by
  nothing); `SdfObjectIdLookup` out of the project settings into a static measurement switch like `ConeHitPlane`
  (`Lighting.SdfObjectIdLookup`, on: the normal path, Lumen's one-fetch object lookup; off tests every object; TestGame
  `objectids=0`). Choices that were numbers of which only
  two values differed: `BounceCones` (int: 6 or more six cones, else one) -> `BounceConeLayout` (`VoxelBounceCones` Six /
  OneWide), `InjectShadowTaps` (int: 4 or more four taps, else one) -> `SoftVoxelShadows`, `CoverageSplatWidth` (int:
  3 or more quadratic) -> `CoverageSplat` (`VoxelCoverageSplat` Linear / Quadratic): new names, so an old document's
  number is ignored and the default (what 8, 4 and 2 did) applies; TestGame keeps `bouncecones`, `shadowtaps`, `splat`.
  Ranges where the code has them (Resolve Filter Passes 0-4: a fifth pass banded shadows; intervals 1-8; Bounce
  Iterations 0-4; Coverage Occupancy Scale 1-2; Anisotropic Mip Levels 1-16; SDF band 2-16, steps 8-128) and tooltips
  on every VCT and shadow setting. Traced local shadows now go off with Shadows > Enabled (they ignored it).
- Tooltips (the user's ask, same day): a control drawn by hand after `FieldDrawer.Label` shows its tooltip on the label,
  as the fields do (`FieldDrawer.LabelHovered` / `LabelTooltip`; the window's `Tooltip` helper goes through it), never on
  the control. Every tooltip of the editor goes through `EditorGui.SetTooltip` (text unformatted, wrapped at
  `EditorGui.TooltipWidthEm` = 36 font heights): ImGui's own `SetTooltip` never wraps, so a long one ran across the
  screen. No `ImGui.SetTooltip` is left in the editor; new code uses `EditorGui.SetTooltip`.
- A project's ProjectSettings.asset keeps the removed keys until a setting changes and the editor writes it (the reader
  skips keys no field has). Verified: the solution builds; the window laid out in batch editors (the game project in
  VCT without ray tracing, untouched; a scratch copy in Lumen and in VCT with Hardware Ray Tracing, Anisotropic mips, no
  bounce cells); TestGame `gi=vct` renders at the same GPU time (16.0 ms). Not checked: the GUI editor by hand.
