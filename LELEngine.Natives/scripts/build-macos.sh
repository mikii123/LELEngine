#!/bin/bash
# Builds libvma.dylib and libshaderc_shared.dylib for Apple silicon into /out with Zig (inside the Dockerfile's
# macos-build stage) and takes libglfw3.dylib out of GLFW's own release. Zig's linker signs what it links ad hoc; the
# files are not changed after that. GLFW's file is only renamed (its signature covers the contents, not the name).
set -euo pipefail
. /natives/versions.env
export PATH=/tools/cmake/bin:/tools/ninja:$PATH
export SOURCE_DATE_EPOCH=0
mkdir -p /out /tools/bin

wrapper() # name zig-arguments
{
	printf '#!/bin/sh\nexec /tools/zig/zig %s "$@"\n' "$2" > "/tools/bin/$1"
	chmod +x "/tools/bin/$1"
}
wrapper zig-cc "cc -target aarch64-macos.$MACOS_MINIMUM"
wrapper zig-c++ "c++ -target aarch64-macos.$MACOS_MINIMUM"
wrapper zig-ar ar
wrapper zig-ranlib ranlib

common=(-G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_TOOLCHAIN_FILE=/natives/zig-toolchain.cmake
	-DCMAKE_CXX_VISIBILITY_PRESET=hidden -DCMAKE_C_VISIBILITY_PRESET=hidden -DCMAKE_VISIBILITY_INLINES_HIDDEN=ON
	"-DCMAKE_SHARED_LINKER_FLAGS=-Wl,-dead_strip -s")

cmake -S /natives/vma -B /build/vma "${common[@]}" -DVMA_DIR=/src/vma -DVULKAN_HEADERS_DIR=/src/vulkan-headers
cmake --build /build/vma --target vma

cmake -S /src/shaderc -B /build/shaderc "${common[@]}" \
	-DSHADERC_GLSLANG_DIR=/src/glslang -DSHADERC_SPIRV_TOOLS_DIR=/src/spirv-tools -DSHADERC_SPIRV_HEADERS_DIR=/src/spirv-headers \
	-DSHADERC_SKIP_TESTS=ON -DSHADERC_SKIP_EXAMPLES=ON -DSHADERC_SKIP_EXECUTABLES=ON \
	-DSHADERC_SKIP_COPYRIGHT_CHECK=ON -DSHADERC_ENABLE_WERROR_COMPILE=OFF -DSPIRV_SKIP_EXECUTABLES=ON -DSPIRV_WERROR=OFF \
	-DENABLE_GLSLANG_BINARIES=OFF
cmake --build /build/shaderc --target shaderc_shared

cp -L /tools/glfw-macos/glfw-*/lib-arm64/libglfw.3.dylib /out/libglfw3.dylib
cp -L /build/vma/libvma.dylib /out/libvma.dylib
cp -L /build/shaderc/libshaderc/libshaderc_shared.dylib /out/libshaderc_shared.dylib
chmod 644 /out/*.dylib
sha256sum /out/*.dylib
