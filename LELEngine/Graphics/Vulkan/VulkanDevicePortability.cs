using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using LELEngine.Interop.Vulkan;

namespace LELEngine.Graphics.Vulkan
{
	/// <summary>
	///     Drivers of the portability subset: Vulkan laid over another API, which lacks a few things of the whole (MoltenVK
	///     over Metal). The loader keeps them from programs that do not ask for them: an instance then fails with
	///     VK_ERROR_INCOMPATIBLE_DRIVER when the machine has no other driver, and is made again with
	///     VK_KHR_portability_enumeration. A GPU of such a driver lists VK_KHR_portability_subset, which has to be enabled.
	///     Both go by what the loader and the GPU say, not by the system.
	/// </summary>
	internal sealed unsafe partial class VulkanDevice
	{
		private const string PortabilityEnumeration = "VK_KHR_portability_enumeration";

		/// <summary>Enables VK_KHR_portability_subset when the GPU lists it: a program may not use the GPU without.</summary>
		private void AskForPortabilitySubset(VkPhysicalDevice candidate, HashSet<string> extensions)
		{
			if (SupportsExtension(candidate, "VK_KHR_portability_subset"))
			{
				extensions.Add("VK_KHR_portability_subset");
				Console.WriteLine("[Vulkan] The GPU's driver is of Vulkan's portability subset.");
			}
		}

		/// <summary>Whether the loader (or a driver under it) has an instance extension.</summary>
		private static bool HasInstanceExtension(string name)
		{
			int count = 0;
			VulkanLoader.Global->vkEnumerateInstanceExtensionProperties(null, &count, null);
			if (count == 0)
			{
				return false;
			}

			VkExtensionProperties[] extensions = new VkExtensionProperties[count];
			fixed (VkExtensionProperties* pointer = extensions)
			{
				VulkanLoader.Global->vkEnumerateInstanceExtensionProperties(null, &count, pointer);
				for (int i = 0; i < count; i++)
				{
					if (Marshal.PtrToStringUTF8((IntPtr)pointer[i].ExtensionName) == name)
					{
						return true;
					}
				}
			}

			return false;
		}
	}
}
