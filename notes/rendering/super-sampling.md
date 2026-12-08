## Super sampling anti-aliasing (2026-11-17)

- The user's ask: SSAA, optimal, with settings, designed around NVIDIA's DSR / DLDSR factors (my reading of "their
  hardware supersampling with its multipliers": DSR is a driver feature with no API for a game, DLAA / DLSS have no
  OpenGL SDK). `SuperSamplingSettings` (`Rendering/SuperSampling.cs`, in `GraphicsSettings.SuperSampling`, Project
  Settings > Graphics > Anti-aliasing; `QualitySettings.superSampling` / `superSamplingFilter` /
  `superSamplingSmoothness` / `superSamplingFactors` at run time): `Factor` = the pixel count against the window's, DSR's
  list (1, 1.20, 1.50, 1.78, 2.00, 2.25, 3.00, 4.00; 1.78 taken as 16/9 = 4/3 per axis), `Filter` Gaussian (DSR's,
  `Smoothness` 0..1, default 0.33 as DSR's 33 %: sigma = 0.25 + 0.5 x smoothness window pixels) / Area (exact footprint
  average) / Lanczos (Lanczos-2, the crisp DLDSR-like look). The combo labels say what a factor makes of 1080p.
- `Renderer`: `Width` / `Height` stay the output's (what `Resize` sets: hosts, dumps, `BindOutput`, the camera's
  aspect); `RenderWidth` / `RenderHeight` are the scene's (`SceneTarget`, every pass's `Resize`, `RenderContext.Width`),
  times `SuperSamplingScale` per axis. `RenderFrame` calls `ResizeScene(false)`, so a changed factor applies on the next
  frame. `RenderSettings.SuperSampling` (a reference, null = off) is set by the hosts every frame: `GameHost` (player,
  TestGame) and the editor's Game view (also its captures) from the project; the Scene view and cameras' texture
  renderers never super sample. `RenderContext.OutputWidth/Height` (the UI draws there) and `SuperSampling` (the scale).
- Resolve (`PostProcessPass`, `Engine/SuperSampling.shader`): separable, across then down; across reads the HDR scene,
  applies exposure and the tonemap per sample and writes linear display values (RGBA16F, window width x scene height),
  down filters those, encodes sRGB and dithers at the window's pixels. Filtering after the tonemap bounds every sample,
  so edges against bright light are anti-aliased (an HDR average lets one hot sample light the pixel); no full-size
  tonemapped copy is written. The UI draws after it at the window's size.
- Optimal: soft light keeps the window's density, so its cost does not grow. Lumen's screen probes: spacing x scale
  (a multiple of 4 for the adaptive halves / quarters) and resolve scale / scale; the VCT screen-space resolve: resolve
  scale / scale; clouds march at the whole number of scene pixels nearest to resolution x scale on a log scale
  (`VolumetricRuntime.MarchScale`: 1.33 -> 1, 1.5 -> 2, Half at 1.33 -> 3; the view targets are kept per scale up to 8).
  Shadows, voxels, distance fields and the surface cache never depended on the screen.
- Saved with the project settings and shipped as a build's defaults (2026-11-19, the user's report: "the super sampling
  settings are not saved in the project settings"). The Graphics tab's Super Sampling and Filter combos changed the value
  before `InspectorContext.Track(true)` took the edit's "before" state, so the edit showed no difference: no undo step,
  no save (`EditTracker.Commit`), the value lived in memory until the editor closed (the Build button's
  `SaveProjectSettings` wrote it by chance; CI builds read the file). Now `BeginEdit` / change / `EndEdit`. The player
  starts with the build's settings; `ssaa=` / `ssaafilter=` / `ssaasmooth=` on its command line override them
  (`Program.ApplySuperSampling`, run by `GameLoader.SettingsLoaded` right after the settings are read, before the
  renderer's targets are made; Player.log `[Player] Super sampling 2.25x Lanczos (command line)`), and the game changes
  them at run time (`QualitySettings`). Verified on a scratch project: GUI editor + CLI `click combo:Super Sampling`,
  the item, `combo:Filter` / `item:Filter/Lanczos`: the file written at once, two undos and two redos written too; batch
  `-build`, the player without arguments (2.25x Lanczos from the build), `ssaa=4 ssaafilter=area`, `ssaa=1`,
  `ssaafilter=gaussian ssaasmooth=0.5`, invalid values (ignored). Not saved anywhere by the engine: a player's own
  choice between runs is the game's to keep (its options file).
- A camera's texture (2026-12-08): `Camera.targetSuperSampling` (a `SuperSamplingSettings`, null = none) makes the
  camera's texture renderer render its scene at the factor times the texture's pixels and filter it down into the
  texture as the window's is (`RenderTargetCameras` hands it to the renderer's settings; `ResizeScene` no longer leaves
  texture renderers out; their scale changes are not logged). The window's super sampling never reaches a texture. With
  `PreserveAlpha` (every camera texture) the resolve keeps the alpha: the across pass writes colour x alpha and alpha
  (premultiplied, RGBA16F), the down pass filters both and divides back before the sRGB transfer (`ssKeepAlpha`), so an
  edge against a transparent clear colour has no dark fringe over the UI; Lanczos' lobes are clamped (alpha 0..1, colour
  0..1 after the division). Without it the numbers are the old ones (alpha 1). Meant for a texture sized to where the
  UI shows it: the window's sharpness, anti-aliased edges. Measured on a game's ship preview (780M, the texture renderer's passes
  summed): 527 x 259 at 1x 0.78 ms, 1.78x 1.18, 2.25x 1.34; 855 x 371 at 1x 1.19, 1.78x 2.00, 2.25x
  2.29-2.36 (the resolve 0.20 / 0.40 / 0.47 ms of it at 1.78x and 2.25x).
- TestGame `ssaa=2.25 ssaafilter=gaussian|area|lanczos ssaasmooth=0.33`. Measured once (780M, 1280 x 720 window,
  default room, Lumen; pass times in ms, off / 2.25x Gaussian / 4x Area): GeometryPrepass 0.16 / 0.23 / 0.33, Opaque
  0.59 / 1.31 / 1.70, Transparent 1.12 / 1.62 / 1.96, PostProcess 0.09 / 0.36 / 0.36, ProbeGather.trace 3.1 / 2.4 /
  2.0 (no growth); the log's `[Renderer] Super sampling 2.25x: the scene at 1920x1080 for 1280x720`; the box's diagonal
  edge staircased off, smooth at 4x. Editor: the Graphics tab draws the section (New Frontier, settings untouched).
  Not checked: Lanczos and Smoothness by eye, a player build, GI quality at the larger probe spacing.
