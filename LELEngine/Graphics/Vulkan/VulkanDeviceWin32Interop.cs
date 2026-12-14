using System;
using System.Collections.Generic;
using Brutal.VulkanApi;

namespace LELEngine.Graphics.Vulkan
{
	/// <summary>
	///     What presenting through DXGI needs of the device on Windows (<see cref="DxgiPresenter" />): memory and
	///     semaphores shared with Direct3D (VK_KHR_external_memory_win32, VK_KHR_external_semaphore_win32), a Direct3D 11
	///     texture importable as an image of the window's format and a Direct3D fence importable as a timeline semaphore,
	///     and the GPU's LUID to find its DXGI adapter. Asked for wherever the GPU has it; without it windows present
	///     through Vulkan swapchains. LEL_VULKAN_DISABLE naming "dxgi" makes a device without it (the fallback's test).
	/// </summary>
	internal sealed unsafe partial class VulkanDevice
	{
		/// <summary>Windows present through DXGI swapchains (<see cref="DxgiPresenter" />).</summary>
		internal bool HasWin32Interop { get; private set; }

		/// <summary>Why <see cref="HasWin32Interop" /> is false (null when it is true).</summary>
		internal string Win32InteropMissing { get; private set; } = "not asked for";

		/// <summary>The GPU's LUID (8 bytes, LowPart first): its DXGI adapter. 0 when the driver gives none.</summary>
		internal long DeviceLuid { get; private set; }

		/// <summary>Asks for the extensions when the GPU can share what presenting through DXGI shares (before the device is made).</summary>
		private void AskForWin32Interop(PhysicalDevice candidate, HashSet<string> extensions, bool timelineSemaphores)
		{
			string disabled = Environment.GetEnvironmentVariable("LEL_VULKAN_DISABLE") ?? "";
			string missing = null;
			if (!OperatingSystem.IsWindows())
			{
				missing = "not Windows";
			}
			else if (disabled.IndexOf("dxgi", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				missing = "disabled by LEL_VULKAN_DISABLE";
			}
			else if (!candidate.SupportsExtension("VK_KHR_external_memory_win32") || !candidate.SupportsExtension("VK_KHR_external_semaphore_win32"))
			{
				missing = "no VK_KHR_external_memory_win32 / VK_KHR_external_semaphore_win32";
			}
			else if (!timelineSemaphores)
			{
				missing = "no timeline semaphores";
			}
			else if (!CanImportD3D12Fence(candidate.Handle))
			{
				missing = "a Direct3D fence cannot be imported as a timeline semaphore";
			}
			else if (!CanImportD3D11Texture(candidate.Handle))
			{
				missing = "a Direct3D 11 texture cannot be imported as an image of the window's format";
			}

			Win32InteropMissing = missing;
			if (missing != null)
			{
				return;
			}

			extensions.Add("VK_KHR_external_memory_win32");
			extensions.Add("VK_KHR_external_semaphore_win32");
			HasWin32Interop = true;
		}

		/// <summary>Takes the GPU's LUID from its properties (made device); without one there is no adapter to find.</summary>
		private void TakeDeviceLuid(VkPhysicalDeviceVulkan11Properties* properties11)
		{
			DeviceLuid = properties11->DeviceLUIDValid ? *(long*)properties11->DeviceLUID : 0;
			if (HasWin32Interop && DeviceLuid == 0)
			{
				HasWin32Interop = false;
				Win32InteropMissing = "the driver gives no LUID of the GPU";
			}
		}

		private bool CanImportD3D12Fence(VkPhysicalDevice physical)
		{
			VkSemaphoreTypeCreateInfo type = new VkSemaphoreTypeCreateInfo { SemaphoreType = VkSemaphoreType.Timeline, InitialValue = 0 };
			VkPhysicalDeviceExternalSemaphoreInfo info = new VkPhysicalDeviceExternalSemaphoreInfo { Next = &type, HandleType = VkExternalSemaphoreHandleTypeFlags.D3D12FenceBit };
			VkExternalSemaphoreProperties properties = new VkExternalSemaphoreProperties();
			InstanceVk->vkGetPhysicalDeviceExternalSemaphoreProperties.Invoke(physical, &info, &properties);
			return (properties.ExternalSemaphoreFeatures & VkExternalSemaphoreFeatureFlags.ImportableBit) != 0;
		}

		private bool CanImportD3D11Texture(VkPhysicalDevice physical)
		{
			VkPhysicalDeviceExternalImageFormatInfo external = new VkPhysicalDeviceExternalImageFormatInfo { HandleType = VkExternalMemoryHandleTypeFlags.D3D11TextureBit };
			VkPhysicalDeviceImageFormatInfo2 info = new VkPhysicalDeviceImageFormatInfo2
			{
				Next = &external,
				Format = (VkFormat)44,
				Type = VkImageType._2D,
				Tiling = VkImageTiling.Optimal,
				Usage = VkImageUsageFlags.TransferDstBit | VkImageUsageFlags.ColorAttachmentBit
			};
			VkExternalImageFormatProperties externalProperties = new VkExternalImageFormatProperties();
			VkImageFormatProperties2 properties = new VkImageFormatProperties2 { Next = &externalProperties };
			if (InstanceVk->vkGetPhysicalDeviceImageFormatProperties2.Invoke(physical, &info, &properties) != VkResult.Success)
			{
				return false;
			}

			return (externalProperties.ExternalMemoryProperties.ExternalMemoryFeatures & VkExternalMemoryFeatureFlags.ImportableBit) != 0;
		}
	}
}
