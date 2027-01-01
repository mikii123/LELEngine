# Native libraries

GLFW, Vulkan Memory Allocator and shaderc, built from their official sources (but for GLFW on macOS, which is the library
of GLFW's own release) and packed as NuGet packages that hold nothing but
`runtimes/{win-x64,linux-x64,osx-arm64}/native/*` and the licenses.

| Package | Library | Files |
| --- | --- | --- |
| `LELEngine.Native.Glfw` 3.5.1 | GLFW 3.5.1 | `glfw3.dll`, `libglfw3.so`, `libglfw3.dylib` |
| `LELEngine.Native.Vma` 3.5.0 | Vulkan Memory Allocator v3.5.0 | `vma.dll`, `libvma.so`, `libvma.dylib` |
| `LELEngine.Native.Shaderc` 2026.5.0.1 | shaderc v2026.5 | `shaderc_shared.dll`, `libshaderc_shared.so`, `libshaderc_shared.dylib` |

The packages are committed in `packages/`; `nuget.config` in the repository's root adds that folder as a feed next to the
machine's own. .NET finds the files by the names `glfw3`, `vma` and `shaderc_shared` in `DllImport` on every system,
without a resolver: in `runtimes/<rid>/native` of a build (`deps.json` lists them), next to the program in a publish for
one runtime.
A project outside this repository that references `LELEngine.csproj` needs the feed too (its own `nuget.config`, or
`RestoreAdditionalProjectSources`): restore reads the configuration of the project being restored.
A machine whose own NuGet configuration maps packages to sources (`packageSourceMapping`) has to map these three to the
feed, or restore leaves it out and fails with NU1101. In that `packageSourceMapping`, next to what is there:

```xml
<packageSource key="LELEngine.Natives">
  <package pattern="LELEngine.Native.*" />
</packageSource>
```

## Building again

`versions.env` holds every pinned version: upstream tags and commits, the tools' downloads with their SHA-256, the
packages' versions. It takes Windows with the C++ toolset it names (x64), PowerShell 7, git, Python 3, the .NET SDK and
Docker.

```powershell
$work = "$env:TEMP/lelengine-natives"
./build-windows.ps1 -WorkDir $work
docker build --platform linux/amd64 --target linux --output "type=local,dest=$work/out/linux-x64" .
docker build --platform linux/amd64 --target macos --output "type=local,dest=$work/out/osx-arm64" .
python scripts/licenses.py $work   # when an upstream version changed: licenses/*.txt
./pack.ps1 -WorkDir $work          # only one of them: -Library Shaderc
```

The compilers take every processor. `$env:CMAKE_BUILD_PARALLEL_LEVEL = 8` limits them on Windows,
`--build-arg CMAKE_BUILD_PARALLEL_LEVEL=8` in the Linux image. On 8 of 16 threads of a busy machine the Windows build took 3
minutes and the Linux one 6; the last step of the Linux one, shaderc's link, runs on one thread.

The engine ships the licenses from its own folder: a changed one goes to `LELEngine/Licenses` too (shaderc's and
SPIRV-Tools' are the one `Apache-2.0.txt` there), the versions to its `THIRD-PARTY-NOTICES.txt`.

`pack.ps1` first runs `scripts/check.py`: every function the upstream headers declare for a platform is exported and
nothing else, only system libraries are asked for, the signatures of the macOS files match their contents.

**A rebuild needs a new package version.** NuGet caches packages by version, so a machine that restored the old package
keeps it. A rebuild of the same upstream version gets a fourth number (`GLFW_PACKAGE=3.5.1.1` in `versions.env`, and the
same in the project files that reference it); delete the old `.nupkg`.

## Where they come from

| Source | Tag | Commit |
| --- | --- | --- |
| https://github.com/glfw/glfw | 3.5.1 | `d9d6f0f1f967807ffade6598ea9a631ebaf37a56` |
| https://github.com/GPUOpen-LibrariesAndSDKs/VulkanMemoryAllocator | v3.5.0 | `0f1a757da579831283413295cc7f3b47eb521c77` |
| https://github.com/KhronosGroup/Vulkan-Headers (for VMA) | vulkan-sdk-1.4.370.0 | `ca4ece43971296ea761ab4d80425b2bdc142db71` |
| https://github.com/google/shaderc | v2026.5 | `a990be083b48bd2357fe0c2db553ca92ac125494` |
| https://github.com/KhronosGroup/glslang (shaderc's DEPS) | 16.7.0 | `d1af4663be4afac702c852479b233a93272165b9` |
| https://github.com/KhronosGroup/SPIRV-Tools (shaderc's DEPS) | v2026.5 + 1 | `bae21b0eccf2959ae63addd37723403a30eb1070` |
| https://github.com/KhronosGroup/SPIRV-Headers (shaderc's DEPS) | | `fb1379425b16e58dcbdda7be0f8604a7f5cdce78` |

No source is patched. VMA's file is `vma/vma.cpp`, which includes `vk_mem_alloc.h` with its implementation, exports its
functions and leaves Vulkan's to the caller (`VmaVulkanFunctions::vkGetInstanceProcAddr` and `vkGetDeviceProcAddr`).

| Platform | Compiler | Options |
| --- | --- | --- |
| win-x64 | MSVC 19.29.30159 (toolset 14.29.30133), Windows SDK 10.0.19041.0 | `/O2 /Ob2 /DNDEBUG /MT /Brepro`: the C runtime is inside, no Visual C++ redistributable |
| win-x64: shaderc | the same | `/O2 /Ob3 /GL /Gw /Gy /DNDEBUG /MT /Brepro`, linked with `/LTCG` |
| linux-x64 | GCC 10.2.1, glibc 2.31 (Debian 11, image and packages pinned) | `-O3 -DNDEBUG`, libstdc++ and libgcc inside, stripped; GLFW with X11 and Wayland |
| linux-x64: shaderc | the same | also `-flto -fno-fat-lto-objects`, its static libraries through `gcc-ar` and `gcc-ranlib` |
| osx-arm64: VMA, shaderc | Zig 0.14.1 (clang 19), target `aarch64-macos.11.0` | `-O3 -DNDEBUG`, libc++ inside, stripped |
| osx-arm64: GLFW | GLFW's own release archive, `lib-arm64/libglfw.3.dylib` | renamed to `libglfw3.dylib`, contents untouched |

CMake 3.31.10 and Ninja 1.13.2 on all of them. The Windows files need nothing but `KERNEL32`, `USER32`, `GDI32` and
`SHELL32`, the Linux files only glibc's own libraries (2.29 or later). The macOS files are signed ad hoc: Zig signs what it
links, GLFW's file keeps the signature it came with (a signature covers the contents, not the file's name). Zig's linker
has no way to hide the weak `operator new` and `delete` of the C++ runtime it links in, so those two files export them.

Building again gives the same files, bit by bit: the Linux and macOS ones always, the Windows ones in the same folder. In
another folder `shaderc_shared.dll` has the same functions in the same order and some of its data in another one (MSVC names
what is in an anonymous namespace after the source's path). The `.nupkg` files hold the files' dates, so they differ.

## SHA-256

| File | SHA-256 |
| --- | --- |
| `win-x64/glfw3.dll` | `9782a804c80a853063556480b6573254aceeec6ec100aa60cf3a35ab965b3c9b` |
| `win-x64/shaderc_shared.dll` | `7d5a2fd792c4012e27e5fcd9dd4efa2ebb9e3a674167d4eaad36d45997754777` |
| `win-x64/vma.dll` | `2955f4f1213831f8387e220cd9c4d1e9e2dd89abafa85262a3fe577e8713813c` |
| `linux-x64/libglfw3.so` | `045258e0f6530accc088d82244e479b0b209e81ac86429470187331b8373bc65` |
| `linux-x64/libshaderc_shared.so` | `e67728b0836e22542aa3029dccc05a2d509f102fae006fedb468b86a81f7674f` |
| `linux-x64/libvma.so` | `791e56b56085f798c4d04cd5e315a4b6b7bf5b23df41ed264b04e3d7603efbca` |
| `osx-arm64/libglfw3.dylib` | `6e976c136ba7e40d4ffb39e8749b5cfbf754836a56e3d323b813af9ddd30f419` |
| `osx-arm64/libshaderc_shared.dylib` | `5607799b0c99515653c1e44823b410f4c9eda3c21c113ea8259845170ed251e0` |
| `osx-arm64/libvma.dylib` | `0f91c876d8f136b662002d295287e76ef4d470b1d0c50c21f72471635c60dfdd` |

## Changing shaderc

shaderc decides the SPIR-V the driver gets, so another version can change a picture or the speed of a shader. v2026.5 was
chosen because it makes the same SPIR-V, word for word, as the version the engine had before it: 1,745 stages of the
engine's and a project's shaders with the options of `VulkanProgram.Compile`, on Windows and on Linux. Compare a new version the
same way before taking it. The library registers exit handlers in the process: it is loaded once and never unloaded.

Its speed is the options' (2027-01-01, processor time a stage against the file the engine had before 2026.5.0, the same
stages in turns in one process):

| | Windows | Linux |
| --- | --- | --- |
| 2026.5.0: `/O2 /Ob2`; `-O3` | 1.8 % more (1.9 to 2.7 % in six runs the day before) | 3.9 % less |
| 2026.5.0.1: `/O2 /Ob3 /GL /Gw /Gy`, `/LTCG`; `-O3 -flto` | 1.7 % less | 7.3 % less |

It is paid only where a program is compiled, not where the shader cache has it. Both make the same SPIR-V word for word and
the same error texts (384 refused of 436 broken stages). macOS has no such build and was not measured. A profile guided build is not used: it
would need a profile made again with every version.
