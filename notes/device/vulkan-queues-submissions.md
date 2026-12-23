## The Vulkan device's queues, submissions and clears (2026-11-24, branch `vk-submit`)

- The ask: lower-level control over how work reaches the GPU and the savings Vulkan allows over OpenGL: an
  asynchronous compute queue beside the graphics queue, submissions split where they help, frames in flight, memory
  aliasing of transient targets, fewer full-target clears (this driver writes every texel of a colour clear: above),
  measured per scene, per pass and per queue.
- API (`LELEngine/Graphics`): `CommandList.BeginAsyncCompute()` / `EndAsyncCompute()` / `InAsyncCompute`,
  `DeviceCapabilities.AsyncCompute`. Between the two, dispatches, buffer and texture copies, colour texture clears,
  uploads, acceleration structure builds and timestamps go to the GPU's compute queue; render passes, draws, blits, mip
  generation and whatever uses a depth texture stay on the graphics queue. What comes out is what the order given makes
  (the device orders every use after the other queue's conflicting ones). OpenGL (and a Vulkan device without such a
  queue) runs everything in order: the calls do nothing there. Not nested; `EndAsyncCompute` sends the compute work at
  once.
- Renderer: `RenderPass.AsyncCompute` (a pass says its compute work may overlap the graphics work around it),
  `RenderSettings.AsyncCompute` (default on; LEL_ASYNC_COMPUTE=0 off for every renderer of a run), the renderer
  brackets such a pass (its profiler sections too: they time the compute queue's work). LEL_ASYNC_PASSES=name,name
  picks the passes by name instead of their declarations (to measure which gain). Declared: `SurfaceCachePass`,
  `RadianceCachePass` (since 2026-11-24 the surface cache gives parts of itself, `RenderContext.BeginAsyncCompute`, and
  the renderer stops using the queue while it does not pay: `notes/device/frame-structure.md`). Not declared, though free
  of the frame's raster work (`notes/lighting/vct-on-vulkan.md`): the mesh field builds, the global field's
  compose, the top level's build, VCT's region clears and block compaction; they are parts of passes whose other parts
  read raster work, so they would take `BeginAsyncCompute` / `EndAsyncCompute` around those parts rather than a pass's
  declaration (the device orders whatever is put there).
  The ray traced lighting's passes stay on the graphics queue (`RayTracedShadowPass`, `RayTracedReflectionPass`): their
  traces read the prepass's depth (a depth texture: the graphics queue's on this device) and the opaque pass reads
  what they make right after, so the compute queue would only add waits between the queues; only the shadow casters'
  top level build could go there, which is small.
- Vulkan (`Graphics/Vulkan/VulkanDeviceQueues.cs`, `VulkanCommandListQueues.cs`): a queue of a compute family apart
  from the graphics family (AMD: its asynchronous compute engines; family 1 on the 780M) with timeline semaphores, made
  when the GPU has one (`GraphicsDevice.RequestAsyncCompute` before the first window: on by default since 2026-11-24,
  LEL_ASYNC_COMPUTE=0 off; LEL_VULKAN_DISABLE=asynccompute: never). Without it the device
  is the one queue device it was (no timelines, every resource exclusive). A `VulkanStream` per queue holds its command buffers
  (from pools of the submission, and its recording thread: `notes/device/vulkan-cpu-path.md`), setup batch, host reads,
  written timestamps and its timeline (each submission signals the next
  value). Resources the compute queue may use are shared by both families (`VK_SHARING_MODE_CONCURRENT`: no ownership
  transfers); depth textures, the window's back buffer and (since 2026-11-24) colour attachments made without
  `TextureUsage.AsyncCompute` or `Storage` stay exclusive to the graphics family (their compression), and a command that
  touches one runs on the graphics queue (`VulkanTexture.Concurrent`).
  - An asynchronous region starts after the graphics work sent before it (`VulkanDevice.ForkCompute`): without that the
    compute queue ran a frame ahead, beside the previous frame's heaviest graphics-queue compute, and both slowed down
    several times over (RadianceCache.trace 15 ms instead of 0.14, frame wall 23-37 ms instead of 6).
  - Ordering between the queues: every buffer, texture and device target keeps `QueueUses` (the timeline values of each
    queue's last read and write) and a `SyncState` per queue of that queue's own uses (the barriers within the queue);
    an image's layout is the image's, set in both states by the queue that changes it. A use that conflicts with the
    other queue's (a read after its write, a write or a layout change after its read or write) makes this queue's next
    submission wait for that value (`VulkanDevice.OrderAcrossQueues`): the other queue's recording is sent first when it
    holds the use, this queue's recording before the wait (what it recorded before does not wait too). Reads on both
    queues run side by side. A split in the middle of a command keeps the frame's memory the command took until the next
    submission has run too (`Chunk.Users`).
  - Lifetimes stay the graphics queue's serials: what the compute queue records while a graphics submission is
    recorded is sent before it, and that serial is finished when its fence has signalled and the compute timeline has
    reached its value (`Submission.ComputeValue`). Readbacks sent alone wait for the compute queue's work sent before.
  - LEL_VULKAN_STATS=1 prints the compute queue's submissions and the waits between the queues per frame, and the
    allocator's memory; LEL_VULKAN_MEMORY=1 with it the textures alive by size (once, after five seconds);
    LEL_VULKAN_TRACE_QUEUES=1 every submission of both queues with its waits and signals.
  - Validation: the installed layer (1.3.290, Steam's) does not follow timeline semaphores between queues in its
    synchronization validation (it reports every wait of one queue for the other as a race). LEL_VULKAN_QUEUE_SEMAPHORES
    =binary makes every wait between the queues by binary semaphores too (each submission signals one, a wait takes
    those of the other queue up to its value) and gives the compute submissions fences: what that layer follows. Run
    synchronization validation with it.
- Frames in flight (`VulkanContext.SwapBuffers`): the CPU records at most one frame ahead, counted by frames (it waits
  for the frame before's present) instead of by submissions: a frame takes more of them now (the queues' waits). Since
  2026-11-24 a setting (`GraphicsDevice.FramesInFlight`: `notes/device/frame-structure.md`).
- The back buffer after presenting (`VulkanCommandList.AfterPresent`, called by `VulkanContext.SwapBuffers`): right
  after the blit that reads it, in the same command buffer, the back buffer goes back to the layout it is drawn in.
  When that layout change came with the next frame's first draw, in a later submission than the blit's (which waits
  for the swapchain's image), synchronization validation reported now and then a SYNC-HAZARD-WRITE-AFTER-READ on it
  (in a third to a half of the scenes of a run, gi0 too, the engine before this work the same), although its barrier
  had the blit's stage (traced: Transfer -> colour output, every frame); why the layer lost that order was not found.
  In the blit's command buffer the order is plain to it. The blit also waits there for every earlier write
  (`PresentCommands`: a memory barrier from all commands), also when the back buffer's state needs none: after a
  readback of the back buffer right before the present (the device tests' `present`, `secondWindow`), which the CPU
  waited for, the layer checked the blit against the layout change of the present before, overtaken by two in between
  (traced: the device's barriers were right). No message since in either. Two back buffers taking turns, tried first,
  did not end the messages and showed no gain: not kept.
- Fewer clears:
  - Transparent shadows (`TransparentShadows.DrawCasters`, the tile given by `ShadowPass` and `GridShadowMap`): a
    transmittance map is no longer cleared whole each frame (a 2048² RGBA32F map: 64 MB of writes on a driver without
    fast colour clears). The first tile clears the rectangles the casters drew the frame before, each tile the
    rectangle its casters' world bounds project to (2 pixels wider), and the casters draw within it under a scissor;
    everywhere else the map holds the clear value from before. A map made anew is cleared whole once. Since
    2026-11-24 only where `DeviceCapabilities.FastColorClears` is false: on Intel's Arc iGPU (Core Ultra 7 155H, fast
    clears) the tile's clears made the frame 0.44 ms longer (TestGame `gi=vct`, in-run `LEL_AB=transmittance`: 16.89
    against 16.45 ms; the `Shadows` section 0.49 before this work, 0.98 with it, 0.42 with the whole clear again).
  - Geometry prepass (`GeometryPrepass`, `Engine/GBufferBackground.shader`), on a device whose colour clears write every
    texel (`DeviceCapabilities.FastColorClears` false: AMD's Vulkan driver on its integrated GPUs, as measured on the
    780M): for the base camera the normal and motion targets are not cleared; after the geometry a full-screen triangle
    at the far plane, depth test Equal, writes the zeros the clear gave where the depth still holds its clear value
    (nothing drawn there). An overlay lighting camera (its depth may hold the cameras' before it) still clears, and so
    does OpenGL, whose clears are fast (the triangle cost it 0.05 ms in gi0).
- Measuring on a machine other programs use: LEL_AB=async|prepass|transmittance switches the one change off for every
  other block of LEL_AB_FRAMES frames (default 30) in one run, and the renderer logs both sides' median frame time and
  GPU frame wall (`[AB] ...`; the first frames of a block left out): both sides share whatever else runs. LEL_GPU_TIMELINE
  =1 logs every 120th frame where each section started and ended (both queues: their stamps share the GPU's clock).
- Measured (780M, TestGame 1280 x 720 Debug, `hwrt=1`; the in-run A/B, 1800 frames, GPU frame wall in ms, change on /
  off), while two other engine processes used the GPU now and then:
  - Transmittance: Vulkan gi0 1.30 / 1.89, lumen 6.04 / 6.80, materials 6.09 / 6.81; OpenGL gi0 0.84 / 1.24, lumen
    6.25 / 6.78, materials 6.20 / 6.76. Per pass (single runs): Shadows on Vulkan 1.03 -> 0.42 ms (gi0, lumen),
    SurfaceCache.shadow 0.17 -> 0.03; on OpenGL 0.77 -> 0.29 (its RGBA32F clear was not free either).
  - Prepass background (Vulkan): gi0 1.36 / 1.55, lumen 6.07 / 6.26, outdoor 3.61 / 3.73 (GeometryPrepass 0.48-0.54
    -> ~0.37 in single runs).
  - Asynchronous compute (SurfaceCache and RadianceCache on the compute queue): alone on the machine, lumen's frame wall
    6.22 -> 6.10 ms and its frame time 6.47 -> 6.43 (the radiosity ran beside Shadows, the radiance cache beside the
    prepass, both a little slower there; ProbeGather joins them). With other programs using the GPU at the same time
    the compute queue waits behind them: lumen 14.5-26.3 ms on against 5.9-6.0 off, frame time 16-33 against 6.7-7.5.
    Hence off by default (on since 2026-11-24, with a guard: `notes/device/frame-structure.md`); the passes keep their
    declarations. Its pictures are the frames before's (LEL_ASYNC_COMPUTE=1:
    lights 4, lumen 2, materials 3, suns3 1 of 255, as two runs of it differ); under synchronization validation, which
    slows the queues apart, the GI's readbacks land in other frames and lights / materials / suns3 converge elsewhere
    (mean up to 3.6) without a message of the layer.
  - All of it on the tree with the voxel GI and ray traced lighting merged, against that tree's own build (each run
    alone on the machine, 600 frames, the last [Stats] line; scratchpad `submit/perf.ps1`), GPU ms a frame, Vulkan
    (OpenGL): gi0 2.20 -> 1.24 (1.33 -> 0.83), lumen 6.69 -> 5.85 (6.41 -> 5.86), vct 8.89 -> 8.14 (9.11 -> 8.49),
    materials 7.18 -> 6.13 (6.48 -> 6.08), refraction 7.99 -> 7.25 (7.83 -> 7.32), suns3 7.70 -> 6.05 (7.10 -> 6.20:
    three transmittance maps), nogpudriven 6.57 -> 5.79 (7.08 -> 6.11), ssaa 3.46 -> 2.56 (1.72 -> 1.35), outdoor 3.82
    -> 3.60 (3.36 -> 3.33), trails 1.04 -> 0.84, ui 0.96 -> 0.82, nav 0.90 -> 0.81, volumetrics 4.56 -> 4.36, lights
    7.95 -> 7.87, impostors 3.55 -> 3.49, anim, physics, vfx and OpenGL's other scenes within 0.05-0.17 either way.
    By pass on Vulkan: Shadows 0.90-1.04 -> 0.41-0.55 (suns3 1.44 -> 0.49), SurfaceCache.shadow / VoxelGI.shadow
    0.16-0.18 -> 0.02-0.04 (suns3 0.43 -> 0.05), GeometryPrepass 0.31-0.60 -> 0.21-0.40 in every scene (ssaa 1.11 ->
    0.70); on OpenGL Shadows 0.68-1.02 -> 0.28-0.39. The render thread's CPU time unchanged within its noise (0.2-1.3
    ms, anim 3.8-4.0).
- Memory (lumen, LEL_VULKAN_MEMORY=1): 336 MB allocated in 412 MB of blocks; textures 313 MB: render targets 223 MB
  (the shadow map's transmittance 64 MB, the grid shadow map's 16, the shadow depth 16, nine 1280 x 720 RGBA16F targets
  of 7 MB), storage images 82 MB, sampled only 8 MB (331 MB with the ray traced lighting merged: the reflections'
  28 MB of history in, the global distance field out). Aliasing transient targets was not done here: most full-screen
  targets are histories kept over frames, the transmittance maps now keep their contents (they are cleared only where
  drawn), and what is transient within a frame (the G-buffer's motion, a few GI intermediates: 14-28 MB, 4-8 %) needs
  the passes to say when their targets live: the frame graph since 2026-11-24 (`notes/device/frame-structure.md`).
- Verified: the device tests (`scratchpad/submit/vktest` of session 2a1d1c21: the tests of vktest-final and
  `Tests7.cs`: rounds through both queues with dispatches reading what draws drew and draws reading what dispatches
  wrote, draws inside asynchronous work, a dispatch sampling a depth texture, readbacks in the submission and sent
  before, copies / clears / uploads / a buffer resized there, timestamps on both queues, frames presented with a buffer
  made and freed each frame) on both APIs; TestGame's 18 scenes on Vulkan against the frames before; OpenGL's check.
  On the tree with the voxel GI and ray traced lighting merged (`brutal-port` 1f59038): device tests 596 results, 590
  equal to OpenGL's, the 6 known, 0 different, with one queue, with the compute queue (timelines; binary waits), without
  ray queries; no message of the layer except, with one queue under synchronization validation, WRITE-AFTER-WRITE of
  copies in `asyncAcrossFrames` (a buffer made and freed every frame: 1-9 a run, 5 on the engine before this work too;
  none with the buffers kept or the GPU idle each frame), so taken for the layer's reuse of freed memory (confirmed:
  `notes/device/vulkan-cpu-path.md`); 207 shader
  programs build on both APIs. TestGame's 18 scenes on Vulkan (`hwrt=1` and `0`, and with the compute queue) against
  that tree's own build: max 0-6 (mean <= 0.006) but anim (max 19-28, mean <= 0.004: its run-to-run difference) and vfx
  (never repeats); core validation without messages; synchronization validation without messages (gi0, ssaa, ui,
  lumen, outdoor, trails three times; with the compute queue and binary waits: gi0, lumen, vct, materials); OpenGL's
  check 0 different.
- Command buffers recorded on threads of their own, pools reset per submission and push constants:
  `notes/device/vulkan-cpu-path.md`.

## A split's memory and uses go with the command (2026-12-21, branch `fix/split-command-uses`)

- The user's report: in Polywar RTS (the game's `PolywarRts`, Lumen with hardware ray tracing, Vulkan, the RTX 3080 Ti,
  driver 621.40, two frames in flight) the editor crashed a second or three after leaving play mode (the benchmark, or
  any scene), sometimes a few seconds after the editor started: `vkWaitForFences failed with ErrorDeviceLost`, in the
  system log `nvlddmkm` 153 and "Display driver stopped responding and has successfully recovered" (a TDR). Not on the
  Radeon 780M (an integrated GPU: the async guard starts off there).
- Reproduced every time (the editor on the project, the CLI's `play` / `stop`, a scratch script polling the pipe): gone
  with `LEL_ASYNC_COMPUTE=0`, with `LEL_FINISH_EACH_PASS=1`, under the Crash Diagnostic Layer (its markers changed the
  timing: flickering artefacts instead), with only the RadianceCache or only the SurfaceCache on the compute queue still
  there. The validation layer (Vulkan SDK 1.4.370: core and synchronization validation) said nothing.
- Found with diagnostics kept out of the engine afterwards: NVIDIA's checkpoints (`VK_NV_device_diagnostic_checkpoints`, a
  marker before every profiler section of the graphics queue only: markers on both queues hid it too) and
  `VK_EXT_device_fault` (20-47 addresses of the kind "instruction pointer, unknown": warps spinning, not a page fault).
  The graphics queue stood in the GI's light loops (Lumen's card lighting; with its loops cut out, the opaque pass): the
  lights' header (`LightBuffer`'s "Light list header", `lelLightCount`) held garbage counts, though the scene has no local
  lights and the CPU always wrote the same bytes. The header written only on a change, or through `SetData` (no staging
  copy), and it ran; through `SetSubData` of the busy buffer (a staging copy from frame memory) it did not.
- The cause, `VulkanDevice.SubmitStream` (a queue's recording sent in the middle of a command for a wait between the
  queues): it sent the submission, then added that submission's frame memory (`Chunk`s, `Users++`) to the next one. But
  `Submit` polls at its end, and a small submission on an idle GPU (common after leaving play mode) can be found finished
  at once: `Complete` took its chunks back (`Users` 1 -> 0, `Used = 0`, into the free list, the submission's list
  cleared) before the split held them, and `currentChunk = keep` went on allocating from the emptied chunk. The command's
  staging copy then wrote into the header whatever later allocations had put at its offset. Now the chunks are held
  (`Users++`, `splitChunks`) before the submission is sent, and added to the next after.
- The same split, two more things that stayed with the submission sent while the command runs in the next: the descriptor
  pools the cache gave up meanwhile (any image destroyed gives them up: `ForgetDescriptorSets`, reset when that
  submission finished, while the command still binds a set of them): now carried to the next submission
  (`splitPools`, taken out before the send); and the command's resources' `LastUse` (marked when its uses were noted,
  before the wait): `VulkanCommandList.MoveNotedUses` marks them again (requirements, traced top levels, the bound
  program's tracked resources and pipeline) so a resource disposed meanwhile is not destroyed, nor a dynamic buffer
  written in place, while the command still reads it. Both only on a split; nothing changes elsewhere.
- Verified (the game's editor, the default project settings, Lumen with async compute): 10 rounds of play / stop on
  `Scenes/Menu.scene` and 2 rounds of 20 s of `Scenes/Benchmark.scene` without a loss (before: lost in the first or
  second round in every run without this fix), no errors in the log. Not measured: frame times (the change runs only at splits, a
  few a frame with Lumen, none without the compute queue); not checked: the AMD and Intel GPUs, OpenGL (untouched).
- Seen on the way, not changed: `OrderAcrossQueues` notes each use with the queue's recording value as it is when that
  use is applied; a later use of the same command that waits (a split) leaves the earlier ones noted under the
  submission sent, so the other queue's next conflicting use waits for that one only (a fix: the command's waits found
  for all its uses before any is noted; costs a loop per command on two-queue devices, not measured). The "Unset block"
  stand-in (`DummyBuffer`) is shared by every unset uniform and storage block, those a program writes included (no
  program wrote one in these runs). GPU-assisted validation lost the device while the editor started (ray queries,
  this GPU), whatever the build.
