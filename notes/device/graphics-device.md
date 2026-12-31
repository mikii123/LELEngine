## Graphics device: the engine's own API, OpenGL and Vulkan under it (2026-11-23, branch `brutal-port`)

- Multisampled 2D attachments use `TextureDescriptor.Samples`, one mip level and matching colour/depth
  counts. Zero or one means the previous single sample. OpenGL uses fixed sample locations, Vulkan
  derives the rasterisation count from the attachments. Shader resolves read them as `sampler2DMS`.
  Copies require equal counts. Resolve before a blit or CPU readback. The HDR format pair and a use
  in a camera stack are described in `notes/rendering/layers-camera-stack.md`.

- The user's ask, after a first design laid OpenGL's commands over Vulkan: Vulkan "not as an emulator; if anything the
  other way round, OpenGL should be the emulated one". So the engine renders through an API of its own, shaped like
  Vulkan (`LELEngine/Graphics`, namespace `LELEngine.Graphics`), and each graphics API is a device under it:
  `Vulkan/VulkanDevice` natively, `OpenGL/GLDevice` laying it over OpenGL's state machine. Nothing outside
  `LELEngine/Graphics/OpenGL` and `LELEngine/Graphics/Vulkan` gives API commands: no `GL` class, GL enums, object
  handles or texture units in rendering code, the editor or games.
- The API (`GraphicsTypes.cs`, `GpuResources.cs`, `CommandList.cs`, `GraphicsDevice.cs`, `TexelConversion.cs`):
  `Gfx.Device` (`GraphicsDevice.Current`), `Gfx.Commands`, `Gfx.Capabilities` (`DeviceCapabilities`; the engine's
  `GraphicsCapabilities` reads it). Objects: `GpuTexture` / `GpuBuffer` made from descriptors with usages
  (`TextureDescriptor`, `TextureUsage` Sampled / Storage / Attachment / SliceImages: a 3D texture whose slices are
  bound as 2D images, below / AsyncCompute: a render target the compute queue shares, `notes/device/frame-structure.md`;
  `BufferDescriptor`, `BufferUsage`), transient textures that share memory
  (`CreateTransientTextures`, the frame graph's), samplers
  apart from textures (`Samplers.LinearClamp` ..., `GetSampler(SamplerDescriptor)`), `GpuProgram` (`ProgramDescriptor`:
  the GLSL stages as the engine writes them, the attribute locations; it holds its uniform values and its samplers'
  textures by slot), `GpuFence`, `GpuTimestamp`. The engine's wrappers keep their names: `Texture.Gpu`,
  `RenderTexture.Gpu`, `Framebuffer.Begin`, `ShaderProgram.SetTexture(name, texture[, sampler])` (by name: a sampler not
  given a texture reads a black dummy), `GeometryPool.Bind`.
- Commands (`CommandList`): render passes with load operations (`BeginRenderPass(descriptor)`, the
  `(color, depth, loads)` and `(width, height, samples)` overloads, `EndRenderPass`); draws only inside a pass;
  `State` (`RenderState`: depth test / write / compare, culling, blend factors and operations, colour mask, depth bias,
  wireframe, conservative rasterization where `DeviceCapabilities.ConservativeRasterization`: part of a pipeline on
  Vulkan), viewport, scissor, program, vertex input (`VertexInputLayout`), vertex and
  index buffers, uniform and storage buffers and images by binding number (the shaders' `layout(binding = N)`), draws
  (indexed, instanced, indirect, indirect count, ranges), dispatches (direct, indirect), buffer and texture copies,
  blits, texture clears, mip generation, copies into buffers for readbacks, timestamps. Dispatches, copies, blits,
  texture clears and `CommandList.GenerateMipmaps` end an open pass (begin it again after them); uploads
  (`GpuBuffer.SetData`, `GpuTexture.SetData`, `GpuTexture.GenerateMipmaps`) may be given anywhere, also inside a pass
  (a texture made the moment a draw first needs it).
- Conventions on every API: clip space y up and z from -1 to 1, the first row of a texture or target is the lowest,
  counter-clockwise front faces. Shaders stay GLSL as written for OpenGL (loose uniforms, samplers without bindings,
  blocks and images with `binding = N`); the Vulkan device compiles them itself (below).
- Vulkan is the engine default (`GraphicsDevice.DefaultApi`) for new projects, the launcher, missing settings,
  older boot.json files without an API and standalone hosts. Keep OpenGL = 0 and Vulkan = 1 for saved data.
  Until a host explicitly sets `GraphicsDevice.RequestedApi`, it reads the live project's Graphics API.
  Loading settings alone does not initialize GLFW or a device. Check `CurrentApi` after opening the first window.
- Project Settings > Graphics selects the project's API. Builds write that setting to boot.json because the
  player opens its window before it reads the project settings. A valid `graphics=opengl|vulkan` argument
  takes precedence in the editor, player and TestGame. The batch editor also takes `-graphics opengl` or
  `-graphics vulkan`. This changes the editor's device only. On a Linux build host without a GPU, run
  the batch editor under Xvfb with Mesa, `LIBGL_ALWAYS_SOFTWARE=1` and `-graphics opengl`.
  `Window.Open` makes the first window: a Vulkan device that cannot be made on the machine
  (`GraphicsApiUnavailableException`; the device's `Destroy()` releases what it made, the window is destroyed) is
  replaced by OpenGL (`GraphicsDevice.FellBackFrom`; Player.log `[Player] Graphics API OpenGL (Vulkan is not available
  on this machine)`), OpenGL steps from 4.6 down to 4.3. The device is made once per process: a project chosen in the
  project chooser (or after Close Project) on another API opens in a new editor process, and Restart Editor (under the
  combo while the setting and the running device differ) closes the editor and starts it again on the same project; it
  refuses while anything is unsaved (`EditorApplication.RestartEditor`). The shader compile helper process runs on
  OpenGL only. It explicitly requests the parent's GL backend before creating its hidden context.
- The OpenGL device (`Graphics/OpenGL`): commands run as they are given. A state cache (what the context was last
  told: render state, program, vertex array, framebuffer, textures and samplers per unit, buffer ranges, viewport,
  scissor) is the only thing that sets OpenGL state, so it is always right. A pass binds a framebuffer object made for
  its attachments (cached per attachment set, dropped when one of its textures is deleted) and clears what its load
  operations say; a program's samplers take texture units 0, 1, ... in slot order and the device binds their textures
  and samplers there before a draw (an int set on a sampler is ignored); the last unit is the device's own for uploads
  and reads; vertex arrays are made per layout (`glBindVertexBuffer`); a draw or dispatch of a program that writes
  images or storage blocks puts a full `glMemoryBarrier` before the next command. Uploads of half floats convert on the
  CPU. Programs: parallel compile (KHR / ARB), binaries (`GetBinary`), labels with `LEL_GRAPHICS_LABELS=1`. A window's
  back buffer is colour only (no depth / stencil bits: draws with depth testing in a second window sharing the context
  were tested against whatever its depth buffer held).
- The Vulkan device (`Graphics/Vulkan`, on the engine's own bindings of Vulkan, VMA and shaderc:
  `notes/platform/native-bindings.md`): Vulkan 1.3 core (dynamic rendering, synchronization2, the extended dynamic states), VMA, and
  `VK_EXT_depth_clip_control` (required: the engine's clip z -1..1). The engine's conventions without a flip anywhere:
  viewports as given, `frontFace` clockwise, a back buffer of its own (RGBA8 at the window's size) blitted flipped into
  the swapchain at present (vsync through present modes). Programs: each stage's GLSL compiled by shaderc (Vulkan 1.3
  target, relaxed rules, auto bind / map, macros `LEL_VULKAN`, `gl_VertexID`, `gl_InstanceID` without the base
  instance, `gl_PointCoord` turned to the engine's rows), reflected with `SpirvModule` and linked by the device: one
  descriptor set, bindings dense over all stages, each stage's loose uniforms (its `gl_DefaultUniformBlock`) a
  dynamic uniform buffer copied into frame memory when a value changed (or push constants:
  `notes/device/vulkan-cpu-path.md`), varyings matched by name, the shaders' per-kind
  `binding = N` of blocks and images mapped to the set; slots in OpenGL's naming (`FlattenMembers`). Pipelines cached
  per program, render state, vertex layout, topology and attachment formats, and on disk; descriptor sets cached over
  submissions; commands ordered by the uses of their resources (all three: `notes/device/vulkan-ordering-caches.md`).
  Uploads and `GenerateMipmaps` inside a pass go ahead of the stream into a setup command buffer while the stream has
  not used the resource in the submission, else the pass is suspended and resumed (~3 us). Unset or disposed bindings
  get stand-ins (black textures, a zero buffer). Meanings kept equal to the OpenGL device: SRGBA8 textures are UNORM
  images with an sRGB view for sampling (the OpenGL device never enables `GL_FRAMEBUFFER_SRGB`: draws, blending,
  clears and blits work on the stored bytes, mips filter in linear light); Depth24 is D32F on AMD (no 24-bit depth),
  its constant depth bias x4 (OpenGL's unit 2^-22: equal from depth 0.5 on). `Destroy()` releases everything when the
  device is given up; the constructor throws with the reason when the machine cannot run it (no loader, no 1.3 GPU, a
  missing feature). Validation: `LEL_VULKAN_VALIDATION=1` with the Khronos layer installed (or found through
  `VK_LAYER_PATH`), `VK_KHRONOS_VALIDATION_VALIDATE_SYNC=true` for synchronization; `LEL_VULKAN_DISABLE=rayqueries`,
  `conservative` (VK_EXT_conservative_rasterization, asked for where the GPU has it); `LEL_VULKAN_SHADER_INFO` (the
  driver's statistics and disassembly of every pipeline: `notes/lighting/vct-on-vulkan.md`).
- The devices' regression test: a console project in the scratchpad of session 9cb23804 (`vktest`; copies `vktest-rt`,
  `vktest-perf` in session 2a1d1c21's) runs the same device calls on both APIs in two processes and compares what they
  read back (526+ results: clears, passes, every blend pair, formats, samplers, mips, layers, cubes, 3D, BC7, blits,
  copies, buffers, uniforms of every type, blocks, images, compute, every draw kind with the draw parameters, points,
  lines, bias, wireframe, passes without attachments, fences, timestamps, hidden windows presented and resized, binary
  round trips, geometry stages, ray queries, conservative rasterization, the fallback to OpenGL in one process) and
  builds every engine shader
  variant on both (170 programs, pipelines on Vulkan). Known faults of AMD's OpenGL driver it shows: the first counted
  indirect draw after a plain indirect draw of an earlier pass draws nothing; a pass without attachments is
  rasterized single-sampled whatever its sample count.
- Pictures, Vulkan against OpenGL (TestGame frame 400, 780M; Vulkan repeats run to run): equal but for `vct` (max
  105, mean 13: AMD's OpenGL driver ignores the sample count of the coverage voxelization's pass without attachments,
  so each covered pixel counts 1/8 and walls wash out; Vulkan gives what the shader intends) and isolated pixels (equal
  depths where walls meet, navmesh debug lines on surfaces, impostor silhouettes). Not aligned: reported to the user.
- How the move was checked (scratchpad tools of session 9cb23804; `check.ps1`, `regress.ps1`, `imgdiff`): TestGame
  runs hidden with a fixed time step (`hidden=1 fixeddt=0.0166667`: frame 400 is the same moment in every run; the
  same two switches were added to a build of the engine before the move for the baseline), its 18 scenes against
  that baseline within the baseline's own noise (max 1-6 of 255; `vfx` is not deterministic), ~30 variants of the GI,
  media, impostor and GPU-driven paths against the build each step started from (max 1-6), the editor's panels
  (Inspector, Project, Hierarchy, Scene, Game, Console, Lighting, Project Settings, UI Builder, Audio Studio, the
  frames it drew, the scene view's depth probe) against the editor before the move (identical; the 3D views within 1),
  a built player's frame bit for bit, New Frontier's unit tests. The editor's `hidden=1` (never shows a window; needs
  a project on the command line) was added for this. On Vulkan: TestGame's 18 scenes with validation (no messages),
  the editor's same CLI session on a project set to Vulkan (panels identical to OpenGL's, 3D views within 2, the depth
  probe within 1e-6), a built player started on Vulkan by its boot.json (its frame within 2 of OpenGL's), New
  Frontier's 535 tests in a batch editor with `-graphics vulkan` and its Flight scene in the Game view (edit mode
  within 1 of OpenGL). OpenGL's frame times before and after the move (TestGame, 780M, frame trace medians): GPU the
  same (lumen 6.72 / 6.72 ms, vct 8.88 / 8.96), CPU work 0.1-0.2 ms more a frame (the device's state and binding
  layer).
- Notes in later sections written before 2026-11-23 name OpenGL details that are gone: texture units and their
  constants (samplers are given textures by name now), `GL.*` calls, `GLCapabilities` (now `GraphicsCapabilities`),
  `Texture.Handle` / `RenderTexture.Handle` (now `.Gpu`), `GLState`, `ShaderType` (now `ShaderStage`).
