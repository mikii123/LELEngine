#!/bin/bash
# Downloads what versions.env pins into /src (checkouts by commit) and /tools (archives checked by SHA-256).
set -euo pipefail
. /natives/versions.env

source_at() # name url commit
{
	git init -q "/src/$1"
	git -C "/src/$1" fetch -q --depth 1 "$2" "$3"
	git -C "/src/$1" -c advice.detachedHead=false checkout -q FETCH_HEAD
	test "$(git -C "/src/$1" rev-parse HEAD)" = "$3"
}

archive() # url sha256 file
{
	curl -fsSL --retry 5 -o "$3" "$1"
	echo "$2  $3" | sha256sum -c -
}

mkdir -p /src /tools/cmake /tools/ninja /tools/zig /tools/glfw-macos
source_at glfw "$GLFW_URL" "$GLFW_COMMIT"
source_at vma "$VMA_URL" "$VMA_COMMIT"
source_at vulkan-headers "$VULKAN_HEADERS_URL" "$VULKAN_HEADERS_COMMIT"
source_at shaderc "$SHADERC_URL" "$SHADERC_COMMIT"
source_at glslang "$GLSLANG_URL" "$GLSLANG_COMMIT"
source_at spirv-tools "$SPIRV_TOOLS_URL" "$SPIRV_TOOLS_COMMIT"
source_at spirv-headers "$SPIRV_HEADERS_URL" "$SPIRV_HEADERS_COMMIT"

archive "$CMAKE_LINUX_URL" "$CMAKE_LINUX_SHA256" /tmp/cmake.tar.gz
tar -xzf /tmp/cmake.tar.gz -C /tools/cmake --strip-components 1
archive "$NINJA_LINUX_URL" "$NINJA_LINUX_SHA256" /tmp/ninja.zip
unzip -q /tmp/ninja.zip -d /tools/ninja
archive "$ZIG_LINUX_URL" "$ZIG_LINUX_SHA256" /tmp/zig.tar.xz
tar -xJf /tmp/zig.tar.xz -C /tools/zig --strip-components 1
archive "$GLFW_MACOS_URL" "$GLFW_MACOS_SHA256" /tmp/glfw-macos.zip
unzip -q /tmp/glfw-macos.zip -d /tools/glfw-macos
rm /tmp/cmake.tar.gz /tmp/ninja.zip /tmp/zig.tar.xz /tmp/glfw-macos.zip
