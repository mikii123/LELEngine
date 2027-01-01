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
  own release) and committed as three NuGet packages in `LELEngine.Natives/packages` (about 8 MB); `nuget.config` in the root
  adds that folder as a feed (a machine with package source mapping has to map them to it). Building them again, where
  they come from, their SHA-256: `LELEngine.Natives/README.md`. **A rebuild needs a new package version** (NuGet caches by
  version). The Windows files carry the C runtime inside: no Visual C++ redistributable is needed for them.
- shaderc decides the SPIR-V the driver gets. This version makes the same modules, word for word, as the one before it;
  compare a newer one the same way before taking it. It is loaded once and never unloaded (it registers exit handlers).
  Built as a whole at link time since package 2026.5.0.1 (2027-01-01): Windows `/O2 /Ob3 /GL /Gw /Gy` with `/LTCG`, Linux
  `-O3 -flto`. Processor time a stage against the file the engine had before its own builds: 1.7 % less on Windows (2026.5.0:
  1.8 % more), 7.3 % less on Linux (one short race each). A profile guided build would win about 5 % more, but it needs its
  profile committed and made again with every version.
- `ShaderValidator` uses the same library (it had Silk.NET.Shaderc, whose file was overwritten in the output anyway).
- Platforms: win-x64, linux-x64, osx-arm64, as before.
- GLFW is upstream's now, not RocketWerkz's fork, which had changes of its own in scrolling (trackpads) and macOS
  fullscreen (it kept the desktop's video mode; upstream may switch a Retina display to another one). Wheel messages of
  any size give the same events on Windows in both; a trackpad and macOS were not tried.
- GLFW takes Vulkan's functions from the loader `VulkanLoader` loaded (`glfwInitVulkanLoader`), at its first use of Vulkan, so
  an OpenGL run loads none. Windows get `ScaleFramebuffer` 0: the engine draws at the window's size, and with GLFW's default
  a scaled Wayland or macOS display showed the picture in a part of the window (weston at scale 2: a 640x360 window had a
  1280x720 framebuffer). Drawing at the display's own pixels there would be a feature of its own.
- Licenses: `LELEngine/Licenses/` (the libraries', the registries' Apache-2.0, OpenTK's MIT for the math) reaches the
  editor and the players; a game build takes only what has to go with a game ("Notices in a build" in
  `notes/platform/player-build.md`). They are all `.txt`: a build whose context leaves out `*.md` (a project's
  `.dockerignore`) lost OpenTK's while it was one. No `NOTICE.txt`, no logo and no credits line is asked for. A game built
  over a folder of an older engine loses the old notices (`PlayerFiles.RemoveStaleNotices`: `PlayerFiles` is the only
  place that still names them).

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

### After the change: what was made better (2027-01-01)

The user's ask: look at what the old framework did better and improve. It had two things: the macOS video mode above and a
Windows shaderc about 2 % faster than our first one. The rest was found in the engine itself on the way:

- A game starts sooner: an exported game's first frame came 15 to 17 % earlier in two heavy scenes (5.3 -> 4.5 s, 6.5 -> 5.4 s;
  three rounds in turn; 9 % in six noisier rounds).
  - Serialized fields (`FieldAccessor`): `Read` / `Write` go by reflection for the first 32 uses, then by a delegate compiled
    on a pool thread. Compiling two expression trees a field took longer than all the uses most fields ever get. `Get` / `Set`
    compile at once: only for a caller that keeps the delegate. Fields of structs stay with reflection.
  - Every program goes through the program binary cache, the built-in ones and those nothing used yet too
    (`ShaderProgram.FinishUnusedBuild`, one a frame, when the driver is done with it): a second start compiles no GLSL.
  - The published player and a game's scripts are compiled ahead of time with `--opt-cross-module:*` and
    `--non-local-generics-module:*` (.NET's generics over our own structs). Never `--inputbubble`, which checks nothing.
  - A call through a function pointer inside a `try` with a `catch`, or on a path that only throws, keeps the whole method from
    being compiled ahead of time (`GetCookieForPInvokeCalliSig` in `crossgen2 --verbose`): such calls are methods of their own.
- Portability drivers (MoltenVK's kind, `VulkanDevicePortability.cs`): when the loader answers ERROR_INCOMPATIBLE_DRIVER and
  offers VK_KHR_portability_enumeration, the instance is made again with it; VK_KHR_portability_subset is enabled when the GPU
  lists it (by name: the registry marks it disabled). To try it anywhere: copy the driver's manifest, add
  `"is_portability_driver": true`, point `VK_DRIVER_FILES` at it. Never run on a Mac.
- Memory numbers (`LEL_VULKAN_STATS`, the play sessions' VRAM column) come from the driver (VK_EXT_memory_budget). VMA's own
  estimate knew only its blocks and took 80 % of a heap as the budget. VMA is not told of the extension: its flag changes
  how it allocates. Do not compare sessions recorded before with new ones.
- Zooms and scrolling follow the wheel's amount (factor ^ amount), not its sign: a touchpad sends a notch in many parts, and
  each was a full step. `ScrollView` takes the horizontal amount too.
- Full screen in a chosen resolution (2027-01-01; before, `Screen.SetResolution` in full screen always ended in the desktop's
  mode, with the old framework too): `NativeWindow.FullscreenSize` is the mode the window asks for, null the desktop's. GLFW
  takes the closest mode and, of its refresh rates, the closest to the desktop's. From one mode to another the display changes
  once. The desktop's mode comes back when the window leaves full screen, is minimized or loses the focus, and when the
  process ends or is killed.
  - `PlayerPrefs` keep it apart from the window's size (`Screen.FullScreenWidth` / `FullScreenHeight` beside `Screen.Width` /
    `Height`): with one size for both, a small window that went full screen would come back as a small display mode at the
    next start. What was saved before counts as the window's size. The desktop's own size is saved as no choice, so another
    display is not forced into it. The player opens its window in the mode at once.
  - Seen on a 3440x1440 display at 95 Hz: 1920x1080, 2560x1440, a size no mode has, Alt+Tab, minimize, a killed process, Vulkan
    and OpenGL, 95 frames a second under vsync in each. Not tried: several displays, Linux, macOS, AMD and Intel.
- Left as ideas: newer gamepad mappings (SDL_GameControllerDB), the editor at a display scale over 100 %, VK_EXT_device_fault in the
  message of a lost device, names on Vulkan objects.

### Verified

Against the commit before (16317b2), RTX 3080 Ti, Windows 10, both APIs, all by programs in hidden windows:

- SPIR-V of 1,745 shader stages identical; 1,148 Vulkan and 807 OpenGL programs link the same; a device test of about 970
  results equal in 12 variants (validation, swapchain instead of DXGI, minimal device, one thread, pipeline libraries,
  fallback to OpenGL, ...). Vulkan calls with every argument compared under the API dump layer: 13 of 15 cases call for call,
  the other two vary between two runs of the old build the same way.
- Pictures: 34 scenes on each API within the old build's own noise (OpenGL's gpudriven0 has a block that deviates in about
  one run of ten, in both builds).
- Speed, five rounds in turn: frame intervals -2.1 to +0.8 %, GPU times -1.1 to +0.4 %, all inside the rounds' spread. The
  first frame on Vulkan came 12 % sooner (about 1,850 fewer methods compiled at the start). The
  recording thread's time was read in one run a scene only.
- A game project on the new bindings alone: an exported player with byte-identical data, its menu and nine scenes on Vulkan
  and OpenGL equal to the old engine's pictures, nearly all bit for bit, the rest as two runs of the old engine differ (.NET
  identity hashes: the order of independent effect dispatches, scripts that use `GetHashCode`). The Docker build (Linux editor,
  software OpenGL) passed; it was not run again with the improvements.
- With the improvements: 1,372 unit tests on both APIs (three audio tests fail on the old engine too), three scenes on Vulkan
  and one on OpenGL (equal but for lines whose phase a script takes from a hash code), every check of the engine named above
  again, the device test on Linux (Mesa, Vulkan and OpenGL) equal to the old engine's. Frame times and memory the same: a
  heavy scene's frames in six rounds within 2 %, where single runs of one build differ by 15 %.
- Not checked: macOS, trackpads, real gamepads, several monitors, a DPI other than 100 %, a real Wayland desktop, visible
  windows used by hand, AMD and Intel GPUs.
