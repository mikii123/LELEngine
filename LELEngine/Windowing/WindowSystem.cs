using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LELEngine.Graphics;
using LELEngine.Interop.Glfw;
using LELEngine.Interop.Vulkan;
using LELEngine.Mathematics;

namespace LELEngine.Windowing
{
	/// <summary>
	///     The windowing library (GLFW, through the engine's own bindings): started once, on the thread that will own the
	///     windows.
	/// </summary>
	public static class WindowSystem
	{
		private static bool initialized;
		private static readonly object sync = new object();

		/// <summary>The last error GLFW reported (window creation's refusals arrive here before the exception).</summary>
		public static string LastError { get; private set; }

		/// <summary>GLFW was started (false in a host that never made a window).</summary>
		public static bool IsInitialized => initialized;

		/// <summary>
		///     Starts GLFW and installs an error callback that logs: a refused context version is a managed exception
		///     from the window's constructor, which callers catch to fall back to an older one.
		/// </summary>
		public static unsafe void EnsureInitialized()
		{
			if (initialized)
			{
				return;
			}

			lock (sync)
			{
				if (initialized)
				{
					return;
				}

				Glfw.SetErrorCallback(&OnError);
				// The windows' Vulkan surfaces come from the loader the device is made with. It is loaded when GLFW first asks
				// it for a function: never with OpenGL.
				Glfw.InitVulkanLoader(&VulkanLoader.GetInstanceProcAddr);
				if (!Glfw.Init())
				{
					GlfwErrorCode code = Glfw.GetError(out string description);
					throw new InvalidOperationException($"GLFW could not be initialized: {code} ({description}).");
				}

				initialized = true;
			}
		}

		/// <summary>Seconds since GLFW started.</summary>
		public static double Time => Glfw.GetTime();

		/// <summary>A graphics context is current on the calling thread (any thread may ask).</summary>
		public static bool HasCurrentContext => GraphicsContext.HasCurrent;

		/// <summary>Wakes the thread waiting in <see cref="NativeWindow.ProcessEvents(double)" />; any thread may call.</summary>
		public static void PostEmptyEvent()
		{
			Glfw.PostEmptyEvent();
		}

		/// <summary>GLFW's error callback, on the thread the error happened on.</summary>
		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static unsafe void OnError(GlfwErrorCode error, byte* description)
		{
			try
			{
				string text = $"{error}: {Marshal.PtrToStringUTF8((IntPtr)description)}";
				LastError = text;
				Console.WriteLine("[GLFW] " + text);
			}
			catch (Exception)
			{
				// The log could not be written: no exception may cross GLFW's frames, and LastError has the error.
			}
		}
	}

	/// <summary>
	///     What the display has shown of a window's presents (<see cref="GraphicsContext.TryGetPresentStatistics" />). A
	///     swap's return says when the frame was handed over, not when the screen showed it: a frame handed over late can
	///     be shown a refresh later, or never when the next one overtakes it, while the swaps come back evenly.
	///     From one read to the next: <see cref="Shown" /> going up by one with <see cref="ShownAtRefresh" /> up by two is
	///     a frame the screen showed twice; <see cref="Shown" /> up by two with <see cref="ShownAtRefresh" /> up by one is
	///     a frame it never showed. The counts wrap and start again with a new swapchain.
	/// </summary>
	public struct PresentStatistics
	{
		/// <summary>The number of the last present made.</summary>
		public uint Presented;

		/// <summary>The number of the newest present the display has shown.</summary>
		public uint Shown;

		/// <summary>The display's count of refreshes at the one that present was first shown at.</summary>
		public uint ShownAtRefresh;

		/// <summary>The display's count of refreshes at the blank the system last took the time of.</summary>
		public uint SyncRefresh;

		/// <summary>When that blank was (<see cref="System.Diagnostics.Stopwatch.GetTimestamp" /> ticks on Windows).</summary>
		public long SyncTimestamp;
	}

	/// <summary>
	///     A window's graphics context: what the engine's graphics commands (<see cref="GL" />) draw into when the
	///     window is the target. With the OpenGL backend it is the window's OpenGL context; with the Vulkan backend
	///     the window's swap chain and the command state of the thread that made it current.
	/// </summary>
	public abstract class GraphicsContext
	{
		private protected GraphicsContext(GlfwWindow window)
		{
			Window = window;
		}

		/// <summary>The GLFW window the context belongs to (null for a context without a window, and once the window is destroyed).</summary>
		internal GlfwWindow Window { get; private set; }

		public IntPtr WindowPtr => Window.Handle;

		/// <summary>The context is current on the calling thread.</summary>
		public abstract bool IsCurrent { get; }

		/// <summary>Frames the swap waits for: 0 presents at once, 1 waits for the display's refresh.</summary>
		public abstract int SwapInterval { get; set; }

		public abstract void MakeCurrent();

		/// <summary>Releases the calling thread's context, so that another thread can take it.</summary>
		public abstract void MakeNoneCurrent();

		/// <summary>Presents what was drawn into the window's default framebuffer.</summary>
		public abstract void SwapBuffers();

		/// <summary>
		///     The window's back buffer: what <see cref="SwapBuffers" /> shows. Ask for it every frame (a resized
		///     window has another).
		/// </summary>
		public abstract GpuTexture Backbuffer { get; }

		/// <summary>
		///     What the display has shown of the window's presents so far, where the system tells (a window presented
		///     through a DXGI swapchain); false where it does not. A call into the system: for what records, not for every
		///     frame of a game. The thread the context is current on.
		/// </summary>
		public virtual bool TryGetPresentStatistics(out PresentStatistics statistics)
		{
			statistics = default;
			return false;
		}

		/// <summary>Frees what the context holds of the graphics API (the window itself is the caller's).</summary>
		public virtual void Dispose()
		{ }

		/// <summary>The window is destroyed: its pointer is nobody's now, or another window's soon.</summary>
		internal void ForgetWindow()
		{
			Window = default;
		}

		[ThreadStatic]
		private static GraphicsContext current;

		/// <summary>The context current on the calling thread (null: none).</summary>
		public static GraphicsContext Current => current;

		/// <summary>A graphics context is current on the calling thread.</summary>
		public static bool HasCurrent => current != null;

		/// <summary>The native window whose context is current on the calling thread (zero: none).</summary>
		public static IntPtr CurrentWindowPtr => current != null ? current.WindowPtr : IntPtr.Zero;

		/// <summary>For the contexts themselves: what <see cref="MakeCurrent" /> and <see cref="MakeNoneCurrent" /> made of the calling thread.</summary>
		protected static void SetCurrent(GraphicsContext context)
		{
			current = context;
		}
	}

	public readonly struct VideoMode
	{
		public int Width { get; }
		public int Height { get; }
		public int RedBits { get; }
		public int GreenBits { get; }
		public int BlueBits { get; }
		public int RefreshRate { get; }

		internal VideoMode(GlfwVidMode mode)
		{
			Width = mode.Width;
			Height = mode.Height;
			RedBits = mode.RedBits;
			GreenBits = mode.GreenBits;
			BlueBits = mode.BlueBits;
			RefreshRate = mode.RefreshRate;
		}
	}

	/// <summary>A connected display, as it was when asked for.</summary>
	public sealed class MonitorInfo
	{
		private readonly VideoMode[] supportedVideoModes;

		internal MonitorInfo(GlfwMonitor monitor)
		{
			Handle = monitor;
			Name = Glfw.GetMonitorName(monitor);
			Glfw.GetMonitorPos(monitor, out int x, out int y);
			GlfwVidMode mode = Glfw.GetVideoMode(monitor);
			ClientArea = new Box2i(x, y, x + mode.Width, y + mode.Height);
			Glfw.GetMonitorWorkarea(monitor, out int workX, out int workY, out int workWidth, out int workHeight);
			WorkArea = new Box2i(workX, workY, workX + workWidth, workY + workHeight);
			Glfw.GetMonitorContentScale(monitor, out float horizontalScale, out float verticalScale);
			HorizontalScale = horizontalScale;
			VerticalScale = verticalScale;
			CurrentVideoMode = new VideoMode(mode);
			ReadOnlySpan<GlfwVidMode> modes = Glfw.GetVideoModes(monitor);
			supportedVideoModes = new VideoMode[modes.Length];
			for (int i = 0; i < modes.Length; i++)
			{
				supportedVideoModes[i] = new VideoMode(modes[i]);
			}
		}

		/// <summary>GLFW's monitor.</summary>
		internal GlfwMonitor Handle { get; }

		public string Name { get; }

		/// <summary>The display's rectangle on the desktop, in screen coordinates.</summary>
		public Box2i ClientArea { get; }

		/// <summary>The rectangle not taken by the system's bars.</summary>
		public Box2i WorkArea { get; }

		public int HorizontalResolution => ClientArea.Size.X;
		public int VerticalResolution => ClientArea.Size.Y;
		public float HorizontalScale { get; }
		public float VerticalScale { get; }
		public VideoMode CurrentVideoMode { get; }
		public IReadOnlyList<VideoMode> SupportedVideoModes => supportedVideoModes;
	}

	public static class Monitors
	{
		public static MonitorInfo GetPrimaryMonitor()
		{
			WindowSystem.EnsureInitialized();
			GlfwMonitor primary = Glfw.GetPrimaryMonitor();
			if (primary.IsNull)
			{
				throw new InvalidOperationException("No monitor is connected");
			}

			return new MonitorInfo(primary);
		}

		public static List<MonitorInfo> GetMonitors()
		{
			WindowSystem.EnsureInitialized();
			ReadOnlySpan<GlfwMonitor> monitors = Glfw.GetMonitors();
			List<MonitorInfo> result = new List<MonitorInfo>(monitors.Length);
			for (int i = 0; i < monitors.Length; i++)
			{
				result.Add(new MonitorInfo(monitors[i]));
			}

			return result;
		}

		/// <summary>
		///     The monitor a window is on: its fullscreen monitor, else the one its client rectangle overlaps most.
		/// </summary>
		public static MonitorInfo GetMonitorFromWindow(NativeWindow window)
		{
			GlfwMonitor fullscreen = Glfw.GetWindowMonitor(window.Handle);
			if (!fullscreen.IsNull)
			{
				return new MonitorInfo(fullscreen);
			}

			Glfw.GetWindowPos(window.Handle, out int x, out int y);
			Glfw.GetWindowSize(window.Handle, out int width, out int height);
			Box2i area = new Box2i(x, y, x + width, y + height);
			List<MonitorInfo> monitors = GetMonitors();
			int selected = 0;
			for (int i = 0; i < monitors.Count; i++)
			{
				if (IntersectionArea(monitors[i].ClientArea, area) > IntersectionArea(monitors[selected].ClientArea, area))
				{
					selected = i;
				}
			}

			return monitors[selected];
		}

		private static int IntersectionArea(Box2i a, Box2i b)
		{
			Box2i area = Box2i.Intersect(a, b);
			return area.Size.X * area.Size.Y;
		}
	}
}
