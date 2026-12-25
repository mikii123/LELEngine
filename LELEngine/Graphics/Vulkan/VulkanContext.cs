using System;
using Brutal.GlfwApi;
using Brutal.VulkanApi;
using LELEngine.Windowing;

namespace LELEngine.Graphics.Vulkan
{
	/// <summary>
	///     A window on Vulkan: its surface and swapchain. The window's back buffer is a texture of the device like any
	///     other (first row lowest, as everywhere in the engine); presenting copies it into the swapchain's image
	///     turned upside down, which is where the engine's row order meets the screen's.
	///     <para>
	///         On Windows the swapchain is DXGI's where the GPU can share with Direct3D (<see cref="DxgiPresenter" />):
	///         presents then follow the refresh of the window's own monitor, as OpenGL's do; a Vulkan swapchain in a window
	///         follows the compositor's clock, the fastest monitor's. Decided at the first frame with a size; a DXGI
	///         present that fails gives the window a Vulkan swapchain from the next frame on.
	///     </para>
	///     <para>
	///         Making the context current gives the calling thread the right to give the device commands; there is
	///         one stream of commands whichever window is current.
	///     </para>
	/// </summary>
	internal sealed unsafe class VulkanContext : GraphicsContext
	{
		private readonly VulkanDevice device;
		private readonly NativeWindow nativeWindow;
		private readonly VkSurfaceKHR surface;
		private VkSwapchainKHR swapchain;
		private VkImage[] swapImages = Array.Empty<VkImage>();
		private VkSemaphore[] presentSemaphores = Array.Empty<VkSemaphore>();
		private int swapWidth;
		private int swapHeight;
		private bool swapStale = true;
		private VulkanTexture backbuffer;
		private int swapInterval;

		/// <summary>The frames ahead the swapchain's images were counted for.</summary>
		private int swapFramesAhead;

		private int width;
		private int height;

		private bool disposed;

		/// <summary>The window's DXGI swapchain (null: it presents through the Vulkan swapchain).</summary>
		private DxgiPresenter presenter;

		/// <summary>Optional monitor clock. When null the swapchain itself paces VSync.</summary>
		private VBlankWaiter vblank;

		/// <summary>Why the window presents through a Vulkan swapchain (null: through DXGI).</summary>
		private string notDxgi;

		/// <summary>Why presents are not paced by the monitor's blank (null: they are).</summary>
		private string notPaced;

		/// <summary>Whether the window presents through DXGI or Vulkan is decided (at its first frame with a size).</summary>
		private bool presentDecided;

		/// <summary>The way windows present was told in the log (once a process).</summary>
		private static bool presentReported;

		/// <summary>VK_QUEUE_FAMILY_EXTERNAL: an image shared with Direct3D goes to it and comes back from it.</summary>
		private const int ExternalQueueFamily = -2;

		internal VulkanContext(VulkanDevice device, NativeWindow window, VkSurfaceKHR surface)
			: base(window.Handle)
		{
			this.device = device;
			this.surface = surface;
			nativeWindow = window;
			window.FramebufferResize += OnResize;
			Glfw.PInvoke.GetFramebufferSize(window.Handle, out width, out height);
			device.Register(this, true);
		}

		/// <summary>Makes the swapchain for the window's size now (a window without a size gets it when it has one); throws when the surface cannot be presented to.</summary>
		internal void Prepare()
		{
			if (width > 0 && height > 0)
			{
				DecidePresent(width, height);
			}
		}

		/// <summary>The window presents through DXGI where it can (else its Vulkan swapchain is made now, at this size).</summary>
		private void DecidePresent(int w, int h)
		{
			presentDecided = true;
			presenter = DxgiPresenter.TryCreate(device, nativeWindow, w, h, out notDxgi);
			// Select once per window. On multi-display desktops the compositor may follow
			// a faster monitor, so keep pacing against the window's own output there.
			bool singleDisplayDxgi = presenter != null && Glfw.GetMonitors().Length == 1;
			vblank = VBlankWaiter.TryCreate(nativeWindow.Win32Window, singleDisplayDxgi, out notPaced);
			DescribePresentation();
			if (!presentReported)
			{
				presentReported = true;
				Console.WriteLine("[Vulkan] Windows present " + device.Capabilities.Presentation);
			}

			if (presenter == null)
			{
				CreateSwapchain(w, h);
			}
		}

		// What the play sessions and the log say of how the frames reach the screen.
		private void DescribePresentation()
		{
			string way = presenter != null
				? "through DXGI flip-model swapchains" + (presenter.AllowsTearing ? " (tearing allowed without vsync)" : "")
				: "through Vulkan swapchains (not DXGI: " + notDxgi + ")";
			string pacing = vblank != null ? ", under vsync right after the blank of the window's monitor" : ", under vsync as the swapchain paces them (not after the monitor's blank: " + notPaced + ")";
			device.Capabilities.Presentation = way + pacing;
		}

		// Under vsync, one frame a blank of the window's monitor (VBlankWaiter): right after the next blank, or at once
		// when a blank has passed since the present before (a late frame does not wait for another). A monitor whose
		// blank cannot be waited for leaves the presents to the swapchain from then on.
		private bool WaitForBlank()
		{
			if (swapInterval <= 0 || vblank == null)
			{
				return false;
			}

			if (vblank.Wait())
			{
				return true;
			}

			notPaced = "the window's monitor has no DXGI output to wait for";
			vblank.Dispose();
			vblank = null;
			DescribePresentation();
			Console.WriteLine("[Vulkan] Windows present " + device.Capabilities.Presentation);
			return false;
		}

		/// <summary>A DXGI present failed: the window gets a Vulkan swapchain from the next frame on.</summary>
		private void GiveUpDxgi(Exception e)
		{
			Console.WriteLine($"[Vulkan] Presenting through DXGI failed ({e.Message}): the window presents through a Vulkan swapchain");
			device.Finish();
			presenter?.Dispose();
			presenter = null;
			swapStale = true;
			notDxgi = "a present failed: " + e.Message;
			vblank ??= VBlankWaiter.TryCreate(nativeWindow.Win32Window, false, out notPaced);
			DescribePresentation();
		}

		public override GpuTexture Backbuffer
		{
			get
			{
				int w = Math.Max(1, width);
				int h = Math.Max(1, height);
				if (backbuffer == null || backbuffer.Width != w || backbuffer.Height != h)
				{
					backbuffer?.Dispose();
					backbuffer = new VulkanTexture(device, TextureDescriptor.Texture2D(TextureFormat.RGBA8, w, h, 1, TextureUsage.Attachment | TextureUsage.Sampled, "Backbuffer"), true);
				}

				return backbuffer;
			}
		}

		public override bool IsCurrent => VulkanDevice.ContextOfThread == this;

		/// <summary>The DXGI swapchain's count of what the display showed (none through a Vulkan swapchain).</summary>
		public override bool TryGetPresentStatistics(out PresentStatistics statistics)
		{
			if (presenter != null)
			{
				return presenter.TryGetStatistics(out statistics);
			}

			statistics = default;
			return false;
		}

		public override int SwapInterval
		{
			get => swapInterval;
			set
			{
				if (swapInterval != value)
				{
					swapInterval = value;
					swapStale = true;
				}
			}
		}

		public override void MakeCurrent()
		{
			VulkanDevice.SetCurrent(this);
			SetCurrent(this);
		}

		public override void MakeNoneCurrent()
		{
			VulkanDevice.SetCurrent(null);
			SetCurrent(null);
		}

		public override void SwapBuffers()
		{
			VulkanCommandList list = device.CommandList;
			list.EndRenderPass();
			Glfw.PInvoke.GetFramebufferSize(Window, out int w, out int h);
			if (w > 0 && h > 0 && !presentDecided)
			{
				DecidePresent(w, h);
			}

			if (presenter != null)
			{
				if (w <= 0 || h <= 0)
				{
					device.Submit();
					return;
				}

				PresentThroughDxgi(list, w, h);
				WaitForFramesAhead();
				return;
			}

			if (w <= 0 || h <= 0 || !Acquire(w, h, out int index, out VkSemaphore acquired))
			{
				// Nothing to show the frame in (a minimized window): its commands run all the same.
				device.Submit();
				return;
			}

			VulkanTexture source = backbuffer != null && !backbuffer.IsDisposed ? backbuffer : null;
			VkCommandBuffer commands = list.PresentCommands(source);
			VkImage image = swapImages[index];
			Transition(commands, image, VkImageLayout.Undefined, VkImageLayout.TransferDstOptimal);
			if (source != null)
			{
				VkImageBlit blit = default;
				blit.SrcSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 };
				blit.DstSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 };
				VkOffset3D* from = (VkOffset3D*)&blit.SrcOffsets;
				VkOffset3D* to = (VkOffset3D*)&blit.DstOffsets;
				// The back buffer's first row is the lowest, the screen's the highest.
				from[0] = new VkOffset3D { X = 0, Y = source.Height, Z = 0 };
				from[1] = new VkOffset3D { X = source.Width, Y = 0, Z = 1 };
				to[1] = new VkOffset3D { X = swapWidth, Y = swapHeight, Z = 1 };
				device.Vk->vkCmdBlitImage.Invoke(commands, source.Image, source.CopySourceLayout, image, VkImageLayout.TransferDstOptimal, 1, &blit, VkFilter.Nearest);
				list.AfterPresent(source);
			}

			Transition(commands, image, VkImageLayout.TransferDstOptimal, VkImageLayout.PresentSrcKHR);
			VkSemaphore rendered = presentSemaphores[index];
			// Only the blit into the window's image waits for the image: the frame's other commands need not.
			device.Submit(acquired, rendered, Sync.Transfer);
			device.CountFrame();
			device.SavePipelineCacheWhenQuiet();
			VkSwapchainKHR chain = swapchain;
			WaitForBlank();
			VkPresentInfoKHR present = new VkPresentInfoKHR { WaitSemaphoreCount = 1, WaitSemaphores = &rendered, SwapchainCount = 1, Swapchains = &chain, ImageIndices = &index };
			VkResult result = device.Vk->vkQueuePresentKHR.Invoke(device.Queue, &present);
			if (result == VkResult.ErrorOutOfDateKHR || result == VkResult.SuboptimalKHR)
			{
				swapStale = true;
			}
			else
			{
				VulkanDevice.Check(result, "vkQueuePresentKHR");
			}

			WaitForFramesAhead();
		}

		// The CPU records at most FramesAhead frames ahead of the GPU: with one, the frame before this one has to have run
		// (counted by frames, whatever the number of submissions a frame takes: flushes, the queues' waits for each other);
		// with two, the one before that.
		private void WaitForFramesAhead()
		{
			presents.Enqueue(device.RecordingSerial - 1);
			int ahead = device.FramesAhead;
			device.Capabilities.FramesInFlight = ahead;
			while (presents.Count > ahead)
			{
				device.WaitFor(presents.Dequeue(), long.MaxValue);
			}
		}

		/// <summary>
		///     The frame through the window's DXGI swapchain: the back buffer copied (upside down) into the presenter's next
		///     slot, which goes from Direct3D to this queue and back (an image shared with it), the slot's last copy out
		///     waited for and the written one signalled; then Direct3D copies and presents it.
		/// </summary>
		private void PresentThroughDxgi(VulkanCommandList list, int w, int h)
		{
			try
			{
				presenter.EnsureSize(w, h);
			}
			catch (Exception e) when (e is DxgiPresentException || e is InvalidOperationException)
			{
				// The slots made again at the new size import through Vulkan calls (VulkanDevice.Check throws
				// InvalidOperationException, an out of memory on a large window): uncaught, the frame threw and the presenter
				// was left with the new size and no slots. Either way the window presents through its Vulkan swapchain.
				GiveUpDxgi(e);
				device.Submit();
				return;
			}

			VulkanTexture source = backbuffer != null && !backbuffer.IsDisposed ? backbuffer : null;
			VkCommandBuffer commands = list.PresentCommands(source);
			DxgiPresenter.Frame frame = presenter.NextFrame();
			TransferWithDirect3D(commands, frame.Image, true);
			if (source != null)
			{
				VkImageBlit blit = default;
				blit.SrcSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 };
				blit.DstSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 };
				VkOffset3D* from = (VkOffset3D*)&blit.SrcOffsets;
				VkOffset3D* to = (VkOffset3D*)&blit.DstOffsets;
				// The back buffer's first row is the lowest, the screen's the highest.
				from[0] = new VkOffset3D { X = 0, Y = source.Height, Z = 0 };
				from[1] = new VkOffset3D { X = source.Width, Y = 0, Z = 1 };
				to[1] = new VkOffset3D { X = presenter.Width, Y = presenter.Height, Z = 1 };
				device.Vk->vkCmdBlitImage.Invoke(commands, source.Image, source.CopySourceLayout, frame.Image, VkImageLayout.TransferDstOptimal, 1, &blit, VkFilter.Nearest);
				list.AfterPresent(source);
			}

			TransferWithDirect3D(commands, frame.Image, false);
			device.Submit(frame.WaitValue > 0 ? presenter.D3dDone : default, presenter.VulkanDone, Sync.Transfer, frame.WaitValue, frame.SignalValue);
			device.CountFrame();
			device.SavePipelineCacheWhenQuiet();
			try
			{
				presenter.Submit(frame);
				presenter.Show(swapInterval > 0, WaitForBlank());
			}
			catch (DxgiPresentException e)
			{
				GiveUpDxgi(e);
			}
		}

		// A slot shared with Direct3D: taken from it (its contents not kept: the whole image is written) into a copy's
		// destination, or given back to it in the general layout once written.
		private void TransferWithDirect3D(VkCommandBuffer commands, VkImage image, bool take)
		{
			VkImageMemoryBarrier2 barrier = new VkImageMemoryBarrier2
			{
				SrcStageMask = take ? Sync.Transfer : VkPipelineStageFlags2.AllCommandsBit,
				SrcAccessMask = take ? VkAccessFlags2.None : VkAccessFlags2.MemoryWriteBit,
				DstStageMask = VkPipelineStageFlags2.AllCommandsBit,
				DstAccessMask = take ? VkAccessFlags2.MemoryWriteBit : VkAccessFlags2.None,
				OldLayout = take ? VkImageLayout.Undefined : VkImageLayout.TransferDstOptimal,
				NewLayout = take ? VkImageLayout.TransferDstOptimal : VkImageLayout.General,
				SrcQueueFamilyIndex = take ? ExternalQueueFamily : device.QueueFamily,
				DstQueueFamilyIndex = take ? device.QueueFamily : ExternalQueueFamily,
				Image = image,
				SubresourceRange = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = 1 }
			};
			VkDependencyInfo dependency = new VkDependencyInfo { ImageMemoryBarrierCount = 1, ImageMemoryBarriers = &barrier };
			device.Vk->vkCmdPipelineBarrier2.Invoke(commands, &dependency);
		}

		/// <summary>The submissions that presented the frames the GPU may not have finished yet, oldest first.</summary>
		private readonly System.Collections.Generic.Queue<long> presents = new System.Collections.Generic.Queue<long>();

		public override void Dispose()
		{
			if (disposed)
			{
				return;
			}

			disposed = true;
			if (nativeWindow != null)
			{
				nativeWindow.FramebufferResize -= OnResize;
			}

			if (VulkanDevice.ContextOfThread == this)
			{
				MakeNoneCurrent();
			}

			if (device.IsDestroyed)
			{
				// The device took the swapchain and the surface down with it.
				return;
			}

			device.Finish();
			// The presentation engine lets go of the semaphores of the last presents (the queue's operations).
			device.Vk->vkQueueWaitIdle.Invoke(device.Queue);
			presenter?.Dispose();
			presenter = null;
			vblank?.Dispose();
			vblank = null;
			device.SavePipelineCache();
			backbuffer?.Dispose();
			backbuffer = null;
			DestroySwapchain(true);
			device.InstanceVk->vkDestroySurfaceKHR.Invoke(device.InstanceHandle, surface, null);
			device.Register(this, false);
		}

		/// <summary>
		///     The device is being given up and the GPU is idle: the swapchain, its semaphores and the surface are
		///     destroyed at once, the back buffer handed to the device's last clean-up.
		/// </summary>
		internal void Abandon()
		{
			disposed = true;
			if (nativeWindow != null)
			{
				nativeWindow.FramebufferResize -= OnResize;
			}

			backbuffer?.Dispose();
			backbuffer = null;
			presenter?.Dispose();
			presenter = null;
			vblank?.Dispose();
			vblank = null;
			foreach (VkSemaphore semaphore in presentSemaphores)
			{
				device.Vk->vkDestroySemaphore.Invoke(device.Handle, semaphore, null);
			}

			presentSemaphores = Array.Empty<VkSemaphore>();
			if (!swapchain.IsNull())
			{
				device.Vk->vkDestroySwapchainKHR.Invoke(device.Handle, swapchain, null);
				swapchain = default;
			}

			device.InstanceVk->vkDestroySurfaceKHR.Invoke(device.InstanceHandle, surface, null);
			if (VulkanDevice.ContextOfThread == this)
			{
				MakeNoneCurrent();
			}
		}

		private void OnResize(FramebufferResizeEventArgs e)
		{
			width = e.Width;
			height = e.Height;
		}

		/// <summary>The next image of the swapchain (made anew when the window's size or the swap interval changed); false when there is none to get.</summary>
		private bool Acquire(int w, int h, out int index, out VkSemaphore acquired)
		{
			index = 0;
			acquired = default;
			for (int attempt = 0; attempt < 2; attempt++)
			{
				if (swapchain.IsNull() || swapStale || w != swapWidth || h != swapHeight || swapFramesAhead < device.FramesAhead)
				{
					if (!CreateSwapchain(w, h))
					{
						return false;
					}
				}

				VkSemaphore semaphore = device.TakeSemaphore();
				int image;
				VkResult result = device.Vk->vkAcquireNextImageKHR.Invoke(device.Handle, swapchain, -1, semaphore, default, &image);
				if (result == VkResult.Success || result == VkResult.SuboptimalKHR)
				{
					swapStale |= result == VkResult.SuboptimalKHR;
					index = image;
					acquired = semaphore;
					return true;
				}

				device.ReturnSemaphore(semaphore);
				if (result != VkResult.ErrorOutOfDateKHR)
				{
					VulkanDevice.Check(result, "vkAcquireNextImageKHR");
				}

				swapStale = true;
			}

			return false;
		}

		private bool CreateSwapchain(int w, int h)
		{
			VkSurfaceCapabilitiesKHR capabilities;
			VulkanDevice.Check(device.InstanceVk->vkGetPhysicalDeviceSurfaceCapabilitiesKHR.Invoke(device.PhysicalHandle, surface, &capabilities), "vkGetPhysicalDeviceSurfaceCapabilitiesKHR");
			VkExtent2D extent = capabilities.CurrentExtent;
			if (extent.Width == -1)
			{
				extent.Width = Math.Clamp(w, capabilities.MinImageExtent.Width, capabilities.MaxImageExtent.Width);
				extent.Height = Math.Clamp(h, capabilities.MinImageExtent.Height, capabilities.MaxImageExtent.Height);
			}

			if (extent.Width <= 0 || extent.Height <= 0)
			{
				return false;
			}

			int formatCount = 0;
			device.InstanceVk->vkGetPhysicalDeviceSurfaceFormatsKHR.Invoke(device.PhysicalHandle, surface, &formatCount, null);
			VkSurfaceFormatKHR* formats = stackalloc VkSurfaceFormatKHR[Math.Max(1, formatCount)];
			device.InstanceVk->vkGetPhysicalDeviceSurfaceFormatsKHR.Invoke(device.PhysicalHandle, surface, &formatCount, formats);
			if (formatCount == 0)
			{
				throw new NotSupportedException("The window's Vulkan surface offers no format to present in.");
			}

			// The back buffer's bytes go to the screen as they are: an 8 bit format without sRGB encoding of its own
			// (VK_FORMAT_B8G8R8A8_UNORM 44, VK_FORMAT_R8G8B8A8_UNORM 37).
			VkSurfaceFormatKHR chosen = formats[0];
			for (int i = formatCount - 1; i >= 0; i--)
			{
				if ((int)formats[i].Format == 44 || (int)formats[i].Format == 37)
				{
					chosen = formats[i];
				}
			}

			int modeCount = 0;
			device.InstanceVk->vkGetPhysicalDeviceSurfacePresentModesKHR.Invoke(device.PhysicalHandle, surface, &modeCount, null);
			VkPresentModeKHR* modes = stackalloc VkPresentModeKHR[Math.Max(1, modeCount)];
			device.InstanceVk->vkGetPhysicalDeviceSurfacePresentModesKHR.Invoke(device.PhysicalHandle, surface, &modeCount, modes);
			VkPresentModeKHR mode = VkPresentModeKHR.FifoKHR;
			if (swapInterval <= 0)
			{
				// Without waiting for the display: at once, else the newest finished frame at the next refresh.
				bool immediate = false;
				bool mailbox = false;
				for (int i = 0; i < modeCount; i++)
				{
					immediate |= modes[i] == VkPresentModeKHR.ImmediateKHR;
					mailbox |= modes[i] == VkPresentModeKHR.MailboxKHR;
				}

				mode = immediate ? VkPresentModeKHR.ImmediateKHR : mailbox ? VkPresentModeKHR.MailboxKHR : VkPresentModeKHR.FifoKHR;
			}

			// One image shown, one per frame the GPU may have queued, one to draw into.
			swapFramesAhead = device.FramesAhead;
			int imageCount = Math.Max(capabilities.MinImageCount + 1, swapFramesAhead + 2);
			if (capabilities.MaxImageCount > 0)
			{
				imageCount = Math.Min(imageCount, capabilities.MaxImageCount);
			}

			VkCompositeAlphaFlagsKHR alpha = (capabilities.SupportedCompositeAlpha & VkCompositeAlphaFlagsKHR.OpaqueBitKHR) != 0 ? VkCompositeAlphaFlagsKHR.OpaqueBitKHR : VkCompositeAlphaFlagsKHR.InheritBitKHR;
			VkSwapchainKHR old = swapchain;
			VkSwapchainCreateInfoKHR info = new VkSwapchainCreateInfoKHR
			{
				Surface = surface,
				MinImageCount = imageCount,
				ImageFormat = chosen.Format,
				ImageColorSpace = chosen.ColorSpace,
				ImageExtent = extent,
				ImageArrayLayers = 1,
				ImageUsage = VkImageUsageFlags.TransferDstBit | VkImageUsageFlags.ColorAttachmentBit,
				ImageSharingMode = VkSharingMode.Exclusive,
				PreTransform = capabilities.CurrentTransform,
				CompositeAlpha = alpha,
				PresentMode = mode,
				Clipped = true,
				OldSwapchain = old
			};
			VkSwapchainKHR made;
			VulkanDevice.Check(device.Vk->vkCreateSwapchainKHR.Invoke(device.Handle, &info, null, &made), "vkCreateSwapchainKHR");
			DestroySwapchain(false);
			swapchain = made;
			int count = 0;
			device.Vk->vkGetSwapchainImagesKHR.Invoke(device.Handle, swapchain, &count, null);
			swapImages = new VkImage[count];
			fixed (VkImage* pointer = swapImages)
			{
				device.Vk->vkGetSwapchainImagesKHR.Invoke(device.Handle, swapchain, &count, pointer);
			}

			presentSemaphores = new VkSemaphore[count];
			for (int i = 0; i < count; i++)
			{
				presentSemaphores[i] = device.CreateSemaphore();
			}

			swapWidth = extent.Width;
			swapHeight = extent.Height;
			swapStale = false;
			return true;
		}

		/// <summary>Gives up the swapchain and its semaphores: freed when the frames that present with them are done.</summary>
		private void DestroySwapchain(bool now)
		{
			long serial = now ? 0 : device.RecordingSerial;
			foreach (VkSemaphore semaphore in presentSemaphores)
			{
				device.Retire(RetiredKind.Semaphore, semaphore.VkHandle, 0, serial);
			}

			presentSemaphores = Array.Empty<VkSemaphore>();
			if (!swapchain.IsNull())
			{
				device.Retire(RetiredKind.Swapchain, swapchain.VkHandle, 0, serial);
				swapchain = default;
			}

			if (now)
			{
				device.Poll();
			}
		}

		private void Transition(VkCommandBuffer commands, VkImage image, VkImageLayout from, VkImageLayout to)
		{
			// From undefined: after the acquire, which the transfer stage waits for (the submission's semaphore).
			VkImageMemoryBarrier2 barrier = new VkImageMemoryBarrier2
			{
				SrcStageMask = from == VkImageLayout.Undefined ? Sync.Transfer : VkPipelineStageFlags2.AllCommandsBit,
				SrcAccessMask = from == VkImageLayout.Undefined ? VkAccessFlags2.None : VkAccessFlags2.MemoryWriteBit,
				DstStageMask = VkPipelineStageFlags2.AllCommandsBit,
				DstAccessMask = to == VkImageLayout.PresentSrcKHR ? VkAccessFlags2.None : VkAccessFlags2.MemoryWriteBit,
				OldLayout = from,
				NewLayout = to,
				SrcQueueFamilyIndex = -1,
				DstQueueFamilyIndex = -1,
				Image = image,
				SubresourceRange = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = 1 }
			};
			VkDependencyInfo dependency = new VkDependencyInfo { ImageMemoryBarrierCount = 1, ImageMemoryBarriers = &barrier };
			device.Vk->vkCmdPipelineBarrier2.Invoke(commands, &dependency);
		}
	}

	/// <summary>
	///     What a thread that only builds programs holds on Vulkan: nothing of the API's (programs are built without a
	///     context), only the mark that the thread may make them. It records no commands: the device's Flush and Finish
	///     do nothing on its thread (the device's recording is the drawing thread's).
	/// </summary>
	internal sealed class VulkanWorkerContext : GraphicsContext
	{
		public VulkanWorkerContext()
			: base(null)
		{ }

		public override bool IsCurrent => VulkanDevice.ContextOfThread == this;
		public override int SwapInterval { get; set; }
		public override GpuTexture Backbuffer => null;

		public override void MakeCurrent()
		{
			VulkanDevice.SetCurrent(this);
			SetCurrent(this);
		}

		public override void MakeNoneCurrent()
		{
			VulkanDevice.SetCurrent(null);
			SetCurrent(null);
		}

		public override void SwapBuffers()
		{ }
	}
}
