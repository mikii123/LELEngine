## The Vulkan device's ordering, caches and speed (2026-11-23, branch `port-vkperf`)

- The ask: a performance pass of the Vulkan device, at least as fast as OpenGL on every TestGame scene (GPU and CPU),
  no picture changed. Before it images lived in `GENERAL` and a full barrier (all commands, all memory) stood at each
  change between passes, dispatches and transfers; descriptor sets were cached for one submission.
- Ordering by use (`Graphics/Vulkan/VulkanSync.cs`; the device's, command list's, resources' and programs' partial
  `*Sync.cs` files): a `SyncState` per buffer and per subresource of an image (level x layer; one for the texture
  while all are alike) holds its layout, the stages and accesses of its last write, the stages that read it since and
  those the write is visible to. Every command notes its uses (a pass's attachments; what the program's descriptor set
  binds, by the program's stages: sampled textures, images, uniform and storage blocks, traced acceleration
  structures; vertex, index and indirect buffers; the sources and destinations of copies, blits, clears, uploads and
  mip generation; build inputs, scratch and instances), and `Sync.Apply` records only what a use has to wait for, as
  one `vkCmdPipelineBarrier2` before the command: image barriers where a layout changes, one memory barrier for the
  rest, with the stages and accesses of both sides. Layouts: attachments `ATTACHMENT_OPTIMAL`, sampled
  `READ_ONLY_OPTIMAL`, transfers `TRANSFER_SRC` / `DST`, textures shaders write as images `GENERAL` for every use; a
  use that overwrites a subresource whole (a pass that clears it or does not load it, an upload of a whole level)
  leaves its contents behind (`UNDEFINED`). A program's next draw skips the look when no state changed since its last
  (`SyncEpoch`), and a read another command ordered in the same epoch is not looked at again
  (`notes/device/vulkan-cpu-path.md`). AMD's GPUs fetch vertices in the vertex shader: vertex and index reads count the pre-rasterization
  stages too (with the input stages alone the driver let a buffer be rewritten under a draw that had not read it yet).
- Independent dispatches (2026-12-10): `CommandList.BeginIndependentDispatches` / `EndIndependentDispatches` wrap
  dispatches that do not depend on each other (none reads what another writes; two write different parts of a buffer,
  or atomics). Ordered by use, each would wait for the one before whenever both write one buffer (a write after a
  write): the particle systems' kernels all write the shared counter pool, so every dispatch of a phase was serialised.
  Inside the group a buffer use that an earlier dispatch of the group covers (no more stages, a write only if it wrote)
  is only marked used (`IndependentCovers`; the group's uses joined in `NoteIndependent`, started again if the group
  goes on in the other queue); other uses order as before, so the group waits for what came before its first dispatch
  and what comes after waits for all of it. OpenGL: no `glMemoryBarrier` between the group's dispatches (the first one
  flushes what is pending). Used by the particle simulation's phases (`notes/effects/vfx-particles.md`).
- Passes (dynamic rendering): rendering begins with the pass's first draw or clear, after that draw's barriers; a
  draw that needs a barrier on a resource the stream has used in the submission ends the rendering and begins it
  again keeping the attachments; a barrier on one it has not used goes ahead of the stream into the setup command
  buffer and the pass goes on. Clears of whole attachments are load operations (also `ClearTexture` of a texture that
  can be an attachment). A pass whose draws sample its depth attachment renders it read-only while they do
  (`READ_ONLY_OPTIMAL`, no depth writes whatever the render state says, store op none).
  A pass that draws into level k > 0 of a texture its draws sample gives their samplers a view of levels 0..k-1
  (downsampling chains; a pass that read levels under the one it draws into would see them clamped: the engine has
  none); one that draws into level 0 of a texture it samples (a feedback loop OpenGL tolerates) takes that texture
  into `GENERAL` for good (`VulkanTexture.EnterGeneralMode`). A readback of a resource the submission being
  recorded has not used is copied in a command buffer sent alone (`SubmitAsideAndWait`): the CPU waits for what was
  sent, not for the frame being recorded. The swapchain image's acquire is waited for at the transfer stage of the
  blit into it.
- Caches: descriptor sets are kept over submissions by what they bind (`VulkanDeviceCaches.cs`; up to 16 pools, then
  the cache starts again); the sets that name a destroyed buffer, view, acceleration structure or set layout are
  forgotten (VMA hands a freed handle to the next object). A dynamic buffer rewritten while the GPU uses it moves to
  another storage; small ones (up to 64 KB) keep 16 spare storages (others 4), so they cycle through the same handles
  and the sets that name them stay cached. A program's loose uniforms are copied into frame memory only when a value
  changed. The `VkPipelineCache` is kept on disk (`VulkanPipelineCache.cs`:
  `pipelines.vkcache` in `ProgramBinaryCache.DriverFolder`, read with the first pipeline, written a second after
  pipelines stop coming and when a window's context goes).
- Timestamps (`VulkanDeviceTimestamps.cs`): AMD's driver spends 1-2 us in a host reset or a read of one query (per
  query, also when one call reads a whole pool), and the GPU profiler writes and reads dozens a frame. Queries given
  back are reset together when the free ones run out (a call per run of neighbours), and the GPU copies a submission's
  values into mapped memory at its end (`vkCmdCopyQueryPoolResults`), where a stamp reads its value once the
  submission has finished: a stamp written and read ~1.0 / 1.7 us -> 0.3 / 0.15 us (OpenGL 0.3 / 0.3).
- `TextureUsage.SliceImages`: an image made with `VK_IMAGE_CREATE_2D_VIEW_COMPATIBLE_BIT_EXT` is laid out slice by
  slice on AMD and samples ~2x slower (the GI's 3D textures). Only a 3D texture whose slices are bound as 2D images
  (`SetImage` with a layer) asks for it; both devices throw when a slice of one made without it is bound.
- `LEL_VULKAN_STATS=1` prints once a second the barriers, renderings ended in a pass, descriptor sets written and
  descriptor cache restarts per frame. TestGame's scenes: 21-81 barriers a frame (vct 195), 0-4 renderings ended for
  a barrier, 0-0.9 sets written, no cache restart.
- Verified (scratchpad tools of session 2a1d1c21: `vktest-final`, the device tests with the ray query ones and new
  ones for this: a texture through passes, samplers, copies, blits and clears; depth sampled while a pass tests
  against it; clears as load operations; uploads into an attachment of the open pass; dispatches writing what draws
  read; transfer chains with readbacks; layers and 3D slices; a slice bound without `SliceImages` refused): 573
  results, 567 equal to OpenGL's, 6 known, none different, no message of the validation layer with synchronization
  validation, also with `LEL_VULKAN_DISABLE=rayqueries`. TestGame's 18 scenes on Vulkan with `hwrt=1` and `hwrt=0`
  against the frames before (max 0-6 of 255, `vfx` not deterministic) without validation messages, synchronization
  validation on the GI and ray tracing scenes; OpenGL's check 0 different.
- Speed (780M, TestGame 1280 x 720, Debug builds, 600 frames hidden with a fixed step, the median of three
  interleaved rounds; `scratchpad/vkperf.ps1`): Vulkan's GPU time a frame before -> after (`hwrt=1`): lumen 7.78 ->
  6.89 ms, vct 14.90 -> 11.05, gi0 2.53 -> 1.96, materials 7.84 -> 7.08, outdoor 4.51 -> 3.79, nogpudriven 8.20 ->
  7.25, ssaa 4.26 -> 3.63, vfx 3.68 -> 3.05, impostors 4.11 -> 3.35, nav 1.18 -> 0.84 (OpenGL: 6.60, 9.16, 1.22,
  6.51, 3.51, 6.60, 1.81, 2.80, 3.16, 0.37); with `hwrt=0` lumen 8.74 -> 7.18, vct 15.09 -> 10.75. The device's
  pieces (`vktest bench`): a 2048² shadow map with 1024 quads 0.64 -> 0.14 ms (OpenGL 0.11), 100 dependent dispatches
  0.23 -> 0.17 (0.21), 20 small passes 0.076 -> 0.042 (0.015). The render thread: 0.04-0.17 ms less a frame with the
  timestamps' change, 0-0.17 ms over OpenGL's after it.
- Still slower than OpenGL on the GPU in every scene (0.2-0.6 ms in the GI scenes with ray tracing, up to 1.8 ms with
  super sampling). Most of it: this driver (AMD 2.0.353, 780M) never compresses or fast-clears colour attachments (a
  1280 x 720 RGBA8 clear 0.041 ms against OpenGL's 0.001, draws into it ~40 % slower), whatever the layouts, with
  only the attachment usage, in memory of its own, on a device made without any optional feature (scratch
  experiments); depth is compressed and fast-cleared. So GeometryPrepass (two RGBA16F targets cleared and drawn)
  took 0.45-0.60 ms against OpenGL's 0.08-0.10 (1.16 against 0.18 with super sampling), PostProcess about twice
  OpenGL's, Shadows +0.3 ms (its RGBA32F transmittance target cleared each frame); both clears are gone since
  (`notes/device/vulkan-queues-submissions.md`). VCT's bounces 1.53 against 1.14
  ms (cone tracing through 3D textures: the shaders as compiled for Vulkan or the textures' tiling, not looked into).
  The bench's CPU per draw: the same draw again 98 -> 161 ns (OpenGL 83), materials 263 -> 376 (353; the ordering's
  bookkeeping when the textures change), a uniform per draw 266 -> 124 (112).
