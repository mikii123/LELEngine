using System;
using static LELEngine.Graphics.Vulkan.DxgiInterop;

namespace LELEngine.Graphics.Vulkan
{
	/// <summary>
	///     Waits for the vertical blank of the monitor a window is on (Windows: the DXGI output of the window's monitor,
	///     <c>IDXGIOutput::WaitForVBlank</c>; found again when the window moves to another monitor). Under vsync a Vulkan
	///     window presents right after it (<see cref="VulkanContext" />), so its frames reach the compositor at the same
	///     place of every refresh of its own monitor, as OpenGL's swaps return there.
	///     <para>
	///         Why: a window's presents go through the compositor, which composes on the clock of the fastest monitor (240 Hz
	///         beside a 74.97 Hz one): presented when the compositor took them, a 75 Hz window's frames came at 12.5, 12.5,
	///         12.5, 12.5, 16.7 ms, the pattern slipping every 2.2 s as the two clocks slid past each other, and there the
	///         user saw a hitch in a steady rhythm that never happened on OpenGL (whose swaps returned in the slow monitor's
	///         blank), through a Vulkan swapchain and through DXGI alike (the user's sessions, 2026-12-14). The reading, not
	///         measured on the screen: near the slip a frame reaches the compositor around the moment the slow monitor takes
	///         one, and is shown a refresh late or early. Right after the blank, a frame always has most of a refresh to be
	///         composed in time.
	///     </para>
	///     <para>
	///         <c>LEL_VULKAN_VBLANK=0</c> turns it off (presents as the swapchain paces them).
	///     </para>
	/// </summary>
	internal sealed unsafe class VBlankWaiter : IDisposable
	{
		private readonly IntPtr window;
		private void* factory;
		private void* output;
		private IntPtr monitor;
		private bool disposed;

		private VBlankWaiter(IntPtr window)
		{
			this.window = window;
		}

		/// <summary>A waiter for the window (null with <paramref name="why" /> when there is none: not Windows, turned off, no DXGI).</summary>
		public static VBlankWaiter TryCreate(IntPtr window, out string why)
		{
			if (!OperatingSystem.IsWindows() || window == IntPtr.Zero)
			{
				why = "not a Windows window";
				return null;
			}

			if (Environment.GetEnvironmentVariable("LEL_VULKAN_VBLANK") == "0")
			{
				why = "LEL_VULKAN_VBLANK=0";
				return null;
			}

			VBlankWaiter waiter = new VBlankWaiter(window);
			try
			{
				waiter.CreateFactory();
				why = null;
				return waiter;
			}
			catch (Exception e) when (e is DxgiPresentException || e is DllNotFoundException || e is EntryPointNotFoundException)
			{
				why = e.Message;
				waiter.Dispose();
				return null;
			}
		}

		/// <summary>
		///     Returns at the next vertical blank of the monitor the window is on now; false at once when its output cannot be
		///     found or the wait fails (the caller presents as it would without).
		/// </summary>
		public bool Wait()
		{
			if (disposed)
			{
				return false;
			}

			IntPtr now = MonitorFromWindow(window, MONITOR_DEFAULTTONEAREST);
			if (now != monitor || output == null)
			{
				Release(ref output);
				monitor = now;
				output = FindOutput(now);
				if (output == null)
				{
					// The factory may predate the monitor (plugged in since): a new one sees it.
					Release(ref factory);
					try
					{
						CreateFactory();
						output = FindOutput(now);
					}
					catch (DxgiPresentException)
					{
						return false;
					}
				}
			}

			return output != null && WaitForVBlank(output) >= 0;
		}

		public void Dispose()
		{
			if (disposed)
			{
				return;
			}

			disposed = true;
			Release(ref output);
			Release(ref factory);
		}

		private void CreateFactory()
		{
			void* made = null;
			Guid id = IID_IDXGIFactory1;
			Check(CreateDXGIFactory2(0, &id, &made), "CreateDXGIFactory2");
			factory = made;
		}

		// The output of `target` among every adapter's (the window's monitor may be on another GPU than the one drawing).
		private void* FindOutput(IntPtr target)
		{
			if (factory == null || target == IntPtr.Zero)
			{
				return null;
			}

			for (uint a = 0;; a++)
			{
				void* adapter = null;
				if (EnumAdapters(factory, a, &adapter) < 0)
				{
					return null;
				}

				try
				{
					for (uint o = 0;; o++)
					{
						void* candidate = null;
						if (EnumOutputs(adapter, o, &candidate) < 0)
						{
							break;
						}

						if (OutputMonitor(candidate) == target)
						{
							return candidate;
						}

						Release(ref candidate);
					}
				}
				finally
				{
					Release(ref adapter);
				}
			}
		}
	}
}
