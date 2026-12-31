using System;
using System.Runtime.InteropServices;
using LELEngine.Interop.Vulkan;

namespace LELEngine.Interop.Vma
{
	/// <summary>The allocator of a device's memory (<c>VmaAllocator</c>).</summary>
	internal readonly struct VmaAllocator : IEquatable<VmaAllocator>
	{
		public nint Handle { get; }

		public VmaAllocator(nint handle)
		{
			Handle = handle;
		}

		public bool IsNull => Handle == 0;

		public bool Equals(VmaAllocator other) => Handle == other.Handle;
		public override bool Equals(object obj) => obj is VmaAllocator other && Equals(other);
		public override int GetHashCode() => Handle.GetHashCode();
		public static bool operator ==(VmaAllocator left, VmaAllocator right) => left.Handle == right.Handle;
		public static bool operator !=(VmaAllocator left, VmaAllocator right) => left.Handle != right.Handle;
	}

	/// <summary>A piece of memory given out by the allocator (<c>VmaAllocation</c>); null: none, which may be freed.</summary>
	internal readonly struct VmaAllocation : IEquatable<VmaAllocation>
	{
		public nint Handle { get; }

		public VmaAllocation(nint handle)
		{
			Handle = handle;
		}

		public bool IsNull => Handle == 0;

		public bool Equals(VmaAllocation other) => Handle == other.Handle;
		public override bool Equals(object obj) => obj is VmaAllocation other && Equals(other);
		public override int GetHashCode() => Handle.GetHashCode();
		public static bool operator ==(VmaAllocation left, VmaAllocation right) => left.Handle == right.Handle;
		public static bool operator !=(VmaAllocation left, VmaAllocation right) => left.Handle != right.Handle;
	}

	/// <summary>Memory blocks set apart for some allocations (<c>VmaPool</c>); null: the allocator's own.</summary>
	internal readonly struct VmaPool : IEquatable<VmaPool>
	{
		public nint Handle { get; }

		public VmaPool(nint handle)
		{
			Handle = handle;
		}

		public bool IsNull => Handle == 0;

		public bool Equals(VmaPool other) => Handle == other.Handle;
		public override bool Equals(object obj) => obj is VmaPool other && Equals(other);
		public override int GetHashCode() => Handle.GetHashCode();
		public static bool operator ==(VmaPool left, VmaPool right) => left.Handle == right.Handle;
		public static bool operator !=(VmaPool left, VmaPool right) => left.Handle != right.Handle;
	}

	/// <summary><c>VmaAllocatorCreateFlagBits</c>.</summary>
	[Flags]
	internal enum VmaAllocatorCreateFlags
	{
		None = 0,
		ExternallySynchronizedBit = 0x00000001,
		KHRDedicatedAllocationBit = 0x00000002,
		KHRBindMemory2Bit = 0x00000004,
		EXTMemoryBudgetBit = 0x00000008,
		AMDDeviceCoherentMemoryBit = 0x00000010,
		BufferDeviceAddressBit = 0x00000020,
		EXTMemoryPriorityBit = 0x00000040,
		KHRMaintenance4Bit = 0x00000080,
		KHRMaintenance5Bit = 0x00000100,
		KHRExternalMemoryWin32Bit = 0x00000200,
		KHRExtendedFlagsBit = 0x00000400
	}

	/// <summary><c>VmaAllocationCreateFlagBits</c>.</summary>
	[Flags]
	internal enum VmaAllocationCreateFlags
	{
		None = 0,
		DedicatedMemoryBit = 0x00000001,
		NeverAllocateBit = 0x00000002,
		MappedBit = 0x00000004,
		UserDataCopyStringBit = 0x00000020,
		UpperAddressBit = 0x00000040,
		DontBindBit = 0x00000080,
		WithinBudgetBit = 0x00000100,
		CanAliasBit = 0x00000200,
		HostAccessSequentialWriteBit = 0x00000400,
		HostAccessRandomBit = 0x00000800,
		HostAccessAllowTransferInsteadBit = 0x00001000,
		StrategyMinMemoryBit = 0x00010000,
		StrategyMinTimeBit = 0x00020000,
		StrategyMinOffsetBit = 0x00040000
	}

	/// <summary><c>VmaMemoryUsage</c>: with <see cref="Auto" /> the allocator chooses the memory type by the resource's usage and the host access flags.</summary>
	internal enum VmaMemoryUsage
	{
		Unknown = 0,
		GpuOnly = 1,
		CpuOnly = 2,
		CpuToGpu = 3,
		GpuToCpu = 4,
		CpuCopy = 5,
		GpuLazilyAllocated = 6,
		Auto = 7,
		AutoPreferDevice = 8,
		AutoPreferHost = 9
	}

	/// <summary>
	///     <c>VmaVulkanFunctions</c>: the Vulkan functions the allocator calls. The library is built to load them itself:
	///     only the first two are needed, those left null it asks them for.
	/// </summary>
	[StructLayout(LayoutKind.Sequential)]
	internal struct VmaVulkanFunctions
	{
		public nint vkGetInstanceProcAddr;
		public nint vkGetDeviceProcAddr;
		public nint vkGetPhysicalDeviceProperties;
		public nint vkGetPhysicalDeviceMemoryProperties;
		public nint vkAllocateMemory;
		public nint vkFreeMemory;
		public nint vkMapMemory;
		public nint vkUnmapMemory;
		public nint vkFlushMappedMemoryRanges;
		public nint vkInvalidateMappedMemoryRanges;
		public nint vkBindBufferMemory;
		public nint vkBindImageMemory;
		public nint vkGetBufferMemoryRequirements;
		public nint vkGetImageMemoryRequirements;
		public nint vkCreateBuffer;
		public nint vkDestroyBuffer;
		public nint vkCreateImage;
		public nint vkDestroyImage;
		public nint vkCmdCopyBuffer;
		public nint vkGetBufferMemoryRequirements2KHR;
		public nint vkGetImageMemoryRequirements2KHR;
		public nint vkBindBufferMemory2KHR;
		public nint vkBindImageMemory2KHR;
		public nint vkGetPhysicalDeviceMemoryProperties2KHR;
		public nint vkGetDeviceBufferMemoryRequirements;
		public nint vkGetDeviceImageMemoryRequirements;
		public nint vkGetMemoryWin32HandleKHR;
		public nint vkGetPhysicalDeviceProperties2KHR;
	}

	/// <summary><c>VmaAllocatorCreateInfo</c>.</summary>
	[StructLayout(LayoutKind.Sequential)]
	internal unsafe struct VmaAllocatorCreateInfo
	{
		public VmaAllocatorCreateFlags Flags;
		public VkPhysicalDevice PhysicalDevice;
		public VkDevice Device;
		public ulong PreferredLargeHeapBlockSize;
		public VkAllocationCallbacks* AllocationCallbacks;

		/// <summary><c>VmaDeviceMemoryCallbacks*</c>.</summary>
		public void* DeviceMemoryCallbacks;

		public ulong* HeapSizeLimit;
		public VmaVulkanFunctions* VulkanFunctions;
		public VkInstance Instance;

		/// <summary>The version the application uses; no newer than the instance's and the device's.</summary>
		public uint VulkanApiVersion;

		/// <summary><c>VkExternalMemoryHandleTypeFlags*</c>, one per memory type.</summary>
		public void* TypeExternalMemoryHandleTypes;
	}

	/// <summary><c>VmaAllocationCreateInfo</c>.</summary>
	[StructLayout(LayoutKind.Sequential)]
	internal unsafe struct VmaAllocationCreateInfo
	{
		public VmaAllocationCreateFlags Flags;
		public VmaMemoryUsage Usage;
		public VkMemoryPropertyFlags RequiredFlags;
		public VkMemoryPropertyFlags PreferredFlags;
		public uint MemoryTypeBits;
		public VmaPool Pool;
		public void* UserData;
		public float Priority;
		public ulong MinAlignment;
	}

	/// <summary><c>VmaAllocationInfo</c>.</summary>
	[StructLayout(LayoutKind.Sequential)]
	internal unsafe struct VmaAllocationInfo
	{
		public uint MemoryType;
		public VkDeviceMemory DeviceMemory;
		public ulong Offset;
		public ulong Size;

		/// <summary>Where the memory is mapped for the CPU (<see cref="VmaAllocationCreateFlags.MappedBit" />); null when it is not.</summary>
		public void* MappedData;

		public void* UserData;
		public byte* Name;
	}

	/// <summary><c>VmaStatistics</c>.</summary>
	[StructLayout(LayoutKind.Sequential)]
	internal struct VmaStatistics
	{
		/// <summary>Vulkan memory objects.</summary>
		public uint BlockCount;

		/// <summary>Allocations placed in them.</summary>
		public uint AllocationCount;

		public ulong BlockBytes;
		public ulong AllocationBytes;
	}

	/// <summary><c>VmaBudget</c>: a memory heap's use, in bytes.</summary>
	[StructLayout(LayoutKind.Sequential)]
	internal struct VmaBudget
	{
		/// <summary>What the allocator holds of the heap.</summary>
		public VmaStatistics Statistics;

		/// <summary>What the process uses of it.</summary>
		public ulong Usage;

		/// <summary>What the system gives the process.</summary>
		public ulong Budget;
	}
}
