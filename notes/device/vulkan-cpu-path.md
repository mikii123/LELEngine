## The Vulkan device's CPU path: per-draw cost, a recording thread, push constants, pipeline libraries (2026-11-24, branch `vk-cpu`)

- The ask: the CPU cost of a draw on Vulkan at least OpenGL's (the device's bench: the same draw again, a uniform per
  draw, a mix of materials), command pools reset per frame, recording on several threads where the renderer allows,
  pipelines without hitches (asynchronous creation or graphics pipeline libraries), and the `asyncAcrossFrames`
  synchronization-validation message explained or fixed. The primary target is a discrete GPU, where the CPU is more
  often the limit; measured on the 780M.
- Where a draw's time went (the bench, Release, steady state): AMD's driver itself takes ~30-40 ns for `vkCmdDraw` and
  ~50 ns for a push and a draw (`vkCmdSetDepthTestEnable` ~2 ns: the GC transition of a call is not the cost); the
  device's own bookkeeping was 25-60 ns, and the descriptor set's look-up and the ordering's look at every sampled
  texture again after a texture changed ~200 ns more in the material mix. OpenGL's driver records on a thread of its own:
  its calls only queue the work.
- Per draw (`VulkanProgram`, `VulkanCommandListSync.cs`, `VulkanResourcesSync.cs`):
  - A texture and sampler given to a sampler again (a material set for each of its draws) keep the descriptor set
    (`SetTexture` counts a change only when the texture, the sampler or the texture's own sampler changed).
  - A read ordered by an earlier command in the same `SyncEpoch` is not looked at again (`IsReadyFor` / `MarkReady` on
    textures and buffers): no write or layout change happened anywhere since, so it needs nothing; the resource is only
    marked as used. A command with nothing to order records nothing (`ApplyRequirements` returns at once). The same for
    a traced top level with every bottom level it holds (`VulkanAccelerationStructure.IsReadyFor`): a draw of a ray
    query variant of a material looked at all of them for every draw.
  - The objects a cached descriptor set names (for forgetting it when one is destroyed) are worked out from the key
    when a set is written, not for every look-up.
- Push constants (`VulkanProgramPush.cs`, `SpirvPushConstants.cs`): loose uniforms a draw reads from push constants
  instead of its stage's block in frame memory, so a change costs one `vkCmdPushConstants` before the next draw (in the
  command buffer), not a copy of the whole block and a new binding of the descriptor set with its offsets. Moved: every
  loose uniform of a program whose loose uniforms (numbers, vectors, matrices, arrays of them; no structures or 64-bit
  types) all fit in 256 bytes (the device's limit if lower), else those the descriptor names as set for nearly every
  draw (`ProgramDescriptor.PerDrawUniforms`, the API's hint: the engine's `ShaderProgram` names `modelMatrix` and
  `previousModelMatrix`; OpenGL ignores it, its loose uniforms are set one by one already) as far as they fit. A name
  two stages read is one value at one offset (std430 alignment, 16 bytes for vectors of three or four, matrices and
  arrays). The SPIR-V of each stage that reads one gets a push constant block of its own with the moved members at
  their offsets, and every access chain into such a member reads it (its pointer types those of push constants); the
  stage's uniform block keeps its layout (the moved members' bytes stay, unread), and loses its binding when nothing
  else of it is read. Compute programs too. A stage whose code reaches a moved member in a way not followed (anything
  but loading through it or reaching further in) keeps all its uniforms where they were. The command list pushes a
  program's values when they changed (`PushVersion`) or the command buffer last had another program's, per bind point.
  LEL_VULKAN_DISABLE=pushconstants: none (for comparisons).
- A recording thread per queue (`VulkanRecorder.cs`, `VulkanRecorderCommands.cs`, `VulkanDeviceRecording.cs`): the
  command list decides everything on the thread that gives the commands (ordering and barriers, pipelines, descriptor
  sets, push constants) and writes each Vulkan command into memory of its own (blocks of 256 KB); the thread records
  them, in batches of 48 commands (and at the end of every render pass), into the submission's command buffers while
  the commands after them are being given. A submission's command buffers of a stream are a sequence of segments: the
  thread's, and the device's own (`VulkanDevice.MainCommands`, recorded where they are given: acceleration structure
  builds, uploads into what the stream used, readbacks, the present's blit, the timestamps' copies). A segment ends where
  the other kind begins: the command list binds everything anew in the next (`ForgetBindings`), rendering is suspended
  first, barriers go where the commands go now. At a submission the giving thread waits for the thread to end its
  segments and sends them in order (`EndStreamCommands`). The thread spins for 1 ms for more (the gaps between a
  frame's passes; woken from sleep it starts tens to hundreds of microseconds late, which a submission would wait for)
  and then sleeps; it runs above normal priority. Beyond 48 segments in a submission commands are recorded where
  they are given. LEL_VULKAN_STATS=1 adds the command buffers per frame, the thread's recording time and the giving
  thread's wait for it.
  On by default everywhere (it was off for some hours on 2026-11-24, then back on at the user's rule: nothing is turned
  off for every machine because of one machine's trouble). That evening, on the Intel Core Ultra 7 155H machine, three
  runs of TestGame `gi=0 gpudriven=0 stress=3000 hwrt=0` (Release, hidden) gave CPU render 31-42 ms a frame with the
  thread against 8.5 without (the thread itself recording 2.4 ms, the giving thread waiting 3.6-5.4 ms for it;
  LEL_ASYNC_COMPUTE=0 changed nothing). Hours later the same build on the same machine (on mains both times) gave 4.4 ms
  with it against 7.2 without, and 4.9 / 5.7 with the thread forced onto the loop's own core (`GameWindow.Run` holds the
  loop to core 0) or its SMT sibling: no starvation, the cause of that evening not found. The user's drastic drop in the
  editor had another cause found later: the Intel driver's conservative rasterization leaking into every draw
  (`notes/lighting/vct-on-vulkan.md`). If a frame's CPU time looks wrong again, compare with
  LEL_VULKAN_RECORDING_THREAD=0.
- Command pools (`VulkanDeviceCommandPools.cs`): a submission's command buffers come from pools of its own, one per queue
  and per thread that records (transient, no reset of single buffers), reset whole with `vkResetCommandPool` when the
  GPU has run the submission; their buffers stay with the pool and are begun again. Before, one pool per queue whose
  buffers each reset in `vkBeginCommandBuffer`.
- Graphics pipeline libraries (`VulkanDevicePipelineLibraries.cs`, `VulkanProgramLibraries.cs`; VK_EXT_graphics_pipeline_library
  with fast linking): a program compiles its shaders' parts while it is built, on the thread that builds it
  (pre-rasterization for filled triangles, fragment for one sample; wireframe, conservative and other sample counts at
  their first draw), its vertex input parts per vertex layout and kind of primitive, the device the fragment output parts
  (formats, blending, colour mask, samples) shared by programs. A new combination of a program with a state, a layout or
  a pass's formats links four parts at its first draw (fast) and a thread of the pool links them again optimized, which
  takes the fast pipeline's place (`PipelineEntry.Pipeline`, read at each bind; the fast one is freed after the next
  submission). Only with LEL_VULKAN_ENABLE=pipelinelibraries (any GPU that has them with fast linking; not by default:
  the only driver here fails with them, no other could be tried; NVIDIA's, which DXVK uses them on by default, is the
  one to try next); LEL_VULKAN_PIPELINE_LIBRARIES=fast keeps the fast pipelines. AMD's driver (2.0.353, 780M):
  - the device tests (596 results) and `gi0`, `ui` run with them and equal the frames without; the other GI scenes
    lose the device in their first frames (no message of the validation layer, also with the fast pipelines only);
  - it crashes the process (exit 127, in the driver) compiling the parts of some engine shaders it compiles whole
    without trouble: GIMediaDebug, SdfDebug, SurfaceCacheDebug (`vktest shaders vulkan <file>` per shader file of 63;
    also with the fast pipelines only, so in making the parts);
  - its own on-disk shader cache (`%LOCALAPPDATA%\AMD\VkCache`) keys a shader by its words alone, and what it compiled on
    a device with the extension is not interchangeable with what it compiled without: a compute pipeline found in the
    cache from the other kind of device wrote nothing or lost the device (`vktest`'s `VKTEST_PROBE=push`, alternating
    the two with fresh shaders: wrong every time the other had compiled first). A creation flag of the pipeline did not
    keep them apart; a note in the module does (`SpirvModule.AddProcessedNote`, OpModuleProcessed: every module of a
    device with libraries carries `VulkanDevice.LibrariesNote`). Machines that ran the engine both ways before this note
    may hold such entries for modules without it: the note makes the libraries' side new, the other side keeps its own.
    The cache is the executable's: `vktest` here (which ran the libraries before the note) loses the device in the
    `images` test with LEL_VULKAN_DISABLE=pushconstants (its modules then have the words of before) and passes with
    LEL_VULKAN_SHADER_NOTE set; the base build's `vktest`, never run with libraries, passes the same tests.
  - LEL_VULKAN_SHADER_NOTE=text adds a note to every module: nothing comes from the driver's cache (to measure a first
    run's pipeline compiles).
- `asyncAcrossFrames` (the device tests' WRITE-AFTER-WRITE under synchronization validation with one queue, 4-9 a run):
  confirmed as the layer's. The scratch buffer of a frame is freed once its submission's fence has signalled (the CPU
  waited for it) and the next buffer gets the same memory; the layer reports the new upload's copy against the copy into
  the freed buffer two submissions before. The same test without presenting (`VKTEST_NOPRESENT=1`: a flush and a fence
  wait per frame, the memory reused in the same pattern) gives none, and neither waiting for every fence with
  `vkWaitForFences` (also with an infinite timeout right before its reset) nor `vkGetFenceStatus` changes it: the old
  access comes back through the swapchain image's acquire, from the batch that presented that image before (the layer
  carries that batch's accesses with the present and does not drop them when the fence wait retires the batch).
- Measured (780M, Release, hidden, against the build of brutal-port 6c19832 this branch was merged with; session
  2a1d1c21's scratchpad `vkcpu/bench.ps1`, `perfcpu.ps1`, `hitch.sh`):
  - The device bench, ns a draw on the giving thread, Vulkan before -> after (OpenGL): the same draw 60-64 -> 41-45
    (43-96); a uniform per draw 99-102 -> 71-75 (58-61); materials 365-380 -> 152-164 (135-171); a matrix per draw
    among 1.5 KB of uniforms, indexed 145-171 -> 94-104 (71-126: OpenGL varies between runs). Without the recording
    thread 72-74 / 122-123 / 260-264 / 162-170, without push constants 42-44 / 100-102 / 175-179 / 118. The bench's GPU
    times unchanged.
  - TestGame, CPU render ms a frame (3 rounds, the median of the last 5 stats lines of 900 frames), Vulkan before ->
    after (OpenGL after): `stress=3000 gpudriven=0 gi=0` 6.88 -> 5.80 (5.76), its frame 6.77 -> 5.66 ms; `gpudriven=0`
    0.73 -> 0.51 (0.43); `gi=vct rtmatcones=2 gpudriven=0` (ray query variants drawn per object) 1.45 -> 1.19 (0.86);
    `volumetrics=1 vollamps=64` 0.97 -> 0.88 (0.64); `impostors=1 impostorfield=60` 10.92 -> 10.75 (10.71);
    `stress=3000 gi=0` (GPU-driven) 1.51 -> 1.70 (1.30; its rounds overlap); gi0, lumen, materials within their noise.
    GPU time of every pass the same within 0.05 ms, both APIs; OpenGL's CPU time unchanged.
  - The recording thread (LEL_VULKAN_STATS=1): stress 2.29 ms a frame on it, the giving thread waiting 0.001-0.003 ms
    for it; lumen 0.13-0.14 ms (0.005-0.019), with the compute queue every frame 0.15-0.19 ms, 22 command buffers.
  - First use (frame trace): warm, frame 1 (the load) 217-494 ms either build and no frame over 25 ms after the third,
    the scene's pipelines made at their first draws 12-15 ms together (largest 3.6-5 ms). Cold (a new shader note):
    14-22 pipelines 2.0-4.5 s together, up to 0.88 s each, in the load's frames; with pipeline libraries (gi0, ui) 21-28
    ms together, gi0's frame 1 1928 -> 1203 ms.
- Verified on the tree merged with brutal-port 6c19832, against that commit's build: the device tests (the copy in
  session 2a1d1c21's scratchpad `vkcpu/vktest`; `Tests8.cs` for this: push constants beside a block and shared by two
  stages, all of a small program's, compute, programs switched between draws, 60 uploads between one pass's draws,
  reads of textures, buffers and a top level within an epoch with writes and a refit between, a texture's own sampler
  changed) 604 results, 598 equal to OpenGL's, the 6 known, 0 different, also without the recording thread and
  without push constants; no message of the layer; synchronization validation with the compute queue and binary waits
  none, with one queue `asyncAcrossFrames` only. Every engine shader built (210 programs). TestGame's 18 scenes,
  `hwrt=1`, `hwrt=0`, the compute queue every frame, two frames in flight, the ray query variants (`rtmatcones=2`):
  within the base build's own run-to-run differences (materials with `hwrt=1` max 47-144, as between the base's own
  runs; anim max 15-32; vfx never repeats). Core validation on all, synchronization validation on 9 scenes with the
  compute queue every frame: no message. OpenGL's check 0 different.
- Left: a uniform set for every draw costs more than on OpenGL (~71 against ~59 ns); passes recorded on several threads
  by the renderer (the command list and its ordering are single-threaded); pipelines are still made at their first
  draws (in the load's frames: milliseconds warm, seconds cold) unless libraries are asked for, which AMD's driver
  fails; compiling the passes' known states ahead on threads is the next step; the GPU-driven stress scene's +0.1-0.2 ms.
  Code that records into `VulkanDevice.MainCommands` takes it once per command: it ends the recording thread's segment.

## Preparing a future view (2026-12-24)

A cached program binary and a native graphics pipeline have different keys. The first draw can still
block for over a second even after the program was built. Call `ViewPreparation.Add` on a loaded scene,
a mesh renderer list or a custom material, then `Step` on the context thread each frame until it returns
true. Use the overlay option for a secondary camera that traces material cones. This is opt-in. The
request covers the forward meshes, depth and shadow variants, coverage voxelization and transparent
layers, including volume programs. Custom meshes created later need their materials supplied explicitly.
The nominal 1 ms submission budget is cooperative. A source read or a cache operation can take longer.

Only the render thread mutates the program's pipeline dictionary. Preparation and drawing share
`PipelineKey.ForDraw`. The worker runs after the program build and owns its entry until completion.
An early draw waits for that entry, a failure retries on the normal path. Dropping a view request stops
new submissions. Programs keep completed pipelines and defer native destruction until outstanding
preparations finish. Device shutdown drains the workers. Their concurrent scheduler admits one compiler
per three logical processors, clamped to 1–6, because a native compiler can itself use several threads.
OpenGL has no separate native pipeline to prepare. The opt-in Vulkan pipeline library path keeps its
own link mechanism. Test cold with distinct LEL_VULKAN_SHADER_NOTE values and log first draws separately
from worker events. A Vulkan validation run exercised cancellation, reuse and shutdown.
