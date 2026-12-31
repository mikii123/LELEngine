# Cross-compiles for macOS on Apple silicon with Zig's clang, linker and macOS headers.
set(CMAKE_SYSTEM_NAME Darwin)
set(CMAKE_SYSTEM_PROCESSOR arm64)
set(CMAKE_C_COMPILER /tools/bin/zig-cc)
set(CMAKE_CXX_COMPILER /tools/bin/zig-c++)
set(CMAKE_AR /tools/bin/zig-ar)
set(CMAKE_RANLIB /tools/bin/zig-ranlib)
set(CMAKE_INSTALL_NAME_TOOL /bin/true)
# The target and the oldest macOS are in the compiler wrappers.
set(CMAKE_OSX_SYSROOT "")
set(CMAKE_OSX_ARCHITECTURES "")
set(CMAKE_OSX_DEPLOYMENT_TARGET "")
# The libraries are named @rpath/<file>, not by the folder they were built in.
set(CMAKE_INSTALL_NAME_DIR "@rpath")
set(CMAKE_BUILD_WITH_INSTALL_NAME_DIR ON)
set(CMAKE_FIND_ROOT_PATH_MODE_LIBRARY ONLY)
set(CMAKE_FIND_ROOT_PATH_MODE_INCLUDE ONLY)
