using System.Runtime.InteropServices;
using LELEngine.Interop.Vulkan;

namespace LELEngine.Interop.Vma
{
	/// <summary>
	///     The Vulkan Memory Allocator's functions that the engine uses (VMA 3.5, written after vk_mem_alloc.h), named as in
	///     C. Pointers to the results that a caller does not want may be null where the header lets them (pAllocationInfo).
	/// </summary>
	internal static unsafe class Vma
	{
		/// <summary>vma.dll, libvma.so, libvma.dylib.</summary>
		private const string Library = "vma";

		/// <summary>
		///     Makes the allocator of a device. The library is linked to no Vulkan loader: it gets its functions through these
		///     two, of the loader the device was made with.
		/// </summary>
		/// <param name="info">Its <see cref="VmaAllocatorCreateInfo.VulkanFunctions" /> is set here.</param>
		public static VkResult CreateAllocator(VmaAllocatorCreateInfo info, nint getInstanceProcAddr, nint getDeviceProcAddr, out VmaAllocator allocator)
		{
			VmaVulkanFunctions functions = new VmaVulkanFunctions
			{
				vkGetInstanceProcAddr = getInstanceProcAddr,
				vkGetDeviceProcAddr = getDeviceProcAddr
			};
			// Read and copied during the call.
			info.VulkanFunctions = &functions;
			VmaAllocator made = default;
			VkResult result = vmaCreateAllocator(&info, &made);
			allocator = made;
			return result;
		}

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern VkResult vmaCreateAllocator(VmaAllocatorCreateInfo* createInfo, VmaAllocator* allocator);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void vmaDestroyAllocator(VmaAllocator allocator);

		/// <summary>Writes one budget per memory heap of the GPU (at most 16).</summary>
		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void vmaGetHeapBudgets(VmaAllocator allocator, VmaBudget* budgets);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern VkResult vmaAllocateMemory(VmaAllocator allocator, VkMemoryRequirements* requirements, VmaAllocationCreateInfo* createInfo, VmaAllocation* allocation,
			VmaAllocationInfo* allocationInfo);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void vmaFreeMemory(VmaAllocator allocator, VmaAllocation allocation);

		/// <summary>Makes what the GPU wrote visible to the CPU (nothing to do for coherent memory). The size may be VK_WHOLE_SIZE.</summary>
		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern VkResult vmaInvalidateAllocation(VmaAllocator allocator, VmaAllocation allocation, ulong offset, ulong size);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern VkResult vmaBindImageMemory2(VmaAllocator allocator, VmaAllocation allocation, ulong allocationLocalOffset, VkImage image, void* next);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern VkResult vmaCreateBuffer(VmaAllocator allocator, VkBufferCreateInfo* bufferCreateInfo, VmaAllocationCreateInfo* allocationCreateInfo, VkBuffer* buffer,
			VmaAllocation* allocation, VmaAllocationInfo* allocationInfo);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void vmaDestroyBuffer(VmaAllocator allocator, VkBuffer buffer, VmaAllocation allocation);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern VkResult vmaCreateImage(VmaAllocator allocator, VkImageCreateInfo* imageCreateInfo, VmaAllocationCreateInfo* allocationCreateInfo, VkImage* image,
			VmaAllocation* allocation, VmaAllocationInfo* allocationInfo);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void vmaDestroyImage(VmaAllocator allocator, VkImage image, VmaAllocation allocation);
	}
}
