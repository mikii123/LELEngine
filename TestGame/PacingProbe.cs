using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using LELEngine;

namespace TestGame
{
	/// <summary>
	///     Frame pacing measurements. busy=low,high: every update spins the CPU until the time since the last present is
	///     somewhere between the two (milliseconds, a fixed sequence, the same every run), which puts the frames at the
	///     edge of a display's refresh (busy=13,17.2 at 60 Hz: some frames ready before the blank, some just after it).
	///     pacinglog=file: every frame's present interval, the swap's wait, the step the frame before advanced by, the
	///     time aimed at, what the display has shown of the presents (<see cref="LELEngine.Windowing.PresentStatistics" />:
	///     a visible window presented through DXGI) and how long asking took, written as CSV (flushed as it runs and when
	///     the process ends).
	/// </summary>
	internal sealed class PacingProbe
	{
		private readonly Window window;
		private readonly double low;
		private readonly double high;
		private readonly StreamWriter log;
		private uint state = 12345;
		private int frame;

		private PacingProbe(Window window, double low, double high, string logPath)
		{
			this.window = window;
			this.low = low;
			this.high = high;
			if (logPath != null)
			{
				log = new StreamWriter(logPath, false);
				log.WriteLine("frame,present_ms,swap_ms,previous_step_ms,target_ms,present_id,shown_id,shown_refresh,sync_refresh,sync_ms,statistics_us");
				AppDomain.CurrentDomain.ProcessExit += (_, _) => log.Flush();
			}
		}

		/// <summary>Hooks the probe into the window's updates when either option is given.</summary>
		public static void Install(Window window, string busy, string logPath)
		{
			if (busy == null && logPath == null)
			{
				return;
			}

			double low = 0.0;
			double high = 0.0;
			if (busy != null)
			{
				string[] parts = busy.Split(',');
				low = double.Parse(parts[0], CultureInfo.InvariantCulture);
				high = parts.Length > 1 ? double.Parse(parts[1], CultureInfo.InvariantCulture) : low;
			}

			PacingProbe probe = new PacingProbe(window, low, high, logPath);
			window.UpdateFrame += _ => probe.Update();
		}

		private void Update()
		{
			// The same sequence every run (a linear congruential generator).
			state = state * 1664525u + 1013904223u;
			double target = low + (high - low) * (state >> 8) / 16777216.0;
			long last = window.LastPresentTimestamp;
			if (high > 0.0 && last != 0)
			{
				long until = last + (long)(target * Stopwatch.Frequency / 1000.0);
				while (Stopwatch.GetTimestamp() < until)
				{
					// Spinning: the frame's own work, as far as the display is concerned.
				}
			}

			if (log != null)
			{
				// What the display showed of the presents so far, and what asking costs.
				long before = Stopwatch.GetTimestamp();
				bool known = window.Context.TryGetPresentStatistics(out LELEngine.Windowing.PresentStatistics shown);
				long after = Stopwatch.GetTimestamp();
				string statistics = known
					? string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3},{4:F3}", shown.Presented, shown.Shown, shown.ShownAtRefresh, shown.SyncRefresh, (last - shown.SyncTimestamp) * 1000.0 / Stopwatch.Frequency)
					: ",,,,";
				log.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0},{1:F4},{2:F4},{3:F4},{4:F3},{5},{6:F1}", frame, window.LastPresentInterval * 1000.0, Time.swapMs, Time.unscaledDeltaTime * 1000.0, target, statistics,
					(after - before) * 1000000.0 / Stopwatch.Frequency));
				if (frame % 120 == 0)
				{
					log.Flush();
				}
			}

			frame++;
		}
	}
}
