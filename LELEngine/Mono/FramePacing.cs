using System;

namespace LELEngine
{
	/// <summary>
	///     How far each frame advances the game (<see cref="Time.deltaTime" />): the time between the frames the screen
	///     shows, made even. The frames' rate is the mean of the last intervals between presents (<see cref="History" />),
	///     those far from the newest ones' median left out (a hitch, the quick presents after it). Under vsync, when that
	///     rate is a whole number of refresh periods, the steps lock onto exactly that many periods of the display as
	///     measured (<see cref="MeasuredRefreshPeriod" />: a "75 Hz" monitor refreshes at 74.97 Hz); otherwise they follow
	///     the rate. A small change of the step goes over smoothly (<see cref="StepSettle" />: a lock taken or lost), the
	///     rate changing is followed at once (<see cref="JumpShare" />, <see cref="RateChange" />), another display starts
	///     the history again. What the steps take away (a
	///     lost refresh, a change of rate) is owed: past half a step of it, smoothed over a few frames, it is paid back a
	///     little every frame, so the game's clock stays with the real one without a jump. A stall longer than a quarter
	///     of a second is passed on as it is (nothing to make even).
	///     <para>
	///         Why: the game moved by the measured time of the frame before, with the CPU's noise in it, while the display
	///         shows frames at an even rate: under vsync at 60 Hz a camera flying at 78 m/s moved 0.9 m in one frame and
	///         1.8 m in the next (an even 1.3 m was right), which the eye sees as stutter.
	///     </para>
	///     <para>
	///         Why a mean and not the median of 8 it was until 2026-12-14: where presents return on a compositor's clock
	///         that is not the display's (Vulkan in a window under DWM on Windows, with a 240 Hz monitor beside a 75 Hz
	///         one), a 75 Hz stream of frames comes back 12.5, 12.5, 12.5, 12.5, 16.7 ms apart (whole ticks of 4.17 ms).
	///         Their median, 12.5 ms, was 6.25 % off a refresh, just outside the snap: the steps went 12.5..14.3 ms with
	///         the debt paid back in bursts while the display showed one frame a refresh. Their mean is the refresh. And
	///         the system's whole hertz left a drift of 0.006 ms a frame that the debt paid back as a step of 5 % every
	///         second and a half: hence the measured period, and a payback that starts from nothing past the dead band.
	///     </para>
	///     <para>
	///         Snapping each interval on its own was tried first: when frames take longer than a refresh and the swap does
	///         not wait (a remote desktop's display), 36 ms frames snapped to 33.3 and the debt paid back made the steps
	///         uneven again. A rate that is not near a whole number of refreshes is taken as it is.
	///     </para>
	/// </summary>
	public sealed class FramePacing
	{
		#region PublicFields

		/// <summary>Seconds of one refresh of the display the window is on, as the system names it (0: not known).</summary>
		public double RefreshPeriod;

		/// <summary>Presents wait for the display's refresh.</summary>
		public bool VSync;

		/// <summary>A rate within this share of a period from a whole number of periods locks onto that number.</summary>
		public const double SnapTolerance = 0.06;

		/// <summary>A lock holds while the rate stays within this share of a period of its number (it is not lost and taken again at the edge).</summary>
		public const double LockTolerance = 0.1;

		/// <summary>The measured refresh period stays within this share of the system's (a display's real rate is off its named one by a few hundredths of a hertz).</summary>
		public const double MaxRefreshError = 0.01;

		/// <summary>Seconds over which the measured refresh period follows the rate.</summary>
		public const double RefreshSettle = 2.0;

		/// <summary>
		///     The measured refresh period follows only a history whose intervals all lie within these shares of a step:
		///     a compositor's ticks (one step a tick shorter or longer) do, a lost refresh (two) does not.
		/// </summary>
		public const double CleanLow = 0.4;

		/// <inheritdoc cref="CleanLow" />
		public const double CleanHigh = 1.8;

		/// <summary>Seconds over which a step goes over to a new value within <see cref="JumpShare" /> of it (a lock taken or lost).</summary>
		public const double StepSettle = 0.25;

		/// <summary>A step this share or more off the new one takes it at once: the frames' rate changed (half the rate, another monitor).</summary>
		public const double JumpShare = 0.25;

		/// <summary>Intervals the rate is the mean of.</summary>
		public const int History = 16;

		/// <summary>The newest intervals whose median the others are measured against; the first frames (after the start, a stall) are passed on as they are until there are this many.</summary>
		public const int Recent = 8;

		/// <summary>Intervals more than this many times that median (or less than it divided by this) are left out of the rate: the time they take is owed instead.</summary>
		public const double Band = 2.5;

		/// <summary>The newest intervals' mean this share off the history's: the rate changed, and it is their mean.</summary>
		public const double RateChange = 0.15;

		/// <summary>Longer intervals are passed on as they are (and the history starts again).</summary>
		public const double MaxSmoothed = 0.25;

		/// <summary>The share of the debt past the dead band paid back each frame.</summary>
		public const double Payback = 0.1;

		/// <summary>A frame pays back at most this share of its step.</summary>
		public const double MaxPayback = 0.1;

		/// <summary>Debt up to this share of a step is left alone (the intervals' own noise, a compositor's ticks).</summary>
		public const double DebtDeadband = 0.5;

		/// <summary>The share of the way the smoothed debt goes to the debt each frame: an interval's noise averages out before anything is paid.</summary>
		public const double DebtSmoothing = 0.125;

		/// <summary>Seconds the paced clock is behind the real one (what is still to be paid back).</summary>
		public double Debt => debt;

		/// <summary>
		///     Seconds of one refresh of the display as the presents measure it: the system's period at first and after
		///     the display changed, then the rate over a whole number of refreshes while the steps are locked onto them
		///     (within <see cref="MaxRefreshError" /> of the system's).
		/// </summary>
		public double MeasuredRefreshPeriod => measuredRefresh > 0.0 ? measuredRefresh : RefreshPeriod;

		/// <summary>The steps are a whole number of the display's refreshes (<see cref="Refreshes" />): vsync on and a steady rate.</summary>
		public bool Locked => locked;

		/// <summary>The refreshes a step takes while <see cref="Locked" />, else 0.</summary>
		public int Refreshes => locked ? refreshes : 0;

		/// <summary>Seconds a frame advances the game by, before what it pays back (0 until the history has <see cref="Recent" /> intervals).</summary>
		public double Step => step;

		#endregion

		#region PrivateFields

		private readonly double[] recent = new double[History];
		private readonly double[] sorted = new double[Recent];
		private int count;
		private int next;
		private double step;
		private double debt;
		private double smoothedDebt;
		private bool locked;
		private int refreshes;
		private double measuredRefresh;
		private double measuredFrom;

		#endregion

		#region PublicMethods

		/// <summary>The time the frame advances the game by, from <paramref name="interval" />: seconds between the last two presents.</summary>
		public double Next(double interval)
		{
			if (interval <= 0.0)
			{
				return 0.0;
			}

			if (RefreshPeriod != measuredFrom)
			{
				// Another display, or its mode changed: what was measured was another one's, and the frames' rate starts
				// again (the steps of a 75 Hz monitor paid back on a 240 Hz one would run the game ahead for seconds).
				measuredFrom = RefreshPeriod;
				measuredRefresh = RefreshPeriod;
				Reset();
			}

			if (interval > MaxSmoothed)
			{
				Reset();
				return interval;
			}

			recent[next] = interval;
			next = (next + 1) % History;
			count = Math.Min(count + 1, History);
			if (count < Recent)
			{
				// The first frames (after the start, after a stall) as they are: a mean of a few loading frames would run
				// the game fast for a while and then slow to pay it back.
				return interval;
			}

			double aim = Rate();
			if (VSync && RefreshPeriod > 0.0)
			{
				aim = LockOntoRefreshes(aim);
			}
			else
			{
				locked = false;
			}

			// A small change (a lock taken or lost) goes over smoothly; a big one is the frames' rate changing (half the
			// rate, another monitor): followed at once, as the frames come at it now.
			step = step > 0.0 && Math.Abs(aim - step) <= JumpShare * step ? step + (aim - step) * Math.Min(1.0, step / StepSettle) : aim;

			// The debt is smoothed before anything is paid: presents on a compositor's ticks are one tick early or late
			// in turn and that only averages out over a few frames; a refresh lost stays. Only what is past the dead band
			// is paid back, a tenth of it a frame, so the steps change smoothly and the noise never pays anything.
			debt += interval - step;
			smoothedDebt += (debt - smoothedDebt) * DebtSmoothing;
			double excess = Math.Abs(smoothedDebt) - DebtDeadband * step;
			double pay = excess > 0.0 ? Math.CopySign(Math.Min(excess * Payback, MaxPayback * step), smoothedDebt) : 0.0;
			debt -= pay;
			smoothedDebt -= pay;
			return step + pay;
		}

		/// <summary>Forgets the history, the step and the debt (a stall, a new window). The display's measured refresh stays: it is the same display.</summary>
		public void Reset()
		{
			count = 0;
			next = 0;
			step = 0.0;
			debt = 0.0;
			smoothedDebt = 0.0;
			locked = false;
		}

		#endregion

		#region PrivateMethods

		// The mean of the history's intervals near the newest ones' median: the frames' rate, with a hitch and the quick
		// presents after it left out. Two tick lengths in turn (12.5 and 16.7 ms, or 4.2 and 8.3) are both near it. When
		// the newest intervals' own mean is far from it, theirs.
		private double Rate()
		{
			for (int i = 0; i < Recent; i++)
			{
				sorted[i] = recent[(next - 1 - i + History) % History];
			}

			Array.Sort(sorted);
			double median = 0.5 * (sorted[Recent / 2 - 1] + sorted[Recent / 2]);
			double low = median / Band;
			double high = median * Band;
			double all = BandMean(recent, count, low, high);
			double newest = BandMean(sorted, Recent, low, high);
			if (all <= 0.0)
			{
				return median;
			}

			// The newest intervals' mean far from the history's: the rate changed (half the rate), and the history's older
			// intervals would hold the steps back for a dozen frames while the debt piles up. A compositor's ticks average
			// out within the newest ones (a few percent), a lost refresh moves them by a sixteenth.
			return newest > 0.0 && Math.Abs(newest / all - 1.0) > RateChange ? newest : all;
		}

		// The mean of the first `length` values within low..high (0 when none is).
		private static double BandMean(double[] values, int length, double low, double high)
		{
			double sum = 0.0;
			int inside = 0;
			for (int i = 0; i < length; i++)
			{
				double value = values[i];
				if (value >= low && value <= high)
				{
					sum += value;
					inside++;
				}
			}

			return inside > 0 ? sum / inside : 0.0;
		}

		// Under vsync a steady rate is a whole number of refreshes: that many of the display's own periods, measured from
		// the rate while locked. Not when the rate is off them (the frames take longer than a refresh and the swap does not
		// wait for it, a variable refresh rate display): the rate as it is then.
		private double LockOntoRefreshes(double rate)
		{
			double periods = rate / RefreshPeriod;
			int whole = (int)Math.Max(1.0, Math.Round(periods));
			double off = Math.Abs(periods - whole);
			bool holds = locked && whole == refreshes && off <= LockTolerance;
			if (off > SnapTolerance && !holds)
			{
				locked = false;
				return rate;
			}

			locked = true;
			refreshes = whole;
			double lockedStep = whole * measuredRefresh;
			if (Clean(lockedStep))
			{
				// The same share every frame: weighed by the interval, the long ones of a compositor's ticks (which raise
				// the rate as they come in) would count more and measure the refresh 0.1 % long.
				measuredRefresh += (rate / whole - measuredRefresh) * Math.Min(1.0, lockedStep / RefreshSettle);
				measuredRefresh = Math.Clamp(measuredRefresh, RefreshPeriod * (1.0 - MaxRefreshError), RefreshPeriod * (1.0 + MaxRefreshError));
				lockedStep = whole * measuredRefresh;
			}

			return lockedStep;
		}

		// Every interval of the history within CleanLow..CleanHigh of the step: nothing lost or doubled in it.
		private bool Clean(double lockedStep)
		{
			for (int i = 0; i < count; i++)
			{
				double share = recent[i] / lockedStep;
				if (share < CleanLow || share > CleanHigh)
				{
					return false;
				}
			}

			return true;
		}

		#endregion
	}
}
