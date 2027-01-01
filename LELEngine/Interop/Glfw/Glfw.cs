using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace LELEngine.Interop.Glfw
{
	/// <summary>
	///     GLFW 3.5's functions that the engine uses, written after its header (glfw3.h): each is the C function of the
	///     same name without its "glfw". Strings are UTF-8 on the native side and are copied. Only the main thread (the one
	///     that started GLFW) may call them, but for those said to be of any thread.
	///     <para>
	///         Callbacks are function pointers to <see cref="UnmanagedCallersOnlyAttribute" /> methods: there is no delegate
	///         to keep alive, and no exception may leave them (the frames under them are GLFW's).
	///     </para>
	/// </summary>
	internal static unsafe class Glfw
	{
		/// <summary>glfw3.dll, libglfw3.so, libglfw3.dylib.</summary>
		private const string Library = "glfw3";

		/// <summary>GLFW_DONT_CARE: a refresh rate of the system's choice.</summary>
		public const int DontCare = -1;

		// The values of GlfwWindowHint.ClientApi.
		public const int NoApi = 0;
		public const int OpenGLApi = 0x00030001;
		public const int OpenGLESApi = 0x00030002;

		// The values of GlfwWindowHint.OpenGLProfile.
		public const int OpenGLAnyProfile = 0;
		public const int OpenGLCoreProfile = 0x00032001;
		public const int OpenGLCompatProfile = 0x00032002;

		#region Starting, errors, time

		/// <summary>
		///     The vkGetInstanceProcAddr GLFW takes Vulkan's functions from, instead of looking for a loader of its own. Read
		///     by <see cref="Init" />, called at the first use of Vulkan.
		/// </summary>
		[DllImport(Library, EntryPoint = "glfwInitVulkanLoader", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void InitVulkanLoader(delegate* unmanaged<nint, byte*, nint> getInstanceProcAddr);

		/// <summary>Starts the library; false with the reason in <see cref="GetError" />.</summary>
		public static bool Init()
		{
			return glfwInit() != 0;
		}

		/// <summary>The calling thread's last error, forgotten once read (any thread, also before <see cref="Init" />).</summary>
		public static GlfwErrorCode GetError(out string description)
		{
			byte* text;
			GlfwErrorCode code = glfwGetError(&text);
			description = Marshal.PtrToStringUTF8((nint)text);
			return code;
		}

		/// <summary>
		///     Called with the code and the UTF-8 description at every error, on the thread it happened on. May be set before
		///     <see cref="Init" />.
		/// </summary>
		[DllImport(Library, EntryPoint = "glfwSetErrorCallback", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern nint SetErrorCallback(delegate* unmanaged[Cdecl]<GlfwErrorCode, byte*, void> callback);

		/// <summary>Seconds since <see cref="Init" /> (any thread).</summary>
		[DllImport(Library, EntryPoint = "glfwGetTime", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern double GetTime();

		#endregion

		#region Monitors

		/// <summary>The connected monitors, the primary one first; empty without any. GLFW's own array: read it before the next events.</summary>
		public static ReadOnlySpan<GlfwMonitor> GetMonitors()
		{
			int count = 0;
			GlfwMonitor* monitors = glfwGetMonitors(&count);
			return monitors != null ? new ReadOnlySpan<GlfwMonitor>(monitors, count) : default;
		}

		/// <summary>The primary monitor; null when none is connected.</summary>
		[DllImport(Library, EntryPoint = "glfwGetPrimaryMonitor", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern GlfwMonitor GetPrimaryMonitor();

		/// <summary>Where the monitor starts on the desktop.</summary>
		public static void GetMonitorPos(GlfwMonitor monitor, out int x, out int y)
		{
			int left = 0;
			int top = 0;
			glfwGetMonitorPos(monitor, &left, &top);
			x = left;
			y = top;
		}

		/// <summary>The rectangle of the monitor that the system's bars leave, on the desktop.</summary>
		public static void GetMonitorWorkarea(GlfwMonitor monitor, out int x, out int y, out int width, out int height)
		{
			int left = 0;
			int top = 0;
			int w = 0;
			int h = 0;
			glfwGetMonitorWorkarea(monitor, &left, &top, &w, &h);
			x = left;
			y = top;
			width = w;
			height = h;
		}

		public static void GetMonitorContentScale(GlfwMonitor monitor, out float x, out float y)
		{
			float horizontal = 0f;
			float vertical = 0f;
			glfwGetMonitorContentScale(monitor, &horizontal, &vertical);
			x = horizontal;
			y = vertical;
		}

		public static string GetMonitorName(GlfwMonitor monitor)
		{
			return Marshal.PtrToStringUTF8((nint)glfwGetMonitorName(monitor));
		}

		/// <summary>
		///     The monitor's mode now (zeros when it cannot be read). Never of a null monitor: GLFW reads through the pointer,
		///     and nothing catches the access violation.
		/// </summary>
		public static GlfwVidMode GetVideoMode(GlfwMonitor monitor)
		{
			GlfwVidMode* mode = glfwGetVideoMode(monitor);
			return mode != null ? *mode : default;
		}

		/// <summary>The modes the monitor has. GLFW's own array: read it before the next events.</summary>
		public static ReadOnlySpan<GlfwVidMode> GetVideoModes(GlfwMonitor monitor)
		{
			int count = 0;
			GlfwVidMode* modes = glfwGetVideoModes(monitor, &count);
			return modes != null ? new ReadOnlySpan<GlfwVidMode>(modes, count) : default;
		}

		#endregion

		#region Windows

		[DllImport(Library, EntryPoint = "glfwWindowHint", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void WindowHint(GlfwWindowHint hint, int value);

		/// <summary>
		///     A window with the hints set before; throws with GLFW's error when it cannot be made (a context version the
		///     driver has not).
		/// </summary>
		/// <param name="monitor">The monitor it is fullscreen on; null: a window.</param>
		/// <param name="share">The window whose context's objects its context shares; null: none.</param>
		public static GlfwWindow CreateWindow(int width, int height, string title, GlfwMonitor monitor, GlfwWindow share)
		{
			ArgumentNullException.ThrowIfNull(title);
			GlfwWindow window;
			scoped Utf8StringMarshaller.ManagedToUnmanagedIn text = default;
			try
			{
				text.FromManaged(title, stackalloc byte[Utf8StringMarshaller.ManagedToUnmanagedIn.BufferSize]);
				window = glfwCreateWindow(width, height, text.ToUnmanaged(), monitor, share);
			}
			finally
			{
				text.Free();
			}

			if (window.IsNull)
			{
				GlfwErrorCode code = GetError(out string description);
				throw new InvalidOperationException($"GLFW could not create the window: {code} ({description}).");
			}

			return window;
		}

		/// <summary>Destroys the window and its context (not from a callback of it). No callback comes for it after.</summary>
		[DllImport(Library, EntryPoint = "glfwDestroyWindow", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void DestroyWindow(GlfwWindow window);

		/// <summary>The window was asked to close (any thread).</summary>
		public static bool WindowShouldClose(GlfwWindow window)
		{
			return glfwWindowShouldClose(window) != 0;
		}

		/// <summary>Asks the window to close, or takes that back (any thread).</summary>
		public static void SetWindowShouldClose(GlfwWindow window, bool value)
		{
			glfwSetWindowShouldClose(window, value ? 1 : 0);
		}

		public static void SetWindowTitle(GlfwWindow window, string title)
		{
			ArgumentNullException.ThrowIfNull(title);
			scoped Utf8StringMarshaller.ManagedToUnmanagedIn text = default;
			try
			{
				text.FromManaged(title, stackalloc byte[Utf8StringMarshaller.ManagedToUnmanagedIn.BufferSize]);
				glfwSetWindowTitle(window, text.ToUnmanaged());
			}
			finally
			{
				text.Free();
			}
		}

		/// <summary>Where the window's content starts on the desktop.</summary>
		public static void GetWindowPos(GlfwWindow window, out int x, out int y)
		{
			int left = 0;
			int top = 0;
			glfwGetWindowPos(window, &left, &top);
			x = left;
			y = top;
		}

		[DllImport(Library, EntryPoint = "glfwSetWindowPos", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void SetWindowPos(GlfwWindow window, int x, int y);

		/// <summary>The size of the window's content, in screen coordinates.</summary>
		public static void GetWindowSize(GlfwWindow window, out int width, out int height)
		{
			int w = 0;
			int h = 0;
			glfwGetWindowSize(window, &w, &h);
			width = w;
			height = h;
		}

		[DllImport(Library, EntryPoint = "glfwSetWindowSize", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void SetWindowSize(GlfwWindow window, int width, int height);

		/// <summary>The size of the window's content in pixels.</summary>
		public static void GetFramebufferSize(GlfwWindow window, out int width, out int height)
		{
			int w = 0;
			int h = 0;
			glfwGetFramebufferSize(window, &w, &h);
			width = w;
			height = h;
		}

		/// <summary>How far the window's frame reaches out of its content on each side.</summary>
		public static void GetWindowFrameSize(GlfwWindow window, out int left, out int top, out int right, out int bottom)
		{
			int l = 0;
			int t = 0;
			int r = 0;
			int b = 0;
			glfwGetWindowFrameSize(window, &l, &t, &r, &b);
			left = l;
			top = t;
			right = r;
			bottom = b;
		}

		/// <summary>0 (see-through) to 1 for the whole window with its frame.</summary>
		[DllImport(Library, EntryPoint = "glfwSetWindowOpacity", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void SetWindowOpacity(GlfwWindow window, float opacity);

		[DllImport(Library, EntryPoint = "glfwIconifyWindow", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void IconifyWindow(GlfwWindow window);

		[DllImport(Library, EntryPoint = "glfwRestoreWindow", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void RestoreWindow(GlfwWindow window);

		[DllImport(Library, EntryPoint = "glfwMaximizeWindow", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void MaximizeWindow(GlfwWindow window);

		[DllImport(Library, EntryPoint = "glfwShowWindow", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void ShowWindow(GlfwWindow window);

		[DllImport(Library, EntryPoint = "glfwHideWindow", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void HideWindow(GlfwWindow window);

		/// <summary>Brings the window to the front and gives it the keyboard.</summary>
		[DllImport(Library, EntryPoint = "glfwFocusWindow", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void FocusWindow(GlfwWindow window);

		/// <summary>The monitor the window is fullscreen on; null when it is not.</summary>
		[DllImport(Library, EntryPoint = "glfwGetWindowMonitor", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern GlfwMonitor GetWindowMonitor(GlfwWindow window);

		/// <summary>Makes the window fullscreen on a monitor, or (a null monitor) a window at this place again.</summary>
		[DllImport(Library, EntryPoint = "glfwSetWindowMonitor", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void SetWindowMonitor(GlfwWindow window, GlfwMonitor monitor, int x, int y, int width, int height, int refreshRate);

		[DllImport(Library, EntryPoint = "glfwGetWindowAttrib", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern int GetWindowAttrib(GlfwWindow window, GlfwWindowAttrib attribute);

		[DllImport(Library, EntryPoint = "glfwSetWindowAttrib", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void SetWindowAttrib(GlfwWindow window, GlfwWindowAttrib attribute, int value);

		/// <summary>A value of the engine's kept with the window (any thread).</summary>
		[DllImport(Library, EntryPoint = "glfwSetWindowUserPointer", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void SetWindowUserPointer(GlfwWindow window, nint pointer);

		/// <summary>What <see cref="SetWindowUserPointer" /> kept with the window; zero at first (any thread).</summary>
		[DllImport(Library, EntryPoint = "glfwGetWindowUserPointer", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern nint GetWindowUserPointer(GlfwWindow window);

		/// <summary>The window's HWND. Windows only: the libraries of the other systems have no such function.</summary>
		[DllImport(Library, EntryPoint = "glfwGetWin32Window", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern nint GetWin32Window(GlfwWindow window);

		#endregion

		#region Events

		// Each returns the callback set before it (null: none).

		[DllImport(Library, EntryPoint = "glfwSetWindowPosCallback", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern nint SetWindowPosCallback(GlfwWindow window, delegate* unmanaged[Cdecl]<GlfwWindow, int, int, void> callback);

		[DllImport(Library, EntryPoint = "glfwSetWindowSizeCallback", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern nint SetWindowSizeCallback(GlfwWindow window, delegate* unmanaged[Cdecl]<GlfwWindow, int, int, void> callback);

		[DllImport(Library, EntryPoint = "glfwSetFramebufferSizeCallback", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern nint SetFramebufferSizeCallback(GlfwWindow window, delegate* unmanaged[Cdecl]<GlfwWindow, int, int, void> callback);

		[DllImport(Library, EntryPoint = "glfwSetWindowCloseCallback", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern nint SetWindowCloseCallback(GlfwWindow window, delegate* unmanaged[Cdecl]<GlfwWindow, void> callback);

		[DllImport(Library, EntryPoint = "glfwSetWindowRefreshCallback", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern nint SetWindowRefreshCallback(GlfwWindow window, delegate* unmanaged[Cdecl]<GlfwWindow, void> callback);

		/// <summary>The callback gets 1 when the window took the keyboard, 0 when it lost it.</summary>
		[DllImport(Library, EntryPoint = "glfwSetWindowFocusCallback", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern nint SetWindowFocusCallback(GlfwWindow window, delegate* unmanaged[Cdecl]<GlfwWindow, int, void> callback);

		/// <summary>The callback gets 1 when the window was minimized, 0 when it was restored.</summary>
		[DllImport(Library, EntryPoint = "glfwSetWindowIconifyCallback", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern nint SetWindowIconifyCallback(GlfwWindow window, delegate* unmanaged[Cdecl]<GlfwWindow, int, void> callback);

		/// <summary>The callback gets 1 when the window was maximized, 0 when it was restored.</summary>
		[DllImport(Library, EntryPoint = "glfwSetWindowMaximizeCallback", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern nint SetWindowMaximizeCallback(GlfwWindow window, delegate* unmanaged[Cdecl]<GlfwWindow, int, void> callback);

		/// <summary>The callback gets the button, the action (0 released, 1 pressed) and the modifier keys' bits.</summary>
		[DllImport(Library, EntryPoint = "glfwSetMouseButtonCallback", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern nint SetMouseButtonCallback(GlfwWindow window, delegate* unmanaged[Cdecl]<GlfwWindow, int, int, int, void> callback);

		/// <summary>The callback gets the cursor's place in the window's content, in screen coordinates.</summary>
		[DllImport(Library, EntryPoint = "glfwSetCursorPosCallback", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern nint SetCursorPosCallback(GlfwWindow window, delegate* unmanaged[Cdecl]<GlfwWindow, double, double, void> callback);

		/// <summary>The callback gets 1 when the cursor came over the window's content, 0 when it left it.</summary>
		[DllImport(Library, EntryPoint = "glfwSetCursorEnterCallback", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern nint SetCursorEnterCallback(GlfwWindow window, delegate* unmanaged[Cdecl]<GlfwWindow, int, void> callback);

		/// <summary>The callback gets the offsets along x and y (a step of an ordinary wheel: 1 along y).</summary>
		[DllImport(Library, EntryPoint = "glfwSetScrollCallback", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern nint SetScrollCallback(GlfwWindow window, delegate* unmanaged[Cdecl]<GlfwWindow, double, double, void> callback);

		/// <summary>The callback gets the key (-1: unknown), the system's scan code, the action (0 released, 1 pressed, 2 repeated) and the modifier keys' bits.</summary>
		[DllImport(Library, EntryPoint = "glfwSetKeyCallback", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern nint SetKeyCallback(GlfwWindow window, delegate* unmanaged[Cdecl]<GlfwWindow, int, int, int, int, void> callback);

		/// <summary>The callback gets the Unicode code point typed, whole (beyond 16 bits too).</summary>
		[DllImport(Library, EntryPoint = "glfwSetCharCallback", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern nint SetCharCallback(GlfwWindow window, delegate* unmanaged[Cdecl]<GlfwWindow, uint, void> callback);

		/// <summary>The callback gets the count and the UTF-8 paths, which are gone when it returns.</summary>
		[DllImport(Library, EntryPoint = "glfwSetDropCallback", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern nint SetDropCallback(GlfwWindow window, delegate* unmanaged[Cdecl]<GlfwWindow, int, byte**, void> callback);

		/// <summary>Handles the events that came, for every window.</summary>
		[DllImport(Library, EntryPoint = "glfwPollEvents", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void PollEvents();

		/// <summary>Waits for an event, then handles those that came.</summary>
		[DllImport(Library, EntryPoint = "glfwWaitEvents", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void WaitEvents();

		/// <summary>Waits for an event, at most this many seconds, then handles those that came.</summary>
		[DllImport(Library, EntryPoint = "glfwWaitEventsTimeout", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void WaitEventsTimeout(double timeout);

		/// <summary>Wakes a wait of the main thread (any thread).</summary>
		[DllImport(Library, EntryPoint = "glfwPostEmptyEvent", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void PostEmptyEvent();

		#endregion

		#region Input

		[DllImport(Library, EntryPoint = "glfwGetInputMode", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern int GetInputMode(GlfwWindow window, GlfwInputMode mode);

		[DllImport(Library, EntryPoint = "glfwSetInputMode", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void SetInputMode(GlfwWindow window, GlfwInputMode mode, int value);

		/// <summary>The cursor's place in the window's content, in screen coordinates (without bounds while it is disabled).</summary>
		public static void GetCursorPos(GlfwWindow window, out double x, out double y)
		{
			double left = 0;
			double top = 0;
			glfwGetCursorPos(window, &left, &top);
			x = left;
			y = top;
		}

		[DllImport(Library, EntryPoint = "glfwSetCursorPos", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void SetCursorPos(GlfwWindow window, double x, double y);

		/// <summary>One of the system's cursors; null when it has no such shape.</summary>
		[DllImport(Library, EntryPoint = "glfwCreateStandardCursor", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern GlfwCursor CreateStandardCursor(GlfwStandardCursor shape);

		[DllImport(Library, EntryPoint = "glfwDestroyCursor", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void DestroyCursor(GlfwCursor cursor);

		/// <summary>What the cursor looks like over the window; null: the system's arrow.</summary>
		[DllImport(Library, EntryPoint = "glfwSetCursor", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void SetCursor(GlfwWindow window, GlfwCursor cursor);

		/// <summary>The clipboard's text; null when it holds none.</summary>
		public static string GetClipboardString()
		{
			return Marshal.PtrToStringUTF8((nint)glfwGetClipboardString(default));
		}

		public static void SetClipboardString(string value)
		{
			ArgumentNullException.ThrowIfNull(value);
			scoped Utf8StringMarshaller.ManagedToUnmanagedIn text = default;
			try
			{
				text.FromManaged(value, stackalloc byte[Utf8StringMarshaller.ManagedToUnmanagedIn.BufferSize]);
				glfwSetClipboardString(default, text.ToUnmanaged());
			}
			finally
			{
				text.Free();
			}
		}

		public static bool JoystickPresent(int joystick)
		{
			return glfwJoystickPresent(joystick) != 0;
		}

		/// <summary>The joystick is there and has a gamepad mapping.</summary>
		public static bool JoystickIsGamepad(int joystick)
		{
			return glfwJoystickIsGamepad(joystick) != 0;
		}

		/// <summary>Null when the joystick is not there (so for the two after it).</summary>
		public static string GetJoystickName(int joystick)
		{
			return Marshal.PtrToStringUTF8((nint)glfwGetJoystickName(joystick));
		}

		public static string GetJoystickGUID(int joystick)
		{
			return Marshal.PtrToStringUTF8((nint)glfwGetJoystickGUID(joystick));
		}

		public static string GetGamepadName(int joystick)
		{
			return Marshal.PtrToStringUTF8((nint)glfwGetGamepadName(joystick));
		}

		/// <summary>False when the joystick is not there or has no gamepad mapping.</summary>
		public static bool GetGamepadState(int joystick, out GlfwGamepadState state)
		{
			GlfwGamepadState read = default;
			bool result = glfwGetGamepadState(joystick, &read) != 0;
			state = read;
			return result;
		}

		#endregion

		#region Contexts

		/// <summary>Makes the window's context current on the calling thread; null: none (any thread).</summary>
		[DllImport(Library, EntryPoint = "glfwMakeContextCurrent", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void MakeContextCurrent(GlfwWindow window);

		/// <summary>The window whose context is current on the calling thread; null: none (any thread).</summary>
		[DllImport(Library, EntryPoint = "glfwGetCurrentContext", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern GlfwWindow GetCurrentContext();

		/// <summary>Shows the back buffer of a window with a context (any thread).</summary>
		[DllImport(Library, EntryPoint = "glfwSwapBuffers", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void SwapBuffers(GlfwWindow window);

		/// <summary>Refreshes the swaps of the current context wait for (any thread).</summary>
		[DllImport(Library, EntryPoint = "glfwSwapInterval", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern void SwapInterval(int interval);

		/// <summary>An OpenGL function of the current context by its name, ended by a zero byte; zero when the driver has none (any thread).</summary>
		[DllImport(Library, EntryPoint = "glfwGetProcAddress", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		public static extern nint GetProcAddress(byte* name);

		/// <inheritdoc cref="GetProcAddress(byte*)" />
		public static nint GetProcAddress(ReadOnlySpan<byte> name)
		{
			fixed (byte* text = name)
			{
				return GetProcAddress(text);
			}
		}

		/// <summary>
		///     The names of the Vulkan instance extensions that surfaces of windows need; null when GLFW finds no Vulkan loader
		///     with them. GLFW's own memory (any thread).
		/// </summary>
		public static byte** GetRequiredInstanceExtensions(out uint count)
		{
			uint found = 0;
			byte** names = glfwGetRequiredInstanceExtensions(&found);
			count = found;
			return names;
		}

		/// <summary>A Vulkan surface (VkSurfaceKHR) for a window made without a context; the result is a VkResult (any thread).</summary>
		public static int CreateWindowSurface(nint instance, GlfwWindow window, out nint surface)
		{
			ulong made = 0;
			int result = glfwCreateWindowSurface(instance, window, null, &made);
			surface = (nint)made;
			return result;
		}

		#endregion

		#region The C functions behind those above

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern int glfwInit();

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern GlfwErrorCode glfwGetError(byte** description);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern GlfwMonitor* glfwGetMonitors(int* count);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern void glfwGetMonitorPos(GlfwMonitor monitor, int* x, int* y);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern void glfwGetMonitorWorkarea(GlfwMonitor monitor, int* x, int* y, int* width, int* height);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern void glfwGetMonitorContentScale(GlfwMonitor monitor, float* x, float* y);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern byte* glfwGetMonitorName(GlfwMonitor monitor);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern GlfwVidMode* glfwGetVideoMode(GlfwMonitor monitor);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern GlfwVidMode* glfwGetVideoModes(GlfwMonitor monitor, int* count);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern GlfwWindow glfwCreateWindow(int width, int height, byte* title, GlfwMonitor monitor, GlfwWindow share);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern int glfwWindowShouldClose(GlfwWindow window);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern void glfwSetWindowShouldClose(GlfwWindow window, int value);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern void glfwSetWindowTitle(GlfwWindow window, byte* title);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern void glfwGetWindowPos(GlfwWindow window, int* x, int* y);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern void glfwGetWindowSize(GlfwWindow window, int* width, int* height);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern void glfwGetFramebufferSize(GlfwWindow window, int* width, int* height);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern void glfwGetWindowFrameSize(GlfwWindow window, int* left, int* top, int* right, int* bottom);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern void glfwGetCursorPos(GlfwWindow window, double* x, double* y);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern byte* glfwGetClipboardString(GlfwWindow window);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern void glfwSetClipboardString(GlfwWindow window, byte* text);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern int glfwJoystickPresent(int joystick);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern int glfwJoystickIsGamepad(int joystick);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern byte* glfwGetJoystickName(int joystick);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern byte* glfwGetJoystickGUID(int joystick);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern byte* glfwGetGamepadName(int joystick);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern int glfwGetGamepadState(int joystick, GlfwGamepadState* state);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern byte** glfwGetRequiredInstanceExtensions(uint* count);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern int glfwCreateWindowSurface(nint instance, GlfwWindow window, void* allocator, ulong* surface);

		#endregion
	}
}
