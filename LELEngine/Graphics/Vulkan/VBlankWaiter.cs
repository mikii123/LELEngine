using System;
using System.Diagnostics;
using System.Threading;
using static LELEngine.Graphics.Vulkan.DxgiInterop;

namespace LELEngine.Graphics.Vulkan
{
	/// <summary>
	///     The vertical blanks of the monitor a window is on (Windows: the DXGI output of the window's monitor,
	///     <c>IDXGIOutput::WaitForVBlank</c>; found again when the window moves to another monitor), counted by a thread
	///     of its own. Under vsync a Vulkan window presents one frame a blank (<see cref="VulkanContext" />): a frame that
	///     is ready before the blank goes out right after it, so its frames reach the compositor at the same place of every
	///     refresh of its own monitor, as OpenGL's swaps return there; a frame that is ready after it goes out at once.
	///     <para>
	///         Why after the blank: a window's presents go through the compositor, which composes on the clock of the
	///         fastest monitor (240 Hz beside a 74.97 Hz one): presented when the compositor took them, a 75 Hz window's
	///         frames came at 12.5, 12.5, 12.5, 12.5, 16.7 ms, the pattern slipping every 2.2 s as the two clocks slid past
	///         each other, and there the user saw a hitch in a steady rhythm that never happened on OpenGL (whose swaps
	///         returned in the slow monitor's blank), through a Vulkan swapchain and through DXGI alike (the user's
	///         sessions, 2026-12-14). The reading, not measured on the screen: near the slip a frame reaches the compositor
	///         around the moment the slow monitor takes one, and is shown a refresh late or early. Right after the blank, a
	///         frame always has most of a refresh to be composed in time.
	///     </para>
	///     <para>
	///         Why a late frame does not wait (2026-12-19): the wait was for the next blank whenever it was asked for, so
	///         a frame that took a tenth of a millisecond longer than the refresh waited a whole further one. A game whose
	///         frames take 9 ms of a 10.5 ms refresh (a 95 Hz display) lost one refresh in six that way, in runs, and the
	///         frame pacing answered with the game slowing down and speeding up (the user's sessions). Now a blank that has
	///         passed since the present before is the frame's: it is late by what it overran, the next one starts that
	///         much later and catches up from its own spare time, and a refresh is lost only when the frames are behind by
	///         a whole one. Frames that always take longer than a refresh come at their own rate instead of every other
	///         refresh.
	///     </para>
	///     <para>
	///         <c>LEL_VULKAN_VBLANK=0</c> turns it off (presents as the swapchain paces them); <c>LEL_VULKAN_VBLANK=next</c>
	///         makes every present wait for the next blank, late or not, as it was (to compare the two on a machine).
	///     </para>
	/// </summary>
	internal sealed unsafe class VBlankWaiter : IDisposable
	{
		/// <summary>The longest a present waits for a blank, milliseconds (a monitor asleep: its blanks stop, the frames go on slowly).</summary>
		private const int TimeoutMilliseconds = 100;

		private readonly IntPtr window;
		private readonly object gate = new object();
		private Thread thread;

		// The counting thread's once it runs (the factory is made before it starts).
		private void* factory;
		private void* output;
		private IntPtr monitor;

		// Under `gate`: the blanks counted, the count the last present came after, the monitor's blank cannot be waited for.
		private long blanks;
		private long presentedAfter;
		private bool failed;

		private volatile bool disposed;

		/// <summary>LEL_VULKAN_VBLANK=next: every present waits for the next blank, a late frame too.</summary>
		private readonly bool alwaysNext;

		private VBlankWaiter(IntPtr window, bool alwaysNext)
		{
			this.window = window;
			this.alwaysNext = alwaysNext;
		}

		/// <summary>A waiter for the window (null with <paramref name="why" /> when there is none: not Windows, turned off, no DXGI).</summary>
		public static VBlankWaiter TryCreate(IntPtr window, out string why)
		{
			if (!OperatingSystem.IsWindows() || window == IntPtr.Zero)
			{
				why = "not a Windows window";
				return null;
			}

			string setting = Environment.GetEnvironmentVariable("LEL_VULKAN_VBLANK");
			if (setting == "0")
			{
				why = "LEL_VULKAN_VBLANK=0";
				return null;
			}

			VBlankWaiter waiter = new VBlankWaiter(window, setting == "next");
			try
			{
				waiter.CreateFactory();
				waiter.thread = new Thread(waiter.Count) { IsBackground = true, Name = "Vertical blanks", Priority = ThreadPriority.Highest };
				waiter.thread.Start();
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
		///     Returns once a vertical blank of the monitor the window is on has passed since the call before: at the next
		///     one when none has (the frame is in time: it goes out right after the blank), at once when one has (the frame
		///     is late: waiting for another would lose a refresh). Also after <see cref="TimeoutMilliseconds" /> without a
		///     blank. False at once when the monitor's output cannot be found or its wait fails (the caller presents as it
		///     would without).
		/// </summary>
		public bool Wait()
		{
			lock (gate)
			{
				if (alwaysNext)
				{
					presentedAfter = blanks;
				}

				long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency * TimeoutMilliseconds / 1000;
				while (blanks == presentedAfter && !failed && !disposed)
				{
					long left = (deadline - Stopwatch.GetTimestamp()) * 1000 / Stopwatch.Frequency;
					if (left <= 0)
					{
						break;
					}

					Monitor.Wait(gate, (int)left);
				}

				if (failed || disposed)
				{
					return false;
				}

				presentedAfter = blanks;
				return true;
			}
		}

		public void Dispose()
		{
			if (disposed)
			{
				return;
			}

			disposed = true;
			lock (gate)
			{
				Monitor.PulseAll(gate);
			}

			if (thread == null)
			{
				Release(ref output);
				Release(ref factory);
				return;
			}

			// The thread is in a wait for the blank (a refresh, unless the monitor sleeps): it lets go of the output and
			// the factory itself when it comes back from it.
			if (thread != Thread.CurrentThread)
			{
				thread.Join(TimeoutMilliseconds);
			}
		}

		// The thread: counts the blanks of the window's monitor until the waiter is disposed or a wait fails.
		private void Count()
		{
			try
			{
				long last = 0;
				while (!disposed)
				{
					if (!WaitForNextBlank())
					{
						lock (gate)
						{
							failed = true;
							Monitor.PulseAll(gate);
						}

						return;
					}

					long now = Stopwatch.GetTimestamp();
					lock (gate)
					{
						blanks++;
						Monitor.PulseAll(gate);
					}

					// A wait that does not wait (an output that is switched off may return at once) must not spin a core.
					if (last != 0 && now - last < Stopwatch.Frequency / 2000)
					{
						Thread.Sleep(1);
					}

					last = now;
				}
			}
			finally
			{
				Release(ref output);
				Release(ref factory);
			}
		}

		// Returns at the next vertical blank of the monitor the window is on now; false when its output cannot be found
		// or the wait fails.
		private bool WaitForNextBlank()
		{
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
