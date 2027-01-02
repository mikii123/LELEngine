using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using LELEngine.Interop.Glfw;
using LELEngine.Mathematics;

namespace LELEngine.Windowing
{
	/// <summary>
	///     A window of the desktop with its input and, unless made for Vulkan, its OpenGL context: a GLFW window
	///     (<see cref="Handle" />) with events, input state and window states on top.
	///     Windows are created, read and destroyed on the main thread; a context may be handed to another thread.
	/// </summary>
	public class NativeWindow : IDisposable
	{
		// What the window was before it went fullscreen: restored when it leaves.
		private Vector2i cachedClientSize;
		private Vector2i cachedLocation;

		// The mode its monitor had then: the desktop's, whatever mode the window has given the display since.
		private GlfwVidMode desktopMode;
		private Vector2i? fullscreenSize;

		private Vector2 lastReportedMousePosition;

		// Exceptions thrown inside GLFW's callbacks, thrown again once the events are processed (an exception cannot
		// cross the native frames of the event loop).
		private static readonly ConcurrentQueue<ExceptionDispatchInfo> callbackExceptions = new ConcurrentQueue<ExceptionDispatchInfo>();
		private static readonly List<ExceptionDispatchInfo> pendingExceptions = new List<ExceptionDispatchInfo>();

		// The living windows by their native handle (any thread may ask whose context is current on it).
		private static readonly ConcurrentDictionary<IntPtr, NativeWindow> windows = new ConcurrentDictionary<IntPtr, NativeWindow>();

		/// <summary>The window whose graphics context is current on the calling thread; null when none of these windows' is.</summary>
		public static NativeWindow Current
		{
			get
			{
				IntPtr context = GraphicsContext.CurrentWindowPtr;
				return context != IntPtr.Zero && windows.TryGetValue(context, out NativeWindow window) ? window : null;
			}
		}

		private GlfwCursor glfwCursor;
		private MouseCursor cursor = MouseCursor.Default;
		private VSyncMode vSync;
		private string title;
		private bool isFocused;
		private bool isVisible;
		private WindowState windowState = WindowState.Normal;
		private WindowBorder windowBorder;
		private bool disposed;

		/// <summary>GLFW's window; null once this one is disposed.</summary>
		internal GlfwWindow Handle { get; private set; }

		/// <summary>The native GLFW window (GLFWwindow*).</summary>
		public IntPtr WindowPtr => Handle.Handle;

		/// <summary>The window's Win32 handle (HWND); zero on other systems.</summary>
		public IntPtr Win32Window => !Handle.IsNull && OperatingSystem.IsWindows() ? Glfw.GetWin32Window(Handle) : IntPtr.Zero;

		public KeyboardState KeyboardState { get; } = new KeyboardState();
		public MouseState MouseState { get; } = new MouseState();
		public ContextAPI API { get; }
		public ContextProfile Profile { get; }
		public ContextFlags Flags { get; }
		public Version APIVersion { get; }

		/// <summary>The window's OpenGL context; null for a window made without one (<see cref="ContextAPI.NoAPI" />).</summary>
		public GraphicsContext Context { get; }

		/// <summary>The loop waits for events instead of polling them.</summary>
		public bool IsEventDriven { get; set; }

		public bool Exists { get; private set; }

		public event Action<WindowPositionEventArgs> Move;
		public event Action<ResizeEventArgs> Resize;
		public event Action<FramebufferResizeEventArgs> FramebufferResize;
		public event Action Refresh;
		public event Action<CancelEventArgs> Closing;
		public event Action<MinimizedEventArgs> Minimized;
		public event Action<MaximizedEventArgs> Maximized;
		public event Action<FocusedChangedEventArgs> FocusedChanged;
		public event Action<KeyboardKeyEventArgs> KeyDown;
		public event Action<TextInputEventArgs> TextInput;
		public event Action<KeyboardKeyEventArgs> KeyUp;
		public event Action MouseLeave;
		public event Action MouseEnter;
		public event Action<MouseButtonEventArgs> MouseDown;
		public event Action<MouseButtonEventArgs> MouseUp;
		public event Action<MouseMoveEventArgs> MouseMove;
		public event Action<MouseWheelEventArgs> MouseWheel;
		public event Action<FileDropEventArgs> FileDrop;

		public NativeWindow(NativeWindowSettings settings)
		{
			WindowSystem.EnsureInitialized();
			title = settings.Title;

			// Hints stay set for the windows created later: every creation sets the same ones (a window without a frame left
			// every window made after it without one).
			switch (settings.WindowBorder)
			{
				case WindowBorder.Hidden:
					Glfw.WindowHint(GlfwWindowHint.Decorated, 0);
					break;
				case WindowBorder.Resizable:
					Glfw.WindowHint(GlfwWindowHint.Decorated, 1);
					Glfw.WindowHint(GlfwWindowHint.Resizable, 1);
					break;
				case WindowBorder.Fixed:
					Glfw.WindowHint(GlfwWindowHint.Decorated, 1);
					Glfw.WindowHint(GlfwWindowHint.Resizable, 0);
					break;
			}

			// Shown without taking the keyboard (windows that appear under a drag: the editor's viewports).
			Glfw.WindowHint(GlfwWindowHint.FocusOnShow, settings.FocusOnShow ? 1 : 0);

			API = settings.API;
			// A window that draws gets the context of the process's graphics device: an OpenGL context of its own,
			// or (Vulkan) no client API at all: the device makes it a surface and a swap chain.
			bool drawn = settings.API != ContextAPI.NoAPI;
			bool vulkan = drawn && Graphics.GraphicsDevice.CurrentApi == Graphics.GraphicsApi.Vulkan;
			if (!drawn || vulkan)
			{
				Glfw.WindowHint(GlfwWindowHint.ClientApi, Glfw.NoApi);
			}
			else if (settings.API == ContextAPI.OpenGLES)
			{
				Glfw.WindowHint(GlfwWindowHint.ClientApi, Glfw.OpenGLESApi);
			}
			else
			{
				Glfw.WindowHint(GlfwWindowHint.ClientApi, Glfw.OpenGLApi);
			}

			Glfw.WindowHint(GlfwWindowHint.ContextVersionMajor, settings.APIVersion.Major);
			Glfw.WindowHint(GlfwWindowHint.ContextVersionMinor, settings.APIVersion.Minor);
			APIVersion = settings.APIVersion;
			Flags = settings.Flags;
			if ((settings.Flags & ContextFlags.ForwardCompatible) != 0)
			{
				Glfw.WindowHint(GlfwWindowHint.OpenGLForwardCompat, 1);
			}

			if ((settings.Flags & ContextFlags.Debug) != 0)
			{
				Glfw.WindowHint(GlfwWindowHint.OpenGLDebugContext, 1);
			}

			Profile = settings.Profile;
			switch (settings.Profile)
			{
				case ContextProfile.Any:
					Glfw.WindowHint(GlfwWindowHint.OpenGLProfile, Glfw.OpenGLAnyProfile);
					break;
				case ContextProfile.Compatability:
					Glfw.WindowHint(GlfwWindowHint.OpenGLProfile, Glfw.OpenGLCompatProfile);
					break;
				default:
					Glfw.WindowHint(GlfwWindowHint.OpenGLProfile, Glfw.OpenGLCoreProfile);
					break;
			}

			Glfw.WindowHint(GlfwWindowHint.Focused, settings.StartFocused ? 1 : 0);
			windowBorder = settings.WindowBorder;
			isVisible = settings.StartVisible;
			Glfw.WindowHint(GlfwWindowHint.Visible, isVisible ? 1 : 0);
			Glfw.WindowHint(GlfwWindowHint.Samples, settings.NumberOfSamples);
			Glfw.WindowHint(GlfwWindowHint.SrgbCapable, settings.SrgbCapable ? 1 : 0);
			Glfw.WindowHint(GlfwWindowHint.AutoIconify, settings.AutoIconify ? 1 : 0);

			// No monitor (a remote session disconnected): GLFW's own defaults, and a window that cannot be fullscreen.
			// Asking a missing monitor for its mode is an access violation, which nothing catches.
			GlfwMonitor monitor = Glfw.GetPrimaryMonitor();
			bool display = !monitor.IsNull;
			GlfwVidMode mode = display ? Glfw.GetVideoMode(monitor) : default;
			if (display)
			{
				Glfw.WindowHint(GlfwWindowHint.RedBits, mode.RedBits);
				Glfw.WindowHint(GlfwWindowHint.GreenBits, mode.GreenBits);
				Glfw.WindowHint(GlfwWindowHint.BlueBits, mode.BlueBits);
				Glfw.WindowHint(GlfwWindowHint.RefreshRate, mode.RefreshRate);
			}

			// A window's back buffer is colour only on every graphics API (a pass into it has no depth attachment): an
			// OpenGL window with a depth buffer of its own would depth-test draws against whatever it holds.
			Glfw.WindowHint(GlfwWindowHint.DepthBits, 0);
			Glfw.WindowHint(GlfwWindowHint.StencilBits, 0);

			// A framebuffer of the window's size, which is the size the engine draws at, on a scaled display too: macOS and
			// Wayland give a larger one by default, and the picture would fill a part of the window. No effect elsewhere.
			Glfw.WindowHint(GlfwWindowHint.ScaleFramebuffer, 0);

			cachedLocation = settings.Location ?? new Vector2i(32, 32);
			cachedClientSize = settings.ClientSize;
			desktopMode = mode;
			fullscreenSize = settings.FullscreenSize;

			// Vulkan shares nothing at the window's level: every window of the process draws with the one device.
			GlfwWindow share = vulkan ? default : settings.SharedContext?.Window ?? default;
			if (settings.WindowState == WindowState.Fullscreen && isVisible && display)
			{
				windowState = WindowState.Fullscreen;
				Vector2i size = fullscreenSize ?? new Vector2i(mode.Width, mode.Height);
				Handle = Glfw.CreateWindow(size.X, size.Y, title, monitor, share);
			}
			else
			{
				Handle = Glfw.CreateWindow(settings.ClientSize.X, settings.ClientSize.Y, title, default, share);
			}

			Exists = true;
			windows[WindowPtr] = this;
			if (drawn)
			{
				// The graphics device starts with the process's first window that draws; the window's context is
				// current on this thread from here on.
				try
				{
					Context = Graphics.GraphicsDevice.CreateContext(this, settings);
				}
				catch
				{
					// No window is left behind: the caller may make it again for another graphics API.
					disposed = true;
					windows.TryRemove(WindowPtr, out _);
					Glfw.DestroyWindow(Handle);
					Handle = default;
					Exists = false;
					GC.SuppressFinalize(this);
					throw;
				}

				Context.MakeCurrent();
			}

			if (settings.WindowState != WindowState.Fullscreen && isVisible)
			{
				// A window that starts maximized or minimized.
				WindowState = settings.WindowState;
			}

			// The lock keys' state arrives with the key events' modifiers.
			Glfw.SetInputMode(Handle, GlfwInputMode.LockKeyMods, 1);
			RegisterCallbacks();

			isFocused = settings.StartFocused;
			if (OperatingSystem.IsMacOS() && !isVisible)
			{
				// Focusing a hidden window would show it there.
				isFocused = false;
			}

			if (isFocused)
			{
				Focus();
			}

			IsEventDriven = settings.IsEventDriven;
			if (settings.Location.HasValue)
			{
				Location = settings.Location.Value;
			}

			Glfw.GetCursorPos(Handle, out double mouseX, out double mouseY);
			lastReportedMousePosition = new Vector2((float)mouseX, (float)mouseY);
			MouseState.Position = lastReportedMousePosition;
			isFocused = Glfw.GetWindowAttrib(Handle, GlfwWindowAttrib.Focused) != 0;

			if (Context != null)
			{
				VSync = settings.Vsync;
			}
		}

		#region State

		public Vector2 MousePosition
		{
			get => lastReportedMousePosition;
			set => Glfw.SetCursorPos(Handle, value.X, value.Y);
		}

		public bool IsAnyKeyDown => KeyboardState.IsAnyKeyDown;
		public bool IsAnyMouseButtonDown => MouseState.IsAnyButtonDown;

		public VSyncMode VSync
		{
			get
			{
				if (Context == null)
				{
					throw new InvalidOperationException("A window without an OpenGL context has no swap interval: presentation is the graphics backend's.");
				}

				return vSync;
			}
			set
			{
				if (Context == null)
				{
					throw new InvalidOperationException("A window without an OpenGL context has no swap interval: presentation is the graphics backend's.");
				}

				// Adaptive is switched by the game window's loop.
				switch (value)
				{
					case VSyncMode.On:
						Context.SwapInterval = 1;
						break;
					case VSyncMode.Off:
						Context.SwapInterval = 0;
						break;
				}

				vSync = value;
			}
		}

		public string ClipboardString
		{
			get => Glfw.GetClipboardString();
			set => Glfw.SetClipboardString(value ?? string.Empty);
		}

		public string Title
		{
			get => title;
			set
			{
				Glfw.SetWindowTitle(Handle, value);
				title = value;
			}
		}

		public MonitorInfo CurrentMonitor => Monitors.GetMonitorFromWindow(this);

		public bool IsFocused => isFocused;

		public bool IsVisible
		{
			get => isVisible;
			set
			{
				if (value != isVisible)
				{
					isVisible = value;
					if (isVisible)
					{
						Glfw.ShowWindow(Handle);
					}
					else
					{
						Glfw.HideWindow(Handle);
					}
				}
			}
		}

		/// <summary>The window was asked to close and its loop will end.</summary>
		public bool IsExiting => Glfw.WindowShouldClose(Handle);

		public WindowState WindowState
		{
			get => windowState;
			set
			{
				// No monitor (a remote session disconnected): the window stays as it is, as it is never made fullscreen.
				// Going on threw past the state already set, which then said fullscreen for a window that was not.
				if (value == WindowState.Fullscreen && windowState != WindowState.Fullscreen && Glfw.GetPrimaryMonitor().IsNull)
				{
					return;
				}

				// Set before any callback runs, so that a resize handler already reads the new state.
				WindowState previous = windowState;
				windowState = value;

				if (previous == WindowState.Fullscreen && value != WindowState.Fullscreen)
				{
					Glfw.SetWindowMonitor(Handle, default, cachedLocation.X, cachedLocation.Y, cachedClientSize.X, cachedClientSize.Y, Glfw.DontCare);
				}

				switch (value)
				{
					case WindowState.Normal:
						Glfw.RestoreWindow(Handle);
						break;
					case WindowState.Minimized:
						Glfw.IconifyWindow(Handle);
						break;
					case WindowState.Maximized:
						Glfw.MaximizeWindow(Handle);
						break;
					case WindowState.Fullscreen:
						CoverMonitor();
						break;
				}
			}
		}

		public bool IsFullscreen => WindowState == WindowState.Fullscreen;

		/// <summary>
		///     The display mode the window asks for while it is fullscreen; null: the desktop's own. The display changes to
		///     the mode closest to this size, at the refresh rate closest to the desktop's, and back to the desktop's when the
		///     window leaves fullscreen, is minimized or goes away (not on Wayland, where a program cannot change it).
		///     Setting it changes the mode of a fullscreen window at once.
		/// </summary>
		public Vector2i? FullscreenSize
		{
			get => fullscreenSize;
			set
			{
				if (value == fullscreenSize)
				{
					return;
				}

				fullscreenSize = value;
				if (windowState == WindowState.Fullscreen)
				{
					CoverMonitor();
				}
			}
		}

		/// <summary>The size of the desktop on the window's monitor, also while the window has the display in another mode; the window's own without a monitor.</summary>
		public Vector2i DesktopSize
		{
			get
			{
				if (!Glfw.GetWindowMonitor(Handle).IsNull)
				{
					return new Vector2i(desktopMode.Width, desktopMode.Height);
				}

				if (Glfw.GetPrimaryMonitor().IsNull)
				{
					return ClientSize;
				}

				VideoMode mode = CurrentMonitor.CurrentVideoMode;
				return new Vector2i(mode.Width, mode.Height);
			}
		}

		public WindowBorder WindowBorder
		{
			get => windowBorder;
			set
			{
				switch (value)
				{
					case WindowBorder.Hidden:
						Glfw.SetWindowAttrib(Handle, GlfwWindowAttrib.Decorated, 0);
						break;
					case WindowBorder.Resizable:
						Glfw.SetWindowAttrib(Handle, GlfwWindowAttrib.Decorated, 1);
						Glfw.SetWindowAttrib(Handle, GlfwWindowAttrib.Resizable, 1);
						break;
					case WindowBorder.Fixed:
						Glfw.SetWindowAttrib(Handle, GlfwWindowAttrib.Decorated, 1);
						Glfw.SetWindowAttrib(Handle, GlfwWindowAttrib.Resizable, 0);
						break;
				}

				windowBorder = value;
			}
		}

		/// <summary>The window's frame on the desktop (decorations included).</summary>
		public Box2i Bounds => new Box2i(Location, Location + Size);

		/// <summary>Where the window's frame starts on the desktop.</summary>
		public Vector2i Location
		{
			get
			{
				Glfw.GetWindowFrameSize(Handle, out int left, out int top, out _, out _);
				Glfw.GetWindowPos(Handle, out int x, out int y);
				return new Vector2i(x - left, y - top);
			}
			set
			{
				Glfw.GetWindowFrameSize(Handle, out int left, out int top, out _, out _);
				Glfw.SetWindowPos(Handle, value.X + left, value.Y + top);
			}
		}

		/// <summary>Where the window's content starts on the desktop.</summary>
		public Vector2i ClientLocation
		{
			get
			{
				Glfw.GetWindowPos(Handle, out int x, out int y);
				return new Vector2i(x, y);
			}
			set => Glfw.SetWindowPos(Handle, value.X, value.Y);
		}

		/// <summary>The window's size with its frame.</summary>
		public Vector2i Size
		{
			get
			{
				Glfw.GetWindowFrameSize(Handle, out int left, out int top, out int right, out int bottom);
				Glfw.GetWindowSize(Handle, out int width, out int height);
				return new Vector2i(width + left + right, height + top + bottom);
			}
			set
			{
				Glfw.GetWindowFrameSize(Handle, out int left, out int top, out int right, out int bottom);
				Glfw.SetWindowSize(Handle, Math.Max(value.X - left - right, 0), Math.Max(value.Y - top - bottom, 0));
			}
		}

		/// <summary>The size of the window's content, in screen coordinates.</summary>
		public Vector2i ClientSize
		{
			get
			{
				Glfw.GetWindowSize(Handle, out int width, out int height);
				return new Vector2i(width, height);
			}
			set => Glfw.SetWindowSize(Handle, value.X, value.Y);
		}

		/// <summary>The size of the window's content in pixels (what is drawn into).</summary>
		public Vector2i FramebufferSize
		{
			get
			{
				Glfw.GetFramebufferSize(Handle, out int width, out int height);
				return new Vector2i(width, height);
			}
		}

		public Box2i ClientRectangle
		{
			get => new Box2i(ClientLocation, ClientLocation + ClientSize);
			set
			{
				ClientLocation = value.Min;
				ClientSize = value.Size;
			}
		}

		public MouseCursor Cursor
		{
			get => cursor;
			set
			{
				if (value == null)
				{
					throw new ArgumentNullException(nameof(value), "A window always has a cursor: MouseCursor.Default is the system's arrow.");
				}

				if (ReferenceEquals(value, cursor))
				{
					return;
				}

				cursor = value;
				GlfwCursor old = glfwCursor;
				// The default cursor is no cursor object: GLFW shows the system's arrow.
				glfwCursor = ReferenceEquals(value, MouseCursor.Default) ? default : Glfw.CreateStandardCursor(value.ToGlfw());
				Glfw.SetCursor(Handle, glfwCursor);
				if (!old.IsNull)
				{
					// After the new one is set, so that the system's cursor does not show in between.
					Glfw.DestroyCursor(old);
				}
			}
		}

		public CursorState CursorState
		{
			get
			{
				switch ((GlfwCursorMode)Glfw.GetInputMode(Handle, GlfwInputMode.Cursor))
				{
					case GlfwCursorMode.Hidden: return CursorState.Hidden;
					case GlfwCursorMode.Disabled: return CursorState.Grabbed;
					case GlfwCursorMode.Captured: return CursorState.Confined;
					default: return CursorState.Normal;
				}
			}
			set
			{
				GlfwCursorMode mode;
				switch (value)
				{
					case CursorState.Hidden:
						mode = GlfwCursorMode.Hidden;
						break;
					case CursorState.Grabbed:
						mode = GlfwCursorMode.Disabled;
						break;
					case CursorState.Confined:
						mode = GlfwCursorMode.Captured;
						break;
					default:
						mode = GlfwCursorMode.Normal;
						break;
				}

				Glfw.SetInputMode(Handle, GlfwInputMode.Cursor, (int)mode);
			}
		}

		#endregion

		#region Methods

		public void Focus()
		{
			Glfw.FocusWindow(Handle);
		}

		/// <summary>Asks the window to close: <see cref="Closing" /> may refuse.</summary>
		public virtual void Close()
		{
			CancelEventArgs e = new CancelEventArgs();
			OnClosing(e);
			if (!e.Cancel)
			{
				Glfw.SetWindowShouldClose(Handle, true);
			}
		}

		public void MakeCurrent()
		{
			if (Context == null)
			{
				throw new InvalidOperationException("A window without an OpenGL context has no context to make current.");
			}

			Context.MakeCurrent();
		}

		/// <summary>
		///     Starts an input frame and waits for events for at most <paramref name="timeout" /> seconds, handling
		///     those that came (every window's: GLFW's event queue is the thread's).
		/// </summary>
		public bool ProcessEvents(double timeout)
		{
			NewInputFrame();
			Glfw.WaitEventsTimeout(timeout);
			RethrowCallbackExceptions();
			return true;
		}

		/// <summary>Handles the events that came for every window: waiting for one first, or only those already there.</summary>
		public static void ProcessWindowEvents(bool waitForEvents)
		{
			if (waitForEvents)
			{
				Glfw.WaitEvents();
			}
			else
			{
				Glfw.PollEvents();
			}

			RethrowCallbackExceptions();
		}

		/// <summary>What is down now becomes "was down"; the mouse position is read.</summary>
		public void NewInputFrame()
		{
			MouseState.NewFrame(Handle);
			KeyboardState.NewFrame();
		}

		public Vector2i PointToClient(Vector2i point)
		{
			return point - ClientLocation;
		}

		public Vector2i PointToScreen(Vector2i point)
		{
			return point + ClientLocation;
		}

		public bool IsKeyDown(Keys key)
		{
			return KeyboardState.IsKeyDown(key);
		}

		public bool IsKeyPressed(Keys key)
		{
			return KeyboardState.IsKeyDown(key) && !KeyboardState.WasKeyDown(key);
		}

		public bool IsKeyReleased(Keys key)
		{
			return !KeyboardState.IsKeyDown(key) && KeyboardState.WasKeyDown(key);
		}

		public bool IsMouseButtonDown(MouseButton button)
		{
			return MouseState.IsButtonDown(button);
		}

		public bool IsMouseButtonPressed(MouseButton button)
		{
			return MouseState.IsButtonDown(button) && !MouseState.WasButtonDown(button);
		}

		public bool IsMouseButtonReleased(MouseButton button)
		{
			return !MouseState.IsButtonDown(button) && MouseState.WasButtonDown(button);
		}

		public void CenterWindow()
		{
			CenterWindow(ClientSize);
		}

		/// <summary>Gives the window's content a size and puts it in the middle of the monitor it is on.</summary>
		public void CenterWindow(Vector2i newSize)
		{
			Box2i monitor = Monitors.GetMonitorFromWindow(this).ClientArea;
			int x = Math.Max((monitor.Min.X + monitor.Max.X - newSize.X) / 2, monitor.Min.X);
			int y = Math.Max((monitor.Min.Y + monitor.Max.Y - newSize.Y) / 2, monitor.Min.Y);
			ClientRectangle = new Box2i(x, y, x + newSize.X, y + newSize.Y);
		}

		public virtual void Dispose()
		{
			if (disposed)
			{
				return;
			}

			disposed = true;
			if (!Handle.IsNull)
			{
				windows.TryRemove(WindowPtr, out _);
				Context?.Dispose();
				Glfw.DestroyWindow(Handle);
				Handle = default;
				if (!glfwCursor.IsNull)
				{
					// The window's own cursor object: GLFW keeps cursors apart from windows, until it ends.
					Glfw.DestroyCursor(glfwCursor);
					glfwCursor = default;
				}

				Context?.ForgetWindow();
				if (self.IsAllocated)
				{
					// No callback comes for a destroyed window.
					self.Free();
				}

				Exists = false;
			}

			GC.SuppressFinalize(this);
		}

		#endregion

		#region Events

		protected virtual void OnMove(WindowPositionEventArgs e)
		{
			Move?.Invoke(e);
		}

		protected virtual void OnResize(ResizeEventArgs e)
		{
			Resize?.Invoke(e);
		}

		protected virtual void OnFramebufferResize(FramebufferResizeEventArgs e)
		{
			FramebufferResize?.Invoke(e);
		}

		protected virtual void OnRefresh()
		{
			Refresh?.Invoke();
		}

		protected virtual void OnClosing(CancelEventArgs e)
		{
			Closing?.Invoke(e);
		}

		protected virtual void OnFocusedChanged(FocusedChangedEventArgs e)
		{
			FocusedChanged?.Invoke(e);
			isFocused = e.IsFocused;
		}

		protected virtual void OnKeyDown(KeyboardKeyEventArgs e)
		{
			KeyDown?.Invoke(e);
		}

		protected virtual void OnTextInput(TextInputEventArgs e)
		{
			TextInput?.Invoke(e);
		}

		protected virtual void OnKeyUp(KeyboardKeyEventArgs e)
		{
			KeyUp?.Invoke(e);
		}

		protected virtual void OnMouseLeave()
		{
			MouseLeave?.Invoke();
		}

		protected virtual void OnMouseEnter()
		{
			MouseEnter?.Invoke();
		}

		protected virtual void OnMouseDown(MouseButtonEventArgs e)
		{
			MouseDown?.Invoke(e);
		}

		protected virtual void OnMouseUp(MouseButtonEventArgs e)
		{
			MouseUp?.Invoke(e);
		}

		protected virtual void OnMouseMove(MouseMoveEventArgs e)
		{
			MouseMove?.Invoke(e);
		}

		protected virtual void OnMouseWheel(MouseWheelEventArgs e)
		{
			MouseWheel?.Invoke(e);
		}

		protected virtual void OnMinimized(MinimizedEventArgs e)
		{
			windowState = e.IsMinimized ? WindowState.Minimized : StateFromGlfw();
			Minimized?.Invoke(e);
		}

		protected virtual void OnMaximized(MaximizedEventArgs e)
		{
			windowState = e.IsMaximized ? WindowState.Maximized : StateFromGlfw();
			Maximized?.Invoke(e);
		}

		protected virtual void OnFileDrop(FileDropEventArgs e)
		{
			FileDrop?.Invoke(e);
		}

		#endregion

		#region Callbacks

		// Fullscreen on the monitor the window is on, in the mode asked for. From one mode to another the window stays
		// fullscreen: the display changes once.
		private void CoverMonitor()
		{
			GlfwMonitor monitor = Glfw.GetWindowMonitor(Handle);
			if (monitor.IsNull)
			{
				monitor = CurrentMonitor.Handle;
				desktopMode = Glfw.GetVideoMode(monitor);
				cachedClientSize = ClientSize;
				cachedLocation = ClientLocation;
			}

			Vector2i size = fullscreenSize ?? new Vector2i(desktopMode.Width, desktopMode.Height);
			Glfw.SetWindowMonitor(Handle, monitor, 0, 0, size.X, size.Y, desktopMode.RefreshRate);
		}

		private WindowState StateFromGlfw()
		{
			if (Glfw.GetWindowAttrib(Handle, GlfwWindowAttrib.Iconified) != 0)
			{
				return WindowState.Minimized;
			}

			if (Glfw.GetWindowAttrib(Handle, GlfwWindowAttrib.Maximized) != 0)
			{
				return WindowState.Maximized;
			}

			return Glfw.GetWindowMonitor(Handle).IsNull ? WindowState.Normal : WindowState.Fullscreen;
		}

		// This window for GLFW's callbacks (the native window's user pointer), until the native window is destroyed.
		private GCHandle self;

		private unsafe void RegisterCallbacks()
		{
			self = GCHandle.Alloc(this);
			Glfw.SetWindowUserPointer(Handle, GCHandle.ToIntPtr(self));
			Glfw.SetWindowPosCallback(Handle, &OnGlfwPosition);
			Glfw.SetWindowSizeCallback(Handle, &OnGlfwSize);
			Glfw.SetFramebufferSizeCallback(Handle, &OnGlfwFramebufferSize);
			Glfw.SetWindowRefreshCallback(Handle, &OnGlfwRefresh);
			Glfw.SetWindowFocusCallback(Handle, &OnGlfwFocus);
			Glfw.SetWindowIconifyCallback(Handle, &OnGlfwIconify);
			Glfw.SetWindowMaximizeCallback(Handle, &OnGlfwMaximize);
			Glfw.SetWindowCloseCallback(Handle, &OnGlfwClose);
			Glfw.SetMouseButtonCallback(Handle, &OnGlfwMouseButton);
			Glfw.SetCursorPosCallback(Handle, &OnGlfwCursorPosition);
			Glfw.SetCursorEnterCallback(Handle, &OnGlfwCursorEnter);
			Glfw.SetScrollCallback(Handle, &OnGlfwScroll);
			Glfw.SetKeyCallback(Handle, &OnGlfwKey);
			Glfw.SetCharCallback(Handle, &OnGlfwChar);
			Glfw.SetDropCallback(Handle, &OnGlfwDrop);
		}

		private static NativeWindow Of(GlfwWindow window)
		{
			return (NativeWindow)GCHandle.FromIntPtr(Glfw.GetWindowUserPointer(window)).Target;
		}

		/// <summary>A callback's exception, for <see cref="RethrowCallbackExceptions" />: it cannot cross GLFW's frames.</summary>
		private static void Keep(Exception exception)
		{
			callbackExceptions.Enqueue(ExceptionDispatchInfo.Capture(exception));
		}

		// GLFW's callbacks. Whatever a handler throws is caught in them.

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void OnGlfwPosition(GlfwWindow window, int x, int y)
		{
			try
			{
				Of(window).OnMove(new WindowPositionEventArgs(x, y));
			}
			catch (Exception exception)
			{
				Keep(exception);
			}
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void OnGlfwSize(GlfwWindow window, int width, int height)
		{
			try
			{
				Of(window).OnResize(new ResizeEventArgs(width, height));
			}
			catch (Exception exception)
			{
				Keep(exception);
			}
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void OnGlfwFramebufferSize(GlfwWindow window, int width, int height)
		{
			try
			{
				Of(window).OnFramebufferResize(new FramebufferResizeEventArgs(width, height));
			}
			catch (Exception exception)
			{
				Keep(exception);
			}
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void OnGlfwRefresh(GlfwWindow window)
		{
			try
			{
				Of(window).OnRefresh();
			}
			catch (Exception exception)
			{
				Keep(exception);
			}
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void OnGlfwFocus(GlfwWindow window, int focused)
		{
			try
			{
				Of(window).OnFocusedChanged(new FocusedChangedEventArgs(focused != 0));
			}
			catch (Exception exception)
			{
				Keep(exception);
			}
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void OnGlfwIconify(GlfwWindow window, int iconified)
		{
			try
			{
				Of(window).OnMinimized(new MinimizedEventArgs(iconified != 0));
			}
			catch (Exception exception)
			{
				Keep(exception);
			}
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void OnGlfwMaximize(GlfwWindow window, int maximized)
		{
			try
			{
				Of(window).OnMaximized(new MaximizedEventArgs(maximized != 0));
			}
			catch (Exception exception)
			{
				Keep(exception);
			}
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void OnGlfwClose(GlfwWindow window)
		{
			try
			{
				NativeWindow target = Of(window);
				CancelEventArgs e = new CancelEventArgs();
				target.OnClosing(e);
				if (e.Cancel && !target.Handle.IsNull)
				{
					Glfw.SetWindowShouldClose(window, false);
				}
			}
			catch (Exception exception)
			{
				Keep(exception);
			}
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void OnGlfwMouseButton(GlfwWindow window, int button, int action, int mods)
		{
			try
			{
				NativeWindow target = Of(window);
				MouseButton engineButton = (MouseButton)button;
				MouseButtonEventArgs e = new MouseButtonEventArgs(engineButton, (InputAction)action, (KeyModifiers)mods);
				if (e.Action == InputAction.Release)
				{
					target.MouseState[engineButton] = false;
					target.OnMouseUp(e);
				}
				else
				{
					target.MouseState[engineButton] = true;
					target.OnMouseDown(e);
				}
			}
			catch (Exception exception)
			{
				Keep(exception);
			}
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void OnGlfwCursorPosition(GlfwWindow window, double x, double y)
		{
			try
			{
				NativeWindow target = Of(window);
				Vector2 newPosition = new Vector2((float)x, (float)y);
				Vector2 delta = newPosition - target.lastReportedMousePosition;
				target.lastReportedMousePosition = newPosition;
				target.OnMouseMove(new MouseMoveEventArgs(newPosition, delta));
			}
			catch (Exception exception)
			{
				Keep(exception);
			}
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void OnGlfwCursorEnter(GlfwWindow window, int entered)
		{
			try
			{
				NativeWindow target = Of(window);
				if (entered != 0)
				{
					target.OnMouseEnter();
				}
				else
				{
					target.OnMouseLeave();
				}
			}
			catch (Exception exception)
			{
				Keep(exception);
			}
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void OnGlfwScroll(GlfwWindow window, double x, double y)
		{
			try
			{
				NativeWindow target = Of(window);
				Vector2 scroll = new Vector2((float)x, (float)y);
				target.MouseState.Scroll += scroll;
				target.OnMouseWheel(new MouseWheelEventArgs(scroll));
			}
			catch (Exception exception)
			{
				Keep(exception);
			}
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void OnGlfwKey(GlfwWindow window, int key, int scanCode, int action, int mods)
		{
			try
			{
				NativeWindow target = Of(window);
				Keys engineKey = (Keys)key;
				KeyboardKeyEventArgs e = new KeyboardKeyEventArgs(engineKey, scanCode, (KeyModifiers)mods, action == (int)InputAction.Repeat);
				bool known = engineKey != Keys.Unknown && (int)engineKey <= (int)Keys.LastKey;
				if (action == (int)InputAction.Release)
				{
					if (known)
					{
						target.KeyboardState.SetKeyState(engineKey, false);
					}

					target.OnKeyUp(e);
				}
				else
				{
					if (known)
					{
						target.KeyboardState.SetKeyState(engineKey, true);
					}

					target.OnKeyDown(e);
				}
			}
			catch (Exception exception)
			{
				Keep(exception);
			}
		}

		/// <summary>A typed character: the whole code point, past the basic plane too (emoji, rare scripts).</summary>
		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void OnGlfwChar(GlfwWindow window, uint codepoint)
		{
			try
			{
				Of(window).OnTextInput(new TextInputEventArgs((int)codepoint));
			}
			catch (Exception exception)
			{
				Keep(exception);
			}
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static unsafe void OnGlfwDrop(GlfwWindow window, int count, byte** paths)
		{
			try
			{
				NativeWindow target = Of(window);
				string[] names = new string[count];
				for (int i = 0; i < count; i++)
				{
					names[i] = Marshal.PtrToStringUTF8((IntPtr)paths[i]);
				}

				// GLFW reports the drop's place as a mouse move right before the drop.
				target.OnFileDrop(new FileDropEventArgs(names, target.lastReportedMousePosition));
			}
			catch (Exception exception)
			{
				Keep(exception);
			}
		}

		/// <summary>Throws what the events' handlers threw, on the thread that processed the events.</summary>
		private static void RethrowCallbackExceptions()
		{
			while (callbackExceptions.TryDequeue(out ExceptionDispatchInfo exception))
			{
				pendingExceptions.Add(exception);
			}

			if (pendingExceptions.Count == 1)
			{
				ExceptionDispatchInfo exception = pendingExceptions[0];
				pendingExceptions.Clear();
				exception.Throw();
			}
			else if (pendingExceptions.Count > 1)
			{
				Exception[] exceptions = new Exception[pendingExceptions.Count];
				for (int i = 0; i < exceptions.Length; i++)
				{
					exceptions[i] = pendingExceptions[i].SourceException;
				}

				pendingExceptions.Clear();
				throw new AggregateException("Several exceptions in the window events' handlers.", exceptions);
			}
		}

		#endregion
	}
}
