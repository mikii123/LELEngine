cmake_minimum_required(VERSION 3.22)

project(vma CXX)

# VMA_DIR and VULKAN_HEADERS_DIR: the checkouts of Vulkan Memory Allocator and Vulkan-Headers.
add_library(vma SHARED vma.cpp)
target_include_directories(vma PRIVATE "${VMA_DIR}/include" "${VULKAN_HEADERS_DIR}/include")
target_compile_features(vma PRIVATE cxx_std_17)
set_target_properties(vma PROPERTIES CXX_EXTENSIONS OFF CXX_VISIBILITY_PRESET hidden VISIBILITY_INLINES_HIDDEN ON)

if (LINUX)
	target_link_options(vma PRIVATE "-Wl,--version-script=${CMAKE_CURRENT_SOURCE_DIR}/vma.map")
	set_target_properties(vma PROPERTIES LINK_DEPENDS "${CMAKE_CURRENT_SOURCE_DIR}/vma.map")
endif()
