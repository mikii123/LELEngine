using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LELEngine.Editor
{
	/// <summary>
	///     What a play session recording reads of the display and the machine, past what the engine measures itself (Windows;
	///     elsewhere nothing is known and the columns stay empty):
	///     <list type="bullet">
	///         <item>
	///             where the monitor the editor is on is scanning when a frame's swap returns (<see cref="SampleScanLine" />):
	///             whether presents keep their place against the monitor's own refresh or drift through it. A swap's
	///             return says when the engine was let go, not what the screen showed; with monitors of different refresh
	///             rates the compositor runs on the fastest one's clock and a window on the slower one can repeat and drop
	///             frames that the engine sees as even.
	///         </item>
	///         <item>the compositor's (DWM's) clock: its refresh rate, the frames it composed, where its refresh was.</item>
	///         <item>how busy the machine was: this process's share of every core and the whole system's.</item>
	///     </list>
	///     Each read is a call into the system of a few microseconds, made only while a session records.
	/// </summary>
	internal sealed class DisplayTiming : IDisposable
	{
		#region PublicFields

		/// <summary>The scan line the window's monitor was at when the last swap returned (-1: not read).</summary>
		public int ScanLine { get; private set; } = -1;

		/// <summary>The monitor was in its vertical blank when the last swap returned.</summary>
		public bool InVerticalBlank { get; private set; }

		/// <summary>The swap the scan line was read at (its <see cref="Stopwatch.GetTimestamp" />; 0: none).</summary>
		public long ScanTimestamp { get; private set; }

		/// <summary>The GDI name of the monitor the scan line is read from ("\\.\DISPLAY2"; null: none).</summary>
		public string MonitorDevice { get; private set; }

		#endregion

		#region PrivateFields

		private readonly bool windows = OperatingSystem.IsWindows();
		private IntPtr monitor;
		private uint adapter;
		private uint source;
		private bool adapterOpen;

		// The CPU's times at the last read (100 ns units), and when it was.
		private long systemIdle;
		private long systemKernel;
		private long systemUser;
		private long processKernel;
		private long processUser;
		private long cpuRead;

		#endregion

		#region PublicMethods

		/// <summary>
		///     The scan line is read from the monitor at this point of the desktop from now on (the window's middle): opened
		///     again when that is another monitor. Main thread.
		/// </summary>
		public void FollowMonitorAt(int x, int y)
		{
			if (!windows)
			{
				return;
			}

			IntPtr at = MonitorFromPoint(new Point { X = x, Y = y }, MonitorDefaultToNearest);
			if (at == monitor && (adapterOpen || at == IntPtr.Zero))
			{
				return;
			}

			CloseAdapter();
			monitor = at;
			MonitorDevice = null;
			if (at == IntPtr.Zero)
			{
				return;
			}

			var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
			if (!GetMonitorInfoW(at, ref info))
			{
				return;
			}

			MonitorDevice = info.Device;
			IntPtr dc = CreateDCW(null, info.Device, IntPtr.Zero, IntPtr.Zero);
			if (dc == IntPtr.Zero)
			{
				return;
			}

			try
			{
				var open = new OpenAdapterFromHdc { Dc = dc };
				if (D3DKMTOpenAdapterFromHdc(ref open) == 0)
				{
					adapter = open.Adapter;
					source = open.VidPnSourceId;
					adapterOpen = true;
				}
			}
			finally
			{
				DeleteDC(dc);
			}
		}

		/// <summary>A swap returned at <paramref name="timestamp" />: where the window's monitor is scanning now. Main thread.</summary>
		public void SampleScanLine(long timestamp)
		{
			if (!adapterOpen)
			{
				ScanLine = -1;
				return;
			}

			var scan = new GetScanLine { Adapter = adapter, VidPnSourceId = source };
			if (D3DKMTGetScanLine(ref scan) != 0)
			{
				// The adapter went away (a driver reset, the monitor unplugged): opened again at the next look.
				CloseAdapter();
				ScanLine = -1;
				return;
			}

			ScanLine = (int)scan.ScanLine;
			InVerticalBlank = scan.InVerticalBlank != 0;
			ScanTimestamp = timestamp;
		}

		/// <summary>The compositor's clock now; false when it cannot be read (not Windows, composition off).</summary>
		public bool ReadCompositor(out CompositorTiming timing)
		{
			timing = default;
			if (!windows)
			{
				return false;
			}

			var info = new DwmTimingInfo { Size = (uint)Marshal.SizeOf<DwmTimingInfo>() };
			if (DwmGetCompositionTimingInfo(IntPtr.Zero, ref info) != 0 || info.RefreshDenominator == 0)
			{
				return false;
			}

			timing = new CompositorTiming
			{
				RefreshHz = info.RefreshNumerator / (double)info.RefreshDenominator,
				ComposeHz = info.ComposeDenominator != 0 ? info.ComposeNumerator / (double)info.ComposeDenominator : 0.0,
				RefreshPeriod = (long)info.RefreshPeriod,
				VBlank = (long)info.VBlank,
				Refreshes = (long)info.Refreshes,
				Frames = (long)info.Frame,
				FramesLate = (long)info.FramesLate
			};
			return true;
		}

		/// <summary>
		///     Since the last call: this process's CPU time as a share of every core (100: all of them busy), and the whole
		///     system's busy share. False the first time, and when it cannot be read.
		/// </summary>
		public bool CpuLoad(out float processPercent, out float systemPercent)
		{
			processPercent = float.NaN;
			systemPercent = float.NaN;
			if (!windows || !GetSystemTimes(out long idle, out long kernel, out long user) || !GetProcessTimes(GetCurrentProcess(), out _, out _, out long ownKernel, out long ownUser))
			{
				return false;
			}

			long now = Stopwatch.GetTimestamp();
			bool known = cpuRead != 0;
			if (known)
			{
				// Kernel time includes the idle time.
				double systemTotal = kernel - systemKernel + (user - systemUser);
				double busy = systemTotal - (idle - systemIdle);
				double wall100ns = (now - cpuRead) * 1e7 / Stopwatch.Frequency;
				double own = ownKernel - processKernel + (ownUser - processUser);
				systemPercent = systemTotal > 0 ? (float)(100.0 * busy / systemTotal) : float.NaN;
				processPercent = wall100ns > 0 ? (float)(100.0 * own / (wall100ns * Environment.ProcessorCount)) : float.NaN;
			}

			systemIdle = idle;
			systemKernel = kernel;
			systemUser = user;
			processKernel = ownKernel;
			processUser = ownUser;
			cpuRead = now;
			return known;
		}

		public void Dispose()
		{
			CloseAdapter();
			monitor = IntPtr.Zero;
		}

		#endregion

		#region PrivateMethods

		private void CloseAdapter()
		{
			if (!adapterOpen)
			{
				return;
			}

			var close = new CloseAdapterArgs { Adapter = adapter };
			D3DKMTCloseAdapter(ref close);
			adapterOpen = false;
			monitor = IntPtr.Zero;
		}

		#endregion

		#region Native

		private const uint MonitorDefaultToNearest = 2;

		[StructLayout(LayoutKind.Sequential)]
		private struct Point
		{
			public int X;
			public int Y;
		}

		[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
		private struct MonitorInfoEx
		{
			public int Size;
			public int MonitorLeft, MonitorTop, MonitorRight, MonitorBottom;
			public int WorkLeft, WorkTop, WorkRight, WorkBottom;
			public uint Flags;

			[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
			public string Device;
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct OpenAdapterFromHdc
		{
			public IntPtr Dc;
			public uint Adapter;
			public uint LuidLow;
			public int LuidHigh;
			public uint VidPnSourceId;
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct GetScanLine
		{
			public uint Adapter;
			public uint VidPnSourceId;
			public byte InVerticalBlank;
			public uint ScanLine;
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct CloseAdapterArgs
		{
			public uint Adapter;
		}

		// DWM_TIMING_INFO (dwmapi.h, packed to 1 byte: 292 bytes). Read with no window (Windows 8.1 and later): the
		// compositor's own numbers.
		[StructLayout(LayoutKind.Sequential, Pack = 1)]
		private struct DwmTimingInfo
		{
			public uint Size;
			public uint RefreshNumerator;
			public uint RefreshDenominator;
			public ulong RefreshPeriod;
			public uint ComposeNumerator;
			public uint ComposeDenominator;
			public ulong VBlank;
			public ulong Refreshes;
			public uint DXRefresh;
			public ulong Compose;
			public ulong Frame;
			public uint DXPresent;
			public ulong RefreshFrame;
			public ulong FrameSubmitted;
			public uint DXPresentSubmitted;
			public ulong FrameConfirmed;
			public uint DXPresentConfirmed;
			public ulong RefreshConfirmed;
			public uint DXRefreshConfirmed;
			public ulong FramesLate;
			public uint FramesOutstanding;
			public ulong FrameDisplayed;
			public ulong QpcFrameDisplayed;
			public ulong RefreshFrameDisplayed;
			public ulong FrameComplete;
			public ulong QpcFrameComplete;
			public ulong FramePending;
			public ulong QpcFramePending;
			public ulong FramesDisplayed;
			public ulong FramesComplete;
			public ulong FramesPending;
			public ulong FramesAvailable;
			public ulong FramesDropped;
			public ulong FramesMissed;
			public ulong RefreshNextDisplayed;
			public ulong RefreshNextPresented;
			public ulong RefreshesDisplayed;
			public ulong RefreshesPresented;
			public ulong RefreshStarted;
			public ulong PixelsReceived;
			public ulong PixelsDrawn;
			public ulong BuffersEmpty;
		}

		[DllImport("user32.dll")]
		private static extern IntPtr MonitorFromPoint(Point point, uint flags);

		[DllImport("user32.dll", CharSet = CharSet.Unicode)]
		private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfoEx info);

		[DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
		private static extern IntPtr CreateDCW(string driver, string device, IntPtr output, IntPtr initData);

		[DllImport("gdi32.dll")]
		private static extern bool DeleteDC(IntPtr dc);

		[DllImport("gdi32.dll")]
		private static extern int D3DKMTOpenAdapterFromHdc(ref OpenAdapterFromHdc args);

		[DllImport("gdi32.dll")]
		private static extern int D3DKMTGetScanLine(ref GetScanLine args);

		[DllImport("gdi32.dll")]
		private static extern int D3DKMTCloseAdapter(ref CloseAdapterArgs args);

		[DllImport("dwmapi.dll")]
		private static extern int DwmGetCompositionTimingInfo(IntPtr window, ref DwmTimingInfo info);

		[DllImport("kernel32.dll")]
		private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

		[DllImport("kernel32.dll")]
		private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);

		[DllImport("kernel32.dll")]
		private static extern IntPtr GetCurrentProcess();

		#endregion
	}

	/// <summary>The compositor's clock at one moment (<see cref="DisplayTiming.ReadCompositor" />); times in Stopwatch ticks (QPC).</summary>
	internal struct CompositorTiming
	{
		public double RefreshHz;
		public double ComposeHz;
		public long RefreshPeriod;
		public long VBlank;
		public long Refreshes;
		public long Frames;
		public long FramesLate;
	}
}
