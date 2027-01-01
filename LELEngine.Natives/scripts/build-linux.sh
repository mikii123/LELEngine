#!/bin/bash
# Builds libglfw3.so, libvma.so and libshaderc_shared.so into /out (inside the Dockerfile's linux-build stage).
# Release (-O3), the C++ runtime linked in, only the libraries' own functions exported, no symbols left in the files.
set -euo pipefail
export PATH=/tools/cmake/bin:/tools/ninja:$PATH
export SOURCE_DATE_EPOCH=0
common=(-G Ninja -DCMAKE_BUILD_TYPE=Release)
map="-Wl,-O1,--as-needed,-z,relro,-z,now"
mkdir -p /out

cmake -S /src/glfw -B /build/glfw "${common[@]}" -DBUILD_SHARED_LIBS=ON -DCMAKE_SHARED_LINKER_FLAGS="$map" \
	-DGLFW_BUILD_X11=ON -DGLFW_BUILD_WAYLAND=ON \
	-DGLFW_BUILD_EXAMPLES=OFF -DGLFW_BUILD_TESTS=OFF -DGLFW_BUILD_DOCS=OFF -DGLFW_INSTALL=OFF
cmake --build /build/glfw --target glfw

runtime="-static-libstdc++ -static-libgcc"
cmake -S /natives/vma -B /build/vma "${common[@]}" -DCMAKE_SHARED_LINKER_FLAGS="$map $runtime" \
	-DVMA_DIR=/src/vma -DVULKAN_HEADERS_DIR=/src/vulkan-headers
cmake --build /build/vma --target vma

# shaderc is the one library whose own speed is waited for (every program that is not in the shader cache), so it is
# optimized as a whole at link time. Its static libraries hold GCC's intermediate code, which only gcc-ar and gcc-ranlib index.
cmake -S /src/shaderc -B /build/shaderc "${common[@]}" \
	-DCMAKE_C_FLAGS_RELEASE="-O3 -DNDEBUG -flto -fno-fat-lto-objects" -DCMAKE_CXX_FLAGS_RELEASE="-O3 -DNDEBUG -flto -fno-fat-lto-objects" \
	-DCMAKE_AR=/usr/bin/gcc-ar -DCMAKE_RANLIB=/usr/bin/gcc-ranlib \
	-DCMAKE_SHARED_LINKER_FLAGS="$map $runtime -flto -O3 -Wl,--version-script=/natives/shaderc/shaderc.map" \
	-DSHADERC_GLSLANG_DIR=/src/glslang -DSHADERC_SPIRV_TOOLS_DIR=/src/spirv-tools -DSHADERC_SPIRV_HEADERS_DIR=/src/spirv-headers \
	-DSHADERC_SKIP_TESTS=ON -DSHADERC_SKIP_EXAMPLES=ON -DSHADERC_SKIP_EXECUTABLES=ON \
	-DSHADERC_SKIP_COPYRIGHT_CHECK=ON -DSPIRV_SKIP_EXECUTABLES=ON -DENABLE_GLSLANG_BINARIES=OFF
cmake --build /build/shaderc --target shaderc_shared

cp -L /build/glfw/src/libglfw.so /out/libglfw3.so
cp -L /build/vma/libvma.so /out/libvma.so
cp -L /build/shaderc/libshaderc/libshaderc_shared.so /out/libshaderc_shared.so
strip --strip-unneeded /out/*.so
chmod 644 /out/*.so
gcc --version | head -1
for library in /out/*.so; do
	echo "== $library"
	readelf -d "$library" | grep -E 'NEEDED|SONAME|RPATH|RUNPATH' || true
	readelf -V "$library" | grep -oE '(GLIBC|GLIBCXX|CXXABI|GCC)_[0-9.]+' | sort -uV | tr '\n' ' '; echo
done
sha256sum /out/*.so
