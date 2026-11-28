## New textures start zero on Vulkan (2026-11-24)

- The user's report: switching the GI from Lumen to VCT, or VCT's resolution, in the editor lit the scene in random
  colours (glowing magenta, orange, green surfaces) until the editor restarted. A new Vulkan image holds whatever its
  memory held; OpenGL's drivers give new textures zeroed, and the engine's passes were written on OpenGL: VCT clears
  only its radiance's first level and the regions with geometry, so its geometry volumes (albedo, normal, emission,
  block flags), mips, SH gradients and bounce cells kept the freed memory of Lumen's caches or the volumes before. A
  fresh process gets zeroed pages from the system: hence fine until something was freed.
- `VulkanTexture.ZeroAtCreation` (called by `VulkanDevice.CreateTexture`): a colour texture the GPU writes (Storage or
  Attachment usage, not block compressed) is cleared to zero, every level and layer, ahead of the stream (the setup
  command buffer, as an upload). Textures of assets get their texels by upload; the frame graph's transient textures
  stay undefined by design. `LEL_VULKAN_DISABLE=zerotextures` leaves them as they come (to compare).
- Verified in a batch editor on a scratch copy of the game's project settings (a cube, a sphere, a point light; CLI
  `exec` of a scratch editor script switching the method, then the resolution): without the clear the switch to VCT
  showed a magenta block and coloured glows on the empty floor; with it the three views (Lumen, VCT, VCT at 128) are
  clean.
