using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Win32;
using LELEngine.Windowing;
using static LELEngine.Graphics.Vulkan.DxgiInterop;

namespace LELEngine.Graphics.Vulkan
{
	/// <summary>
	///     A window's frames shown through a DXGI flip-model swapchain instead of a Vulkan one (Windows): DXGI schedules
	///     the presents on the refresh of the monitor the window is on, as OpenGL's do there. A Vulkan swapchain in a
	///     window goes through the compositor's own clock, which is the fastest monitor's: with a 240 Hz monitor beside a
	///     75 Hz one, a 75 Hz window's presents came back on 240 Hz ticks (12.5, 12.5, 12.5, 12.5, 16.7 ms) and the
	///     pattern slipped by a tick every 2.2 s, which showed as a hitch in a steady rhythm (the user's report,
	///     2026-12-14; it never happened on OpenGL).
	///     <para>
	///         How: a Direct3D 11 device on the same GPU (the adapter of the Vulkan device's LUID) owns the swapchain and
	///         <see cref="Slots" /> textures shared with Vulkan (NT handles, imported as Vulkan images of their own memory).
	///         Each frame Vulkan copies the window's back buffer into the next slot (turned upside down, as into a Vulkan
	///         swapchain's image) and signals a fence shared with Direct3D (a timeline semaphore on Vulkan's side); the
	///         Direct3D device waits for it on the GPU, copies the slot into the swapchain's buffer, signals a second fence
	///         (Vulkan waits for it before it writes that slot again) and presents. The swapchain's frame latency waitable
	///         object makes the swap return when the next frame may be queued: at the monitor's refresh under vsync.
	///     </para>
	///     <para>
	///         A window presents through a Vulkan swapchain when anything of this is missing (another system, a driver
	///         without the interop, an error on the way: <see cref="TryCreate" /> says why), or when
	///         <c>LEL_VULKAN_PRESENT=swapchain</c> asks for it.
	///     </para>
	/// </summary>
	internal sealed unsafe class DxgiPresenter : IDisposable
	{
		#region PublicFields

		/// <summary>Textures shared with Vulkan, used in turn: one Vulkan writes while Direct3D copies the one before.</summary>
		public const int Slots = 3;

		/// <summary>Buffers of the swapchain.</summary>
		public const int Buffers = 3;

		/// <summary>The swapchain's width and height (the window's framebuffer when it was last sized).</summary>
		public int Width => width;

		public int Height => height;

		/// <summary>Presents may tear (vsync off) without waiting for the refresh.</summary>
		public bool AllowsTearing => tearing;

		/// <summary>Signalled by Vulkan when a slot is written (Direct3D waits for it).</summary>
		public VkSemaphore VulkanDone => vulkanDone;

		/// <summary>Signalled by Direct3D when a slot is copied out (Vulkan waits for it before it writes the slot again).</summary>
		public VkSemaphore D3dDone => d3dDone;

		/// <summary>What a frame writes into and the values it waits for and signals.</summary>
		public struct Frame
		{
			public int Slot;
			public VkImage Image;

			/// <summary>The value of <see cref="D3dDone" /> the slot's last copy signalled (0: never used).</summary>
			public long WaitValue;

			/// <summary>The value of <see cref="VulkanDone" /> this frame signals.</summary>
			public long SignalValue;
		}

		#endregion

		#region PrivateFields

		private struct Slot
		{
			public void* Texture;
			public VkImage Image;
			public VkDeviceMemory Memory;
			public ulong Copied;
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct ImportSemaphoreWin32HandleInfo
		{
			public VkStructureType SType;
			public void* Next;
			public VkSemaphore Semaphore;
			public uint Flags;
			public VkExternalSemaphoreHandleTypeFlags HandleType;
			public IntPtr Handle;
			public char* Name;
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct MemoryDedicatedAllocateInfo
		{
			public VkStructureType SType;
			public void* Next;
			public VkImage Image;
			public VkBuffer Buffer;
		}

		private readonly VulkanDevice device;
		private readonly IntPtr window;
		private readonly Slot[] slots = new Slot[Slots];
		private void* factory;
		private void* d3dDevice;
		private void* context;
		private void* context4;
		private void* swapChain;
		private void* swapChain2;
		private IntPtr waitable;
		private IntPtr fenceEvent;
		private void* vulkanFence;
		private void* d3dFence;
		private VkSemaphore vulkanDone;
		private VkSemaphore d3dDone;
		private ulong vulkanValue;
		private ulong d3dValue;
		private int nextSlot;
		private int width;
		private int height;
		private uint swapFlags;
		private bool tearing;
		private bool disposed;

		#endregion

		#region Constructors

		private DxgiPresenter(VulkanDevice device, IntPtr window)
		{
			this.device = device;
			this.window = window;
		}

		#endregion

		#region PublicMethods

		/// <summary>
		///     A presenter for <paramref name="nativeWindow" /> at its framebuffer's size, or null with
		///     <paramref name="why" /> when the window presents through a Vulkan swapchain (anything missing or failing:
		///     nothing of it is left behind).
		/// </summary>
		public static DxgiPresenter TryCreate(VulkanDevice device, NativeWindow nativeWindow, int width, int height, out string why)
		{
			string asked = Environment.GetEnvironmentVariable("LEL_VULKAN_PRESENT");
			if (string.Equals(asked, "swapchain", StringComparison.OrdinalIgnoreCase))
			{
				why = "LEL_VULKAN_PRESENT=swapchain";
				return null;
			}

			if (!OperatingSystem.IsWindows())
			{
				why = "not Windows";
				return null;
			}

			if (!device.HasWin32Interop)
			{
				why = device.Win32InteropMissing;
				return null;
			}

			IntPtr hwnd = nativeWindow.Win32Window;
			if (hwnd == IntPtr.Zero)
			{
				why = "the window has no Win32 handle";
				return null;
			}

			DxgiPresenter presenter = new DxgiPresenter(device, hwnd);
			try
			{
				presenter.Create(Math.Max(1, width), Math.Max(1, height));
				why = null;
				return presenter;
			}
			catch (Exception e) when (e is DxgiPresentException || e is VkResultError || e is DllNotFoundException || e is EntryPointNotFoundException || e is InvalidOperationException)
			{
				why = e.Message;
				presenter.Dispose();
				return null;
			}
		}

		/// <summary>The swapchain and the shared textures at this size (made again when it changed: the GPU's work on both sides finishes first).</summary>
		public void EnsureSize(int newWidth, int newHeight)
		{
			if (newWidth == width && newHeight == height || !OperatingSystem.IsWindows())
			{
				return;
			}

			device.Finish();
			WaitForDirect3D();
			DestroySlots();
			ClearState(context);
			Flush(context);
			Check(ResizeBuffers(swapChain, 0, (uint)newWidth, (uint)newHeight, 0, swapFlags), "IDXGISwapChain::ResizeBuffers");
			width = newWidth;
			height = newHeight;
			CreateSlots();
		}

		/// <summary>The slot this frame writes into, the copy out of it to wait for and the value to signal when it is written.</summary>
		public Frame NextFrame()
		{
			int slot = nextSlot;
			nextSlot = (nextSlot + 1) % Slots;
			vulkanValue++;
			return new Frame { Slot = slot, Image = slots[slot].Image, WaitValue = (long)slots[slot].Copied, SignalValue = (long)vulkanValue };
		}

		/// <summary>
		///     Direct3D's part of the frame once Vulkan's is submitted: waits on the GPU for the slot to be written, copies it
		///     into the swapchain's buffer and signals the copy (sent to the GPU now); <see cref="Show" /> presents it.
		/// </summary>
		public void Submit(Frame frame)
		{
			Check(Wait(context4, vulkanFence, (ulong)frame.SignalValue), "ID3D11DeviceContext4::Wait");
			void* buffer = null;
			Check(GetBuffer(swapChain, 0, IID_ID3D11Texture2D, &buffer), "IDXGISwapChain::GetBuffer");
			CopyResource(context, buffer, slots[frame.Slot].Texture);
			Release(ref buffer);
			d3dValue++;
			Check(Signal(context4, d3dFence, d3dValue), "ID3D11DeviceContext4::Signal");
			slots[frame.Slot].Copied = d3dValue;
			// On its way to the GPU before the present (which may wait for the monitor's blank first).
			Flush(context);
		}

		/// <summary>
		///     Presents what <see cref="Submit" /> copied: at once when <paramref name="paced" /> (the caller waited for the
		///     blank of the window's monitor: <see cref="VBlankWaiter" />), else at DXGI's next sync under
		///     <paramref name="vsync" /> (the compositor's clock), returning when the next frame may be queued.
		/// </summary>
		public void Show(bool vsync, bool paced)
		{
			uint interval = vsync && !paced ? 1u : 0u;
			int result = DxgiInterop.Present(swapChain, interval, !vsync && tearing ? DXGI_PRESENT_ALLOW_TEARING : 0u);
			if (result < 0)
			{
				throw new DxgiPresentException($"IDXGISwapChain::Present failed: 0x{result:X8}");
			}

			// Paced by DXGI, the swap returns when the next frame may be queued (at the compositor's refresh). Without vsync
			// the frames ahead the device allows hold the CPU back (a wait here would wait for the compositor's refresh now
			// and then: a frame of 12 ms and one of 1 ms instead of two of 6.5, measured).
			// A window nobody sees (hidden, covered: occluded) has no frames taken off its queue: waiting for that took the
			// whole timeout every frame (a batch editor's tests ran 405 s instead of 22).
			if (interval == 1 && waitable != IntPtr.Zero && result != DXGI_STATUS_OCCLUDED)
			{
				WaitForSingleObjectEx(waitable, 100, 1);
			}
		}

		/// <summary>
		///     What the display has shown of the presents so far (<c>IDXGISwapChain::GetFrameStatistics</c> and
		///     <c>GetLastPresentCount</c>); false when the swapchain has none to give (before the first frame is shown,
		///     after the display's mode changed, a window nobody sees).
		/// </summary>
		public bool TryGetStatistics(out PresentStatistics statistics)
		{
			statistics = default;
			if (disposed || swapChain == null)
			{
				return false;
			}

			DXGI_FRAME_STATISTICS shown;
			uint last;
			if (GetFrameStatistics(swapChain, &shown) < 0 || GetLastPresentCount(swapChain, &last) < 0)
			{
				return false;
			}

			statistics.Presented = last;
			statistics.Shown = shown.PresentCount;
			statistics.ShownAtRefresh = shown.PresentRefreshCount;
			statistics.SyncRefresh = shown.SyncRefreshCount;
			statistics.SyncTimestamp = shown.SyncQPCTime;
			return true;
		}

		public void Dispose()
		{
			if (disposed)
			{
				return;
			}

			disposed = true;
			try
			{
				if (context != null && d3dFence != null)
				{
					WaitForDirect3D();
				}
			}
			catch (DxgiPresentException)
			{
				// A device lost: there is nothing left to wait for.
			}

			DestroySlots();
			if (!vulkanDone.IsNull())
			{
				device.Vk->vkDestroySemaphore.Invoke(device.Handle, vulkanDone, null);
				vulkanDone = default;
			}

			if (!d3dDone.IsNull())
			{
				device.Vk->vkDestroySemaphore.Invoke(device.Handle, d3dDone, null);
				d3dDone = default;
			}

			if (waitable != IntPtr.Zero)
			{
				CloseHandle(waitable);
				waitable = IntPtr.Zero;
			}

			if (fenceEvent != IntPtr.Zero)
			{
				CloseHandle(fenceEvent);
				fenceEvent = IntPtr.Zero;
			}

			if (context != null)
			{
				ClearState(context);
				Flush(context);
			}

			Release(ref vulkanFence);
			Release(ref d3dFence);
			Release(ref swapChain2);
			Release(ref swapChain);
			Release(ref context4);
			Release(ref context);
			Release(ref d3dDevice);
			Release(ref factory);
		}

		#endregion

		#region PrivateMethods

		[SupportedOSPlatform("windows")]
		private void Create(int newWidth, int newHeight)
		{
			// The factory, the Vulkan device's adapter (its LUID) and a Direct3D 11.1 device on it with fences (11.4's).
			void* made = null;
			Guid factoryId = IID_IDXGIFactory4;
			Check(CreateDXGIFactory2(0, &factoryId, &made), "CreateDXGIFactory2");
			factory = made;
			void* adapter = null;
			Check(EnumAdapterByLuid(factory, device.DeviceLuid, IID_IDXGIAdapter, &adapter), "IDXGIFactory4::EnumAdapterByLuid");
			try
			{
				int* levels = stackalloc int[] { D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0 };
				void* createdDevice = null;
				void* createdContext = null;
				int level;
				Check(D3D11CreateDevice(adapter, D3D_DRIVER_TYPE_UNKNOWN, IntPtr.Zero, D3D11_CREATE_DEVICE_BGRA_SUPPORT, levels, 2, D3D11_SDK_VERSION, &createdDevice, &level, &createdContext), "D3D11CreateDevice");
				d3dDevice = createdDevice;
				context = createdContext;
			}
			finally
			{
				Release(ref adapter);
			}

			void* device5 = null;
			Check(QueryInterface(d3dDevice, IID_ID3D11Device5, &device5), "ID3D11Device5 (Direct3D 11.4 fences)");
			try
			{
				void* queried = null;
				Check(QueryInterface(context, IID_ID3D11DeviceContext4, &queried), "ID3D11DeviceContext4");
				context4 = queried;
				vulkanFence = CreateSharedFence(device5, out vulkanDone);
				d3dFence = CreateSharedFence(device5, out d3dDone);
			}
			finally
			{
				Release(ref device5);
			}

			fenceEvent = CreateEventW(IntPtr.Zero, 0, 0, null);

			// Presents that may tear, for vsync off (where the system offers them).
			void* factory5 = null;
			if (QueryInterface(factory, IID_IDXGIFactory5, &factory5) >= 0)
			{
				int allow = 0;
				tearing = CheckFeatureSupport(factory5, DXGI_FEATURE_PRESENT_ALLOW_TEARING, &allow, sizeof(int)) >= 0 && allow != 0;
				Release(ref factory5);
			}

			swapFlags = DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT | (tearing ? DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING : 0u);
			DXGI_SWAP_CHAIN_DESC1 description = new DXGI_SWAP_CHAIN_DESC1
			{
				Width = (uint)newWidth,
				Height = (uint)newHeight,
				Format = DXGI_FORMAT_B8G8R8A8_UNORM,
				SampleCount = 1,
				BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT,
				BufferCount = Buffers,
				Scaling = DXGI_SCALING_STRETCH,
				SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD,
				AlphaMode = DXGI_ALPHA_MODE_IGNORE,
				Flags = swapFlags
			};
			void* factory2 = null;
			Check(QueryInterface(factory, IID_IDXGIFactory2, &factory2), "IDXGIFactory2");
			try
			{
				void* chain = null;
				Check(CreateSwapChainForHwnd(factory2, d3dDevice, window, &description, &chain), "IDXGIFactory2::CreateSwapChainForHwnd");
				swapChain = chain;
			}
			finally
			{
				Release(ref factory2);
			}

			// The window's keys and size stay the engine's (no Alt+Enter of DXGI's own).
			MakeWindowAssociation(factory, window, DXGI_MWA_NO_ALT_ENTER | DXGI_MWA_NO_WINDOW_CHANGES);

			void* chain2 = null;
			Check(QueryInterface(swapChain, IID_IDXGISwapChain2, &chain2), "IDXGISwapChain2");
			swapChain2 = chain2;
			Check(SetMaximumFrameLatency(swapChain2, (uint)Math.Max(1, device.FramesAhead)), "IDXGISwapChain2::SetMaximumFrameLatency");
			waitable = GetFrameLatencyWaitableObject(swapChain2);
			width = newWidth;
			height = newHeight;
			CreateSlots();
		}

		// A fence of Direct3D's shared with Vulkan: a timeline semaphore there.
		private VkSemaphore ImportFence(void* fence)
		{
			IntPtr handle;
			Check(CreateSharedFenceHandle(fence, GENERIC_ALL, &handle), "ID3D11Fence::CreateSharedHandle");
			try
			{
				VkSemaphoreTypeCreateInfo type = new VkSemaphoreTypeCreateInfo { SemaphoreType = VkSemaphoreType.Timeline, InitialValue = 0 };
				VkSemaphoreCreateInfo info = new VkSemaphoreCreateInfo { Next = &type };
				VkSemaphore semaphore;
				VulkanDevice.Check(device.Vk->vkCreateSemaphore.Invoke(device.Handle, &info, null, &semaphore), "vkCreateSemaphore (timeline)");
				ImportSemaphoreWin32HandleInfo import = new ImportSemaphoreWin32HandleInfo
				{
					SType = VkStructureType.ImportSemaphoreWin32HandleInfoKHR,
					Semaphore = semaphore,
					HandleType = VkExternalSemaphoreHandleTypeFlags.D3D12FenceBit,
					Handle = handle
				};
				VkResult result = ((delegate* unmanaged<VkDevice, ImportSemaphoreWin32HandleInfo*, VkResult>)(void*)device.Vk->vkImportSemaphoreWin32HandleKHR.Invoke)(device.Handle, &import);
				if (result != VkResult.Success)
				{
					device.Vk->vkDestroySemaphore.Invoke(device.Handle, semaphore, null);
					throw new DxgiPresentException("vkImportSemaphoreWin32HandleKHR failed: " + result);
				}

				return semaphore;
			}
			finally
			{
				// Importing an NT handle does not take it: Vulkan holds the fence by its own reference.
				CloseHandle(handle);
			}
		}

		private void* CreateSharedFence(void* device5, out VkSemaphore semaphore)
		{
			void* fence = null;
			Check(CreateFence(device5, 0, D3D11_FENCE_FLAG_SHARED, IID_ID3D11Fence, &fence), "ID3D11Device5::CreateFence");
			try
			{
				semaphore = ImportFence(fence);
				return fence;
			}
			catch
			{
				Release(ref fence);
				throw;
			}
		}

		// The textures Vulkan writes and Direct3D copies from, at the swapchain's size, in its format.
		[SupportedOSPlatform("windows")]
		private void CreateSlots()
		{
			for (int i = 0; i < Slots; i++)
			{
				D3D11_TEXTURE2D_DESC description = new D3D11_TEXTURE2D_DESC
				{
					Width = (uint)width,
					Height = (uint)height,
					MipLevels = 1,
					ArraySize = 1,
					Format = DXGI_FORMAT_B8G8R8A8_UNORM,
					SampleCount = 1,
					BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET,
					MiscFlags = D3D11_RESOURCE_MISC_SHARED | D3D11_RESOURCE_MISC_SHARED_NTHANDLE
				};
				void* texture = null;
				Check(CreateTexture2D(d3dDevice, &description, &texture), "ID3D11Device::CreateTexture2D (shared)");
				slots[i].Texture = texture;
				slots[i].Copied = 0;
				void* resource = null;
				Check(QueryInterface(texture, IID_IDXGIResource1, &resource), "IDXGIResource1");
				IntPtr handle;
				try
				{
					Check(CreateSharedResourceHandle(resource, DXGI_SHARED_RESOURCE_READ | DXGI_SHARED_RESOURCE_WRITE, &handle), "IDXGIResource1::CreateSharedHandle");
				}
				finally
				{
					Release(ref resource);
				}

				try
				{
					ImportTexture(ref slots[i], handle);
				}
				finally
				{
					CloseHandle(handle);
				}
			}

			nextSlot = 0;
		}

		[SupportedOSPlatform("windows")]
		private void ImportTexture(ref Slot slot, IntPtr handle)
		{
			VkExternalMemoryImageCreateInfo external = new VkExternalMemoryImageCreateInfo { HandleTypes = VkExternalMemoryHandleTypeFlags.D3D11TextureBit };
			VkImageCreateInfo info = new VkImageCreateInfo
			{
				Next = &external,
				ImageType = VkImageType._2D,
				Format = (VkFormat)44,
				Extent = new VkExtent3D { Width = width, Height = height, Depth = 1 },
				MipLevels = 1,
				ArrayLayers = 1,
				Samples = VkSampleCountFlags._1Bit,
				Tiling = VkImageTiling.Optimal,
				Usage = VkImageUsageFlags.TransferDstBit | VkImageUsageFlags.ColorAttachmentBit,
				SharingMode = VkSharingMode.Exclusive,
				InitialLayout = VkImageLayout.Undefined
			};
			VkImage image;
			VulkanDevice.Check(device.Vk->vkCreateImage.Invoke(device.Handle, &info, null, &image), "vkCreateImage (shared with Direct3D)");
			slot.Image = image;
			VkMemoryRequirements requirements;
			device.Vk->vkGetImageMemoryRequirements.Invoke(device.Handle, image, &requirements);
			VkMemoryWin32HandlePropertiesKHR properties = new VkMemoryWin32HandlePropertiesKHR();
			int types = (int)requirements.MemoryTypeBits;
			if (device.Vk->vkGetMemoryWin32HandlePropertiesKHR.Invoke(device.Handle, VkExternalMemoryHandleTypeFlags.D3D11TextureBit, handle, &properties) == VkResult.Success && (types & properties.MemoryTypeBits) != 0)
			{
				types &= properties.MemoryTypeBits;
			}

			if (types == 0)
			{
				throw new DxgiPresentException("no memory type for a texture shared with Direct3D");
			}

			MemoryDedicatedAllocateInfo dedicated = new MemoryDedicatedAllocateInfo { SType = VkStructureType.MemoryDedicatedAllocateInfo, Image = image };
			VkImportMemoryWin32HandleInfoKHR import = new VkImportMemoryWin32HandleInfoKHR { Next = &dedicated, HandleType = VkExternalMemoryHandleTypeFlags.D3D11TextureBit, Handle = handle };
			VkMemoryAllocateInfo allocate = new VkMemoryAllocateInfo { Next = &import, AllocationSize = requirements.Size, MemoryTypeIndex = System.Numerics.BitOperations.TrailingZeroCount(types) };
			VkDeviceMemory memory;
			VulkanDevice.Check(device.Vk->vkAllocateMemory.Invoke(device.Handle, &allocate, null, &memory), "vkAllocateMemory (imported from Direct3D)");
			slot.Memory = memory;
			VulkanDevice.Check(device.Vk->vkBindImageMemory.Invoke(device.Handle, image, memory, default),"vkBindImageMemory (shared with Direct3D)");
		}

		// The slots' textures and their Vulkan images: the GPU's work on both sides must be done with them.
		private void DestroySlots()
		{
			for (int i = 0; i < Slots; i++)
			{
				if (!slots[i].Image.IsNull())
				{
					device.Vk->vkDestroyImage.Invoke(device.Handle, slots[i].Image, null);
				}

				if (!slots[i].Memory.IsNull())
				{
					device.Vk->vkFreeMemory.Invoke(device.Handle, slots[i].Memory, null);
				}

				Release(ref slots[i].Texture);
				slots[i] = default;
			}
		}

		// Until Direct3D's GPU has done every copy it was given.
		private void WaitForDirect3D()
		{
			if (d3dFence == null || d3dValue == 0 || GetCompletedValue(d3dFence) >= d3dValue)
			{
				return;
			}

			Flush(context);
			Check(SetEventOnCompletion(d3dFence, d3dValue, fenceEvent), "ID3D11Fence::SetEventOnCompletion");
			WaitForSingleObjectEx(fenceEvent, 5000, 0);
		}

		#endregion
	}
}
