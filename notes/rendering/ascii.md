## ASCII rendering: `AsciiRenderer` on a camera (2027-01-02)

- The user's ask: how hard would it be to have the engine draw the 3D picture as ASCII, and do it; then: an optional
  post-process added as a component on the camera. How hard: one place to change. The HDR scene becomes the output only
  in `PostProcessPass`, so nothing about lighting, materials, GI, transparency or the camera stack knows of it.
- `AsciiRenderer` (`LELEngine/Rendering/Ascii`): a component on the base camera of the screen (or a camera with a
  `targetTexture`). `Renderer.RenderStack` looks it up once a frame (`AsciiRenderer.Of`, one `GetComponent`) into
  `RenderContext.Ascii`; `PostProcessPass` then runs `AsciiResolve` in place of the tonemap and the super sampling's
  filter. Absent or disabled: the old path, no pass, texture or program made. The Scene view has its own camera, so it
  stays a normal picture. The UI draws after it at the output's resolution.
- Two passes of `Engine/Ascii.shader`:
  1. `ASCII_CELLS`, a texel per cell (a frame texture, RGBA16F: colour, the character's row): the tonemapped scene's
     brightness in 3 x 4 regions of the cell, 1..4 bilinear samples along each axis of a region (`asciiTaps`, by the
     region's size in scene pixels, so super sampling makes the picking finer and leaves the characters' size). The
     character whose regions are nearest (plus its mean, weighing as much as all regions) wins: all characters are
     compared, 95 by default. `Contrast` pushes a cell's dark regions down against its brightest, so an edge shows.
     `Matching` Brightness compares the means alone (the old ramp look).
  2. the output: the character's coverage from the atlas by `texelFetch`, ink over background, blended in linear light.
- `AsciiGlyphs`: the atlas (R8) has every character drawn at the cell's own size (`FontAsset.RenderCell`: a distance
  field at 4 x 4 subpixels averaged; the UI's shared 48 px field would blur at these sizes), the table (RGBA32F) their
  regions, each divided by the most any character covers there (at least a quarter of the largest region, so places no
  character reaches are not blown up). Made again when font, characters, cell height or glyph scale change. The cell's
  width is the font's widest advance. Font empty: Consolas, else another monospaced system font
  (`AsciiRenderer.DefaultFont`): a build on another system may look different, a font asset in the project does not.
- Brightness is compared sRGB encoded (matched in linear light nearly everything below white was blank). Colour: the
  mean weighted by luminance (the character stands for the bright part). `Scene` draws the hue at full strength times
  `ColorBrightness` of the cell's brightness, as the coverage carries it already; `Terminal` the nearest of 15 of the 16
  colours (no black) with half of the grey taken out first and every channel weighted the same: weighted by luminance a
  light blue, and without the grey taken out a pale green, came out grey.
- `Outlines`: depth and normals at every sample. Depth: the second difference of device depth (linear along the screen
  on a plane, so zero at any slant) over 1 - depth; only the near side counts. Normals (from the prepass; none for a
  camera's texture): creases. The band is a region wide (half a region fell between the samples: dashed lines). The
  character is picked by the line's direction (second moments of the samples against the characters' own), not by where
  it crosses the cell: compared by regions, a straight upright edge drew as a mix of | / \.
- Nothing temporal: a cell depends on this frame only, so characters change as things move past a threshold.
- `CaptureText(Action<string>)`: the next frame as lines of text, read back from the cells (waits for the GPU).
- Measured (780M, 1280 x 720, a small scene, GPU ms of `PostProcess`, one run each): 0.61 on Vulkan, 0.32 on OpenGL,
  1.12 on Vulkan at 2.25x super sampling; cells of 12 pixels, no outlines. Without the component (TestGame, 2 runs before and 2 after):
  0.15 both, pictures within the runs' own noise (max 4 of 255).
- Checked: editor batch captures (every character set, matching and colour mode, outlines, the inspector), hotkeys and
  text in play mode, a built game on both APIs. Vulkan against OpenGL on one still view: 6 % of the cells have another
  character, all along lines where the brightness crosses from one character to the next (the GI differs slightly).
- A camera stack (checked with one overlay, also as the lighting camera): the whole stack's picture is drawn with
  characters, the component being the base camera's. Outlines read the depth as the last camera left it: after an
  overlay that clears the depth only that overlay's objects are outlined.
- Not checked: a camera's `targetTexture`, a project's own font asset, other GPUs. The two programs compile at the first frame that needs them (not in `ViewPreparation` or the
  build's variant list), so switching it on in play may hitch once.
