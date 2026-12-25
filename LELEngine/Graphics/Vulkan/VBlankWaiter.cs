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
	///     is ready before the blank goes out once it is over, so its frames reach the compositor at the same place of every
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
	///         Why past the blank's end and not at its beginning (2026-12-25): a window on an overlay plane is flipped by the
	///         driver, not composed, and a present with sync interval 0 asks for the flip at once: in the blank that is the
	///         refresh about to begin, after it the next one. Woken at the blank's beginning, the presents reached the driver
	///         0.25..2 ms later, half of them just before the end of a blank of 0.46 ms and half just after it, so the
	///         frames took one refresh or the other in turn: some shown twice, as many never, with every count of presents
	///         and refreshes even. The user saw ten frames a second missing. Past its end, all of them wait for the next.
	///     </para>
	///     <para>
	///         With DXGI and a single display the swapchain paces by default. <c>LEL_VULKAN_VBLANK=1</c>
	///         forces the monitor waiter, <c>LEL_VULKAN_VBLANK=0</c> forces swapchain pacing and <c>LEL_VULKAN_VBLANK=next</c>
	///         makes every present wait for the next blank, late or not, as it was (to compare the two on a machine).
	///     </para>
	/// </summary>
	internal sealed unsafe class VBlankWaiter : IDisposable
	{
		/// <summary>The longest a present waits for a blank, milliseconds (a monitor asleep: its blanks stop, the frames go on slowly).</summary>
		private const int TimeoutMilliseconds = 100;

		/// <summary>
		///     Presents go out this share of a refresh after its blank began, within the two bounds (seconds): past the
		///     blank's end. A blank is about 4 % of a refresh with a television's timings and 0.46 ms with a monitor's
		///     reduced ones, whatever the rate.
		/// </summary>
		private const double PastTheBlank = 0.06;
		private const double PastTheBlankLeast = 0.0006;
		private const double PastTheBlankMost = 0.002;

		private readonly IntPtr window;
		private readonly object gate = new object();
		private Thread thread;

		// The counting thread's once it runs (the factory is made before it starts).
		private void* factory;
		private void* output;
		private IntPtr monitor;
		private IntPtr timer;

		// Under `gate`: the blanks that are over, one is on now, the count the last present came after, the monitor's blank
		// cannot be waited for.
		private long blanks;
		private bool inBlank;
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
		public static VBlankWaiter TryCreate(IntPtr window, bool singleDisplayDxgi, out string why)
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

			// With no competing output clock, the swapchain's own pacing: Present(1) and its latency object.
			if (singleDisplayDxgi && string.IsNullOrEmpty(setting))
			{
				why = "single display, DXGI VSync";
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
		///     Returns once a vertical blank of the monitor the window is on has passed since the call before: at the end of
		///     the next one when none has (the frame is in time: it goes out right after the blank), at once when one has
		///     (the frame is late: waiting for another would lose a refresh), but never inside one
		///     (<see cref="PastTheBlank" />). Also after <see cref="TimeoutMilliseconds" /> without a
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
				while ((blanks == presentedAfter || inBlank) && !failed && !disposed)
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
					long asked = Stopwatch.GetTimestamp();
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
					// A wait that does not wait (an output that is switched off may return at once) must not spin a core.
					bool atOnce = now - asked < Stopwatch.Frequency / 20000;
					if (!atOnce)
					{
						lock (gate)
						{
							inBlank = true;
						}

						RestUntil(now + PastItsEnd(last != 0 ? now - last : 0));
					}

					lock (gate)
					{
						inBlank = false;
						blanks++;
						Monitor.PulseAll(gate);
					}

					if (atOnce)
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
				if (timer != IntPtr.Zero)
				{
					CloseHandle(timer);
					timer = IntPtr.Zero;
				}
			}
		}

		// Stopwatch ticks from a blank's beginning to where it is over for certain, by the time since the one before it
		// (0: not known; twice a refresh where one was missed: the upper bound holds it).
		private static long PastItsEnd(long sinceLast)
		{
			double refresh = sinceLast / (double)Stopwatch.Frequency;
			return (long)(Math.Clamp(refresh * PastTheBlank, PastTheBlankLeast, PastTheBlankMost) * Stopwatch.Frequency);
		}

		// Sleeps until a moment a millisecond or two away, by half milliseconds on a high resolution timer: its grain (half
		// a millisecond asked for comes back after 0.52..0.72, 0.9 after 1..2; Thread.Sleep may take 15.6). What is left
		// after that, and systems without such a timer: spinning.
		private void RestUntil(long until)
		{
			if (timer == IntPtr.Zero)
			{
				timer = CreateWaitableTimerExW(IntPtr.Zero, null, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
			}

			long due = -5000;
			long left;
			while ((left = until - Stopwatch.GetTimestamp()) > 0 && !disposed)
			{
				if (left > Stopwatch.Frequency / 2500 && timer != IntPtr.Zero && SetWaitableTimer(timer, &due, 0, IntPtr.Zero, IntPtr.Zero, 0) != 0)
				{
					WaitForSingleObjectEx(timer, 20, 0);
				}
				else
				{
					Thread.SpinWait(20);
				}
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
