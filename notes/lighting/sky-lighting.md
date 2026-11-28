## GI sky lighting (2026-10-22)

- The GI never samples the skybox texture itself: `SkyEnvironment.LightingCubemap` resamples it into its own
  cubemap (`FaceSize` 128, RGBA16F, box filter of taps x taps per texel in `Engine/SkyLighting.shader`, full mip
  chain), rebuilt when the source changes. Escaped cones read the mip of their aperture (`SkyRadiance(dir, aperture)`
  in `Sky.glsl`: lod = log2(4 * aperture * faceSize / pi)), rays the diffuse level (`giSkyboxLod`). Before, every cone
  read a fixed level of the skybox as imported: a skybox without mips put a sharp sky into rough reflections.
