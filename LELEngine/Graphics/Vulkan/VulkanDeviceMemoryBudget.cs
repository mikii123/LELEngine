using System;
using System.Collections.Generic;
using LELEngine.Interop.Vma;
using LELEngine.Interop.Vulkan;

namespace LELEngine.Graphics.Vulkan
{
	/// <summary>
	///     How much memory the process uses and how much the system gives it, as the driver tells (VK_EXT_memory_budget). VMA
	///     knows only the blocks it allocated itself and takes 80 % of a heap for its budget. The numbers are read for the
	///     statistics alone: the allocator is not told of the extension (its flag for it changes how it allocates).
	/// </summary>
	internal sealed unsafe partial class VulkanDevice
	{
		/// <summary>The driver tells each heap's usage and budget.</summary>
		private bool hasMemoryBudget;

		/// <summary>Asks for VK_EXT_memory_budget when the GPU has it. It has no feature to enable and changes nothing by itself.</summary>
		private void AskForMemoryBudget(VkPhysicalDevice candidate, HashSet<string> extensions)
		{
			if (SupportsExtension(candidate, "VK_EXT_memory_budget"))
			{
				extensions.Add("VK_EXT_memory_budget");
				hasMemoryBudget = true;
			}
		}

		/// <summary>
		///     Every memory heap's state (room for 16): VMA's count of its blocks and allocations, with the usage and the budget
		///     of the driver, or VMA's estimates of them where the driver tells none. A call into the driver (~10 us): for what
		///     records, not for every draw.
		/// </summary>
		private void ReadHeaps(VmaBudget* heaps)
		{
			Vma.vmaGetHeapBudgets(Allocator, heaps);
			if (!hasMemoryBudget)
			{
				return;
			}

			VkPhysicalDeviceMemoryBudgetPropertiesEXT told = new VkPhysicalDeviceMemoryBudgetPropertiesEXT();
			VkPhysicalDeviceMemoryProperties2 properties = new VkPhysicalDeviceMemoryProperties2 { Next = &told };
			InstanceVk->vkGetPhysicalDeviceMemoryProperties2(PhysicalHandle, &properties);
			for (int i = 0; i < Math.Min(16, memoryHeapCount); i++)
			{
				// A budget is never zero: a driver that says so tells nothing of the heap.
				if (told.HeapBudget[i] != 0)
				{
					heaps[i].Usage = told.HeapUsage[i];
					heaps[i].Budget = told.HeapBudget[i];
				}
			}
		}
	}
}
