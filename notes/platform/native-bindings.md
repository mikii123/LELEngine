## The engine's own bindings of Vulkan, OpenGL, GLFW, VMA and shaderc (2026-12-31, branch `remove-brutal`)

- The user's ask: no BRUTAL framework any more (its license wants a logo before gameplay and a credit in every game),
  straight to bindings the engine generates itself, with no loss of speed or picture. The engine carries no framework
  under it now: .NET, five sets of bindings of its own, three native libraries built from source (but for GLFW on macOS).
- `LELEngine/Interop/` (all `internal`; the editor sees it through `InternalsVisibleTo`; public raw handles are `IntPtr`):
  - `Vulkan/Generated`, `OpenGL/Generated`: written by `LELEngine.BindingsGenerator`, never by hand;
  - `Vulkan/VulkanLoader.cs`: the system's Vulkan loader (`vulkan-1.dll` from the system folder only, `libvulkan.so.1` or
    `libvulkan.so`, `libvulkan.1.dylib` / MoltenVK) and the function tables made with it. A file of that name next to the
    program is not taken;
  - `Glfw`, `Vma`, `Shaderc`: written by hand from the upstream C headers, only what the engine uses.
- Clean origin: the bindings come from Khronos' registries, the upstream headers and the engine's own calls. Nothing was
  decompiled or copied from the framework they replace; its binaries were only run beside the new ones to compare.

### The generator

    dotnet run --project LELEngine.BindingsGenerator              # writes the generated files
    dotnet run --project LELEngine.BindingsGenerator -- --check   # fails when a committed file is not what it writes
    dotnet run --project LELEngine.BindingsGenerator -- layout-check FOLDER   # a C and a C# program that print every size, offset and value

- `registries.json` pins `vk.xml` (Vulkan-Headers `vulkan-sdk-1.4.370.0`) and `gl.xml` (OpenGL-Registry 6af574a) by URL
  and SHA-256; they are downloaded into an ignored cache. A newer registry: change the entry, run it, read the diff.
- A Vulkan extension the engine wants to use starts with a line in `Vulkan/VulkanScope.cs`, then the generator. The scope
  is Vulkan 1.0-1.3 and those extensions; OpenGL is the 4.6 core profile and three extensions.
- Types: `uint32_t` is `int` (the engine counts in int: the same bits, no change of sign rules in its comparisons),
  `VkDeviceSize`, addresses and `uint64_t` are `ulong` (`WaitFor...` timeouts too), `size_t` `nuint`, `VkBool32` a struct
  that converts to and from `bool`, handles `readonly struct` with one `nint` and `IsNull`. `new VkX()` sets `SType`;
  `default` and `stackalloc` leave it zero.
- Functions are plain `delegate* unmanaged` fields named as in C, in structs in native memory: `Vk->vkCmdDraw(...)`. The
  device's come from `vkGetDeviceProcAddr`, so a call goes straight to the driver. A function the driver has not is null:
  check it for anything beyond the core version the device was asked for.

### The native libraries

- GLFW 3.5.1, VMA 3.5.0 and shaderc v2026.5, unpatched, built from pinned sources (GLFW for macOS is the library of GLFW's
  own release) and committed as three NuGet packages in `LELEngine.Natives/packages` (8.9 MB); `nuget.config` in the root
  adds that folder as a feed (a machine with package source mapping has to map them to it). Building them again, where
  they come from, their SHA-256: `LELEngine.Natives/README.md`. **A rebuild needs a new package version** (NuGet caches by
  version). The Windows files carry the C runtime inside: no Visual C++ redistributable is needed for them.
- shaderc decides the SPIR-V the driver gets. This version makes the same modules, word for word, as the one before it;
  compare a newer one the same way before taking it. It is loaded once and never unloaded (it registers exit handlers).
- `ShaderValidator` uses the same library (it had Silk.NET.Shaderc, whose file was overwritten in the output anyway).
- Platforms: win-x64, linux-x64, osx-arm64, as before.
- GLFW is upstream's now, not RocketWerkz's fork, which had changes of its own in scrolling (trackpads) and macOS
  fullscreen. The mouse wheel on Windows and X11 gives the same events; a trackpad and macOS were not tried.
- Licenses: `LELEngine/Licenses/` (the libraries', the registries' Apache-2.0, OpenTK's MIT for the math) reaches the
  editor, the players and every game build. They are all `.txt`: a build whose context leaves out `*.md` (a project's
  `.dockerignore`) lost OpenTK's while it was one. No `NOTICE.txt`, no logo and no credits line is asked for. A game built
  over a folder of an older engine loses the old notices (`PlayerFiles.RemoveFormerNotices`: the only place that still
  names them).

### Windowing, input and math (from the port off OpenTK, 2026-11-22, and still so)

- `LELEngine/Mathematics`: Vector2 / 3 / 4, Vector2i / 3i / 4i, Matrix3, Matrix4, Quaternion, Color4, MathHelper, Box2i are
  OpenTK 4.9.4's source files (MIT) in the engine's namespace, so every result is bit for bit what it was there; 18
  members that needed types not carried over are gone (conversions to the double and half vectors, Matrix2 transforms).
- `LELEngine/Windowing` on GLFW: `NativeWindow`, `GameWindow` (OpenTK's loop as it was: one core for the loop's thread, 8 ms
  timer period), settings, event args, `MouseState` / `KeyboardState`, `MouseCursor`, `Monitors`, `Joysticks`,
  `GraphicsContext`, `WindowSystem` (starts GLFW; its error callback only logs, a refused context version is the
  constructor's exception). `Keys`, `MouseButton`, `KeyModifiers`, `InputAction` are OpenTK's files: the same names and
  values, so saved input configurations read as before. `NativeWindow.Current` = the window whose context is current on
  the thread (`ShaderCompileThread` shares with it).
- OpenGL is called only by the OpenGL device through `Graphics/OpenGL/OpenGLBackend.cs`, with OpenGL's values under
  OpenTK's names (`Graphics/OpenGL/GLEnums.cs`, internal).
- No monitor at all (2026-12-24: a Windows session whose remote desktop was disconnected): the primary monitor is null
  and asking it for its video mode is an access violation, which no `catch` sees: every window's constructor died there,
  a batch editor's hidden one too. `NativeWindow` checks for it (GLFW's own colour depth and rate, never fullscreen)
  and `Monitors.GetPrimaryMonitor` throws instead (`Screen` answers with the window's size). Checked with a batch
  editor's test runs in such a session; a window shown without a monitor was not tried. Since 2026-12-25 asking such a
  window for fullscreen later (`Screen.fullScreen`, Alt+Enter) leaves it as it is.
- The editor keeps Hexa.NET.ImGui; its backend's window calls go through `Interop/Glfw`. Generated script projects
  reference no assembly of a framework: an existing project's .csproj files are rewritten and its scripts compiled again on
  the next open.

### What changed in behaviour

- A failed `vkCreateInstance`, `vkEnumeratePhysicalDevices`, `vkCreateDevice` or command buffer allocation is an
  `InvalidOperationException` with the same text as before; the fallback to OpenGL is the same.
- A refused global queue priority (`LEL_VULKAN_QUEUE_PRIORITY`) makes the device again without one, as the code always
  meant to: before, the refusal went unnoticed and the process died.
- Messages about a shader whose path has letters beyond ASCII are right on Windows (they came out garbled).
- Members that showed a type of the framework are no longer public: `GraphicsContext`'s constructor and `Window`,
  `MonitorInfo.Handle`, `NativeWindow.Handle`. `WindowPtr` and `Win32Window` are.
- Stack traces leave out `LELEngine.Interop.*` frames where they left out the framework's.

### Verified

Against the commit before (16317b2), RTX 3080 Ti, Windows 10, both APIs, all by programs in hidden windows:

- SPIR-V of 1,745 shader stages identical; 1,148 Vulkan and 807 OpenGL programs link the same; a device test of about 970
  results equal in 12 variants (validation, swapchain instead of DXGI, minimal device, one thread, pipeline libraries,
  fallback to OpenGL, ...). Vulkan calls with every argument compared under the API dump layer: 13 of 15 cases call for call,
  the other two vary between two runs of the old build the same way.
- Pictures: 34 scenes on each API within the old build's own noise (OpenGL's gpudriven0 has a block that deviates in about
  one run of ten, in both builds).
- Speed, five rounds in turn: frame intervals -2.1 to +0.8 %, GPU times -1.1 to +0.4 %, all inside the rounds' spread. The
  first frame on Vulkan came 12 % sooner (about 1,850 fewer methods compiled at the start). shaderc itself takes 2 to
  2.7 % more time than the binary before it. The recording thread's time was read in one run a scene only.
- A game project: 1,368 unit tests with the same results on both engines and APIs (three fail on both), an exported player
  with byte-identical data, its menu and scenes on Vulkan equal to the old engine's but for what hangs on .NET identity
  hashes (the order of independent effect dispatches, `VfxInstance`; a script's own use of `GetHashCode`). The Docker build
  (Linux editor, software OpenGL) passes as before.
- Not checked: macOS, trackpads, real gamepads, several monitors, a DPI other than 100 %, Wayland, visible windows used by
  hand, AMD and Intel GPUs, that project's scenes on OpenGL and its memory.
