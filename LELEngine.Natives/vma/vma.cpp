// The Vulkan Memory Allocator (vk_mem_alloc.h) as a shared library with its C functions exported under their own names.
// It links to no Vulkan library: Vulkan's functions come from the vkGetInstanceProcAddr and vkGetDeviceProcAddr the
// caller passes in VmaVulkanFunctions.

#if defined(_WIN32)
	#define WIN32_LEAN_AND_MEAN
	#define NOMINMAX
	// vmaGetMemoryWin32Handle and vmaGetMemoryWin32Handle2.
	#define VK_USE_PLATFORM_WIN32_KHR
	#define VMA_CALL_PRE __declspec(dllexport)
#else
	#define VMA_CALL_PRE __attribute__((visibility("default")))
#endif

#define VMA_STATIC_VULKAN_FUNCTIONS 0
#define VMA_DYNAMIC_VULKAN_FUNCTIONS 1
#define VMA_IMPLEMENTATION
#include <vk_mem_alloc.h>
