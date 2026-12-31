using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Hexa.NET.ImGui;
using LELEngine.Graphics;
using LELEngine.Interop.Glfw;
using LELEngine.Mathematics;
using LELEngine.Windowing;
using NVector2 = System.Numerics.Vector2;

namespace LELEngine.Editor
{
	/// <summary>
	///     Dear ImGui's multi-viewports for the editor's main window (the user's ask, 2026-12-18: Unity's floating windows): a
	///     window or tab taken out of the dock space becomes a small window of the system of its own, which goes to another
	///     monitor, maximizes, and docks back into the editor by its tab as any window docks. The platform side of Dear ImGui's
	///     viewports on the engine's windows: each viewport but the main one is a <see cref="NativeWindow" /> with a frame
	///     (popups and tooltips that stick out of their window: without one), a graphics context shared with the main
	///     window's (as the Audio Studio's), an <see cref="ImGuiRenderer" /> of its own, its input into the main window's
	///     ImGui context (<see cref="ImGuiController.AttachWindow" />). Owned by the main window on Windows: above it, no
	///     button of their own in the taskbar, hidden with it when it is minimized. One context of the process has them.
	/// </summary>
	internal sealed unsafe class ImGuiViewports : IDisposable
	{
		#region PrivateFields

		/// <summary>The one context with viewports (Dear ImGui's callbacks are static and name only the viewport).</summary>
		private static ImGuiViewports instance;

		private readonly ImGuiController controller;
		private readonly NativeWindow mainWindow;
		private int monitorsAge = int.MaxValue;
		private bool disposed;

		/// <summary>
		///     The windows of their own that were maximized, by the name of the ImGui window owning them, with their place
		///     before (restoring goes back there): they open maximized again, after a restart too (a file next to the
		///     layout, written when the layout is). Dropped when the window goes back into the editor.
		/// </summary>
		private readonly System.Collections.Generic.Dictionary<string, int[]> maximized = new System.Collections.Generic.Dictionary<string, int[]>();

		private readonly string maximizedFile;
		private readonly bool maximizedWritable;

		// States asked of the windows (maximize, restore): applied before the context's next frame, so Dear ImGui takes the
		// window's new place and size from the system then (a change in the middle of a frame is lost: Dear ImGui clears the
		// windows' requests when the frame's windows are updated).
		private readonly System.Collections.Generic.List<(NativeWindow window, WindowState state, int[] normal)> stateRequests =
			new System.Collections.Generic.List<(NativeWindow, WindowState, int[])>();

		private static readonly ClearValue Background = new ClearValue(0.11f, 0.11f, 0.12f, 1f);

		/// <summary>A viewport's window and what goes with it; the main viewport's is the main window, not owned.</summary>
		private sealed class ViewportWindow
		{
			public NativeWindow Window;
			public ImGuiRenderer Renderer;
			public bool Owned;
			public GCHandle Self;
			public ImGuiViewport* Viewport;
			public bool Passthrough;
			public bool TopMost;

			// The ImGui window owning the viewport (its name keys the maximized windows), and the place the window had
			// last while neither maximized nor minimized.
			public string Name;
			public int[] Normal;
			public Action<MaximizedEventArgs> OnMaximized;

			// Dear ImGui's own moves and resizes come back as the window's events: not taken for the user's.
			public int IgnoreMoveFrame = -1;
			public int IgnoreSizeFrame = -1;
			public Action<WindowPositionEventArgs> OnMove;
			public Action<ResizeEventArgs> OnResize;
			public Action<CancelEventArgs> OnClosing;
		}

		#endregion

		#region Constructors

		/// <param name="controller">The context, current; before its first frame.</param>
		public ImGuiViewports(ImGuiController controller)
		{
			if (instance != null)
			{
				throw new InvalidOperationException("Another ImGui context of the process has viewports already.");
			}

			instance = this;
			this.controller = controller;
			mainWindow = controller.Window;

			ImGuiIOPtr io = ImGui.GetIO();
			io.ConfigFlags |= ImGuiConfigFlags.ViewportsEnable;
			// The window under the mouse is the system's word (UpdateHovered), not Dear ImGui's guess.
			io.BackendFlags |= ImGuiBackendFlags.PlatformHasViewports | ImGuiBackendFlags.RendererHasViewports | ImGuiBackendFlags.HasMouseHoveredViewport;
			// Every window out of the dock space is a window of the system (Unity's), even over the main window; with a frame
			// (title bar, maximize, the system's resizing).
			io.ConfigViewportsNoAutoMerge = true;
			io.ConfigViewportsNoDecoration = false;
			// A window dragged for docking turns see-through and the dock targets show on the window they dock into only. Drawn
			// on the moving window too, they stand still on the desktop while the window moves under them, and the system
			// shows a window's new place and its new picture at different moments: they jittered by each frame's move.
			io.ConfigDockingTransparentPayload = true;
			// A window moves by its title bar or tab only (Unity's): a drag inside it (the Game or Scene view's image, which
			// is no item) moved a window of its own.
			io.ConfigWindowsMoveFromTitleBarOnly = true;

			maximizedFile = controller.LayoutFile != null ? System.IO.Path.ChangeExtension(controller.LayoutFile, ".maximized.json") : null;
			maximizedWritable = controller.LayoutWritable;
			LoadMaximized();

			ImGuiPlatformIOPtr platform = ImGui.GetPlatformIO();
			platform.PlatformCreateWindow = (void*)(delegate* unmanaged[Cdecl]<ImGuiViewport*, void>)&CreateWindow;
			platform.PlatformDestroyWindow = (void*)(delegate* unmanaged[Cdecl]<ImGuiViewport*, void>)&DestroyWindow;
			platform.PlatformShowWindow = (void*)(delegate* unmanaged[Cdecl]<ImGuiViewport*, void>)&ShowWindow;
			platform.PlatformSetWindowPos = (void*)(delegate* unmanaged[Cdecl]<ImGuiViewport*, NVector2, void>)&SetWindowPos;
			platform.PlatformSetWindowSize = (void*)(delegate* unmanaged[Cdecl]<ImGuiViewport*, NVector2, void>)&SetWindowSize;
			platform.PlatformSetWindowFocus = (void*)(delegate* unmanaged[Cdecl]<ImGuiViewport*, void>)&SetWindowFocus;
			platform.PlatformGetWindowFocus = (void*)(delegate* unmanaged[Cdecl]<ImGuiViewport*, byte>)&GetWindowFocus;
			platform.PlatformGetWindowMinimized = (void*)(delegate* unmanaged[Cdecl]<ImGuiViewport*, byte>)&GetWindowMinimized;
			platform.PlatformSetWindowTitle = (void*)(delegate* unmanaged[Cdecl]<ImGuiViewport*, byte*, void>)&SetWindowTitle;
			platform.PlatformUpdateWindow = (void*)(delegate* unmanaged[Cdecl]<ImGuiViewport*, void>)&UpdateWindow;
			platform.PlatformSetWindowAlpha = (void*)(delegate* unmanaged[Cdecl]<ImGuiViewport*, float, void>)&SetWindowAlpha;
			// Dear ImGui returns a position and a size by value, which C cannot take from a C# function: cimgui's setters put a
			// function of its own in between that asks these for them through a pointer (kept in the current context).
			var getPosition = (delegate* unmanaged[Cdecl]<ImGuiViewport*, NVector2*, void>)&GetWindowPos;
			var getSize = (delegate* unmanaged[Cdecl]<ImGuiViewport*, NVector2*, void>)&GetWindowSize;
			ImGui.PlatformIOSetPlatformGetWindowPos(platform, (delegate*<ImGuiPlatformIO*, delegate*<ImGuiViewport*, NVector2*, void>, void>)(void*)getPosition);
			ImGui.PlatformIOSetPlatformGetWindowSize(platform, (delegate*<ImGuiPlatformIO*, delegate*<ImGuiViewport*, NVector2*, void>, void>)(void*)getSize);

			UpdateMonitors();

			// The main viewport is the main window.
			ImGuiViewport* main = ImGui.GetMainViewport().Handle;
			var data = new ViewportWindow { Window = mainWindow, Owned = false, Viewport = main };
			data.Self = GCHandle.Alloc(data);
			main->PlatformUserData = (void*)GCHandle.ToIntPtr(data.Self);
			main->PlatformHandle = (void*)mainWindow.WindowPtr;
			main->PlatformHandleRaw = (void*)mainWindow.Win32Window;
		}

		#endregion

		#region PublicMethods

		/// <summary>Before the context's frame: the monitors are read again now and then (one plugged in, the desktop rearranged).</summary>
		public void NewFrame()
		{
			if (++monitorsAge >= 60)
			{
				UpdateMonitors();
			}

			ApplyStateRequests();
			UpdateHovered();
		}

		/// <summary>
		///     Tells Dear ImGui which viewport's window the system has under the mouse, also while a press holds the mouse in
		///     another window (a drag). Left to itself it takes, of the windows holding the mouse's place, the one focused
		///     last; but a window of its own stays above the main window that owns it whichever has the focus, so after a
		///     press in the main window the mouse over such a window counted as over the main window under it: what was
		///     dragged out of the main window could not be dropped there. Windows that let the mouse through (a drag's
		///     label, a window dragged for docking) are never the one.
		/// </summary>
		private static void UpdateHovered()
		{
			uint hovered = 0;
			ref ImVector<ImGuiViewportPtr> viewports = ref ImGui.GetPlatformIO().Viewports;
			for (int i = 0; i < viewports.Size; i++)
			{
				ImGuiViewport* viewport = viewports.Data[i].Handle;
				ViewportWindow data = Of(viewport);
				if (data != null && data.Window.Exists && (viewport->Flags & ImGuiViewportFlags.NoInputs) == 0 && Glfw.GetWindowAttrib(data.Window.Handle, GlfwWindowAttrib.Hovered) != 0)
				{
					hovered = viewport->ID;
					break;
				}
			}

			ImGui.GetIO().AddMouseViewportEvent(hovered);
		}

		/// <summary>
		///     Maximizes, restores or minimizes a viewport's window of its own before the next frame (Maximize On Play, the Scene
		///     view's Maximize for a window of its own). Nothing for the main window or a window that is gone by then.
		/// </summary>
		public void RequestState(NativeWindow window, WindowState state)
		{
			if (window != null && window != mainWindow)
			{
				stateRequests.Add((window, state, null));
			}
		}

		/// <summary>The window of a viewport is one of its own (not the main window).</summary>
		public bool IsOwnWindow(uint viewportId)
		{
			NativeWindow window = WindowOf(viewportId);
			return window != null && window != mainWindow;
		}

		private void ApplyStateRequests()
		{
			if (stateRequests.Count == 0)
			{
				return;
			}

			var requests = stateRequests.ToArray();
			stateRequests.Clear();
			ref ImVector<ImGuiViewportPtr> viewports = ref ImGui.GetPlatformIO().Viewports;
			foreach ((NativeWindow window, WindowState state, int[] normal) in requests)
			{
				for (int i = 1; i < viewports.Size; i++)
				{
					ImGuiViewport* viewport = viewports.Data[i].Handle;
					ViewportWindow data = Of(viewport);
					if (data == null || data.Window != window || !window.Exists)
					{
						continue;
					}

					if (normal != null)
					{
						// The place restoring goes back to, then maximized over it (the system keeps the place it had).
						window.ClientLocation = new Vector2i(normal[0], normal[1]);
						window.ClientSize = new Vector2i(Math.Max(1, normal[2]), Math.Max(1, normal[3]));
						data.Normal = normal;
					}

					if (window.WindowState != state)
					{
						window.WindowState = state;
					}

					// Dear ImGui takes the window's place and size from the system in the frame that follows.
					viewport->PlatformRequestMove = 1;
					viewport->PlatformRequestResize = 1;
					break;
				}
			}
		}

		/// <summary>
		///     After the frame is ended and its main window drawn: Dear ImGui makes, moves, resizes and closes the viewports'
		///     windows, then each draws its part of the frame and presents it. The main window's contexts are current after.
		/// </summary>
		public void UpdateAndRender()
		{
			controller.Activate();
			try
			{
				ImGui.UpdatePlatformWindows();
				ref ImVector<ImGuiViewportPtr> viewports = ref ImGui.GetPlatformIO().Viewports;
				for (int i = 1; i < viewports.Size; i++)
				{
					ImGuiViewport* viewport = viewports.Data[i].Handle;
					ViewportWindow data = Of(viewport);
					if (data == null || !data.Owned || (viewport->Flags & ImGuiViewportFlags.IsMinimized) != 0)
					{
						continue;
					}

					Render(data, viewport);
				}
			}
			finally
			{
				mainWindow.MakeCurrent();
				controller.Activate();
			}

			// Their input's frame (the game's mouse in a Game window of its own reads its movement per frame).
			ref ImVector<ImGuiViewportPtr> shown = ref ImGui.GetPlatformIO().Viewports;
			for (int i = 1; i < shown.Size; i++)
			{
				ViewportWindow data = Of(shown.Data[i].Handle);
				if (data != null && data.Owned)
				{
					data.Window.NewInputFrame();
				}
			}
		}

		/// <summary>The windows of the viewports follow the frame without drawing (a frame that showed nothing: the font atlas's first).</summary>
		public void UpdateWithoutRender()
		{
			ImGui.UpdatePlatformWindows();
			mainWindow.MakeCurrent();
		}

		/// <summary>
		///     Closes every viewport's window but the main one (the main window hidden for the project chooser): Dear ImGui
		///     makes them again when their windows are drawn next.
		/// </summary>
		public void CloseWindows()
		{
			controller.Activate();
			ref ImVector<ImGuiViewportPtr> viewports = ref ImGui.GetPlatformIO().Viewports;
			for (int i = viewports.Size - 1; i >= 1; i--)
			{
				ImGuiViewportPtr viewport = viewports.Data[i];
				if (viewport.PlatformWindowCreated)
				{
					ImGuiP.DestroyPlatformWindow((ImGuiViewportP*)viewport.Handle);
				}
			}

			mainWindow.MakeCurrent();
		}

		/// <summary>The window of a viewport of the context (null: no such viewport, or it has no window yet). The context is current.</summary>
		public NativeWindow WindowOf(uint viewportId)
		{
			ImGuiViewportPtr viewport = ImGui.FindViewportByID(viewportId);
			return viewport.IsNull ? null : Of(viewport.Handle)?.Window;
		}

		public void Dispose()
		{
			if (disposed)
			{
				return;
			}

			disposed = true;
			controller.Activate();
			try
			{
				// Every viewport's window, the main one's data too (Dear ImGui asks the platform to forget it).
				ImGui.DestroyPlatformWindows();
			}
			finally
			{
				instance = null;
				if (mainWindow.Exists && mainWindow.Context != null)
				{
					mainWindow.MakeCurrent();
				}
			}
		}

		#endregion

		#region PrivateMethods

		private static ViewportWindow Of(ImGuiViewport* viewport)
		{
			if (viewport == null || viewport->PlatformUserData == null)
			{
				return null;
			}

			return GCHandle.FromIntPtr((IntPtr)viewport->PlatformUserData).Target as ViewportWindow;
		}

		private void Render(ViewportWindow data, ImGuiViewport* viewport)
		{
			NativeWindow window = data.Window;
			Vector2i size = window.FramebufferSize;
			if (size.X <= 0 || size.Y <= 0 || viewport->DrawData == null)
			{
				return;
			}

			window.MakeCurrent();
			CommandList commands = Gfx.Commands;
			commands.BeginRenderPass(Gfx.Device.Backbuffer, null, LoadOperation.Clear, Background);
			commands.SetViewport(0, 0, size.X, size.Y);
			data.Renderer.Render(viewport->DrawData, size.X, size.Y);
			window.Context.SwapBuffers();
		}

		/// <summary>Dear ImGui's list of monitors (where windows may go, what a maximized one fills): the desktop's.</summary>
		private void UpdateMonitors()
		{
			monitorsAge = 0;
			ReadOnlySpan<GlfwMonitor> monitors = Glfw.GetMonitors();
			RawVector* list = (RawVector*)&ImGui.GetPlatformIO().Handle->Monitors;
			int count = Math.Max(1, monitors.Length);
			if (list->Capacity < count)
			{
				if (list->Data != null)
				{
					ImGui.MemFree(list->Data);
				}

				list->Data = ImGui.MemAlloc((nuint)(count * sizeof(ImGuiPlatformMonitor)));
				list->Capacity = count;
			}

			var entries = (ImGuiPlatformMonitor*)list->Data;
			if (monitors.Length == 0)
			{
				// No monitor reported (a session without a display): one as large as the main window, so Dear ImGui has one.
				entries[0] = new ImGuiPlatformMonitor { MainPos = NVector2.Zero, MainSize = new NVector2(1920, 1080), WorkPos = NVector2.Zero, WorkSize = new NVector2(1920, 1080), DpiScale = 1f };
				list->Size = 1;
				return;
			}

			for (int i = 0; i < monitors.Length; i++)
			{
				GlfwMonitor monitor = monitors[i];
				Glfw.GetMonitorPos(monitor, out int x, out int y);
				GlfwVidMode mode = Glfw.GetVideoMode(monitor);
				Glfw.GetMonitorWorkarea(monitor, out int workX, out int workY, out int workWidth, out int workHeight);
				var main = new NVector2(x, y);
				var mainSize = new NVector2(Math.Max(1, mode.Width), Math.Max(1, mode.Height));
				var work = new NVector2(workX, workY);
				var workArea = new NVector2(workWidth, workHeight);
				if (workArea.X <= 0 || workArea.Y <= 0)
				{
					// Dear ImGui wants the work area inside the monitor: without one, the monitor itself.
					work = main;
					workArea = mainSize;
				}

				Glfw.GetMonitorContentScale(monitor, out float scale, out _);
				entries[i] = new ImGuiPlatformMonitor
				{
					MainPos = main,
					MainSize = mainSize,
					WorkPos = work,
					WorkSize = workArea,
					DpiScale = scale > 0f ? scale : 1f
				};
			}

			list->Size = monitors.Length;
		}

		/// <summary>Dear ImGui's ImVector as it lies in memory (its items are allocated with Dear ImGui's allocator).</summary>
		[StructLayout(LayoutKind.Sequential)]
		private struct RawVector
		{
			public int Size;
			public int Capacity;
			public void* Data;
		}

		private void Create(ImGuiViewport* viewport)
		{
			bool decorated = (viewport->Flags & ImGuiViewportFlags.NoDecoration) == 0;
			var window = new NativeWindow(new NativeWindowSettings
			{
				ClientSize = new Vector2i(Math.Max(1, (int)viewport->Size.X), Math.Max(1, (int)viewport->Size.Y)),
				Title = "LELEngine",
				APIVersion = mainWindow.APIVersion,
				Profile = mainWindow.Profile,
				Flags = mainWindow.Flags,
				SharedContext = mainWindow.Context,
				StartFocused = false,
				StartVisible = false,
				// Shown under a drag: the keyboard and the press stay where they are (a window losing the focus lets go of its buttons).
				FocusOnShow = false,
				WindowBorder = decorated ? WindowBorder.Resizable : WindowBorder.Hidden
			});

			var data = new ViewportWindow { Window = window, Owned = true, Viewport = viewport };
			try
			{
				// Its context is current since it was made: its swaps never wait for the display (the main window's do), and
				// its renderer's objects are made in it.
				window.Context.SwapInterval = 0;
				data.Renderer = new ImGuiRenderer();
				window.ClientLocation = new Vector2i((int)viewport->Pos.X, (int)viewport->Pos.Y);
				data.IgnoreMoveFrame = ImGui.GetFrameCount();
				data.TopMost = (viewport->Flags & ImGuiViewportFlags.TopMost) != 0;
				if (data.TopMost)
				{
					Glfw.SetWindowAttrib(window.Handle, GlfwWindowAttrib.Floating, 1);
				}
			}
			finally
			{
				mainWindow.MakeCurrent();
				controller.Activate();
			}

			ImGuiWindow* owner = ((ImGuiViewportP*)viewport)->Window;
			data.Name = owner != null && owner->Name != null ? Marshal.PtrToStringUTF8((IntPtr)owner->Name) : null;
			data.Normal = new[] { (int)viewport->Pos.X, (int)viewport->Pos.Y, Math.Max(1, (int)viewport->Size.X), Math.Max(1, (int)viewport->Size.Y) };
			data.OnMove = _ =>
			{
				RememberNormal(data);
				if (data.Viewport != null && ImGui.GetFrameCount() > data.IgnoreMoveFrame + 1)
				{
					data.Viewport->PlatformRequestMove = 1;
				}
			};
			data.OnResize = _ =>
			{
				RememberNormal(data);
				if (data.Viewport != null && ImGui.GetFrameCount() > data.IgnoreSizeFrame + 1)
				{
					data.Viewport->PlatformRequestResize = 1;
				}
			};
			// Maximized by the user (the title bar's button, a double click, Maximize On Play): it opens maximized again.
			data.OnMaximized = e =>
			{
				if (data.Name == null)
				{
					return;
				}

				if (e.IsMaximized)
				{
					maximized[data.Name] = data.Normal;
				}
				else
				{
					maximized.Remove(data.Name);
				}

				SaveMaximized();
			};
			window.Maximized += data.OnMaximized;
			// The system's close button closes the windows in it (Dear ImGui closes them); the window goes with its viewport.
			data.OnClosing = e =>
			{
				e.Cancel = true;
				if (data.Viewport != null)
				{
					data.Viewport->PlatformRequestClose = 1;
				}
			};
			window.Move += data.OnMove;
			window.Resize += data.OnResize;
			window.Closing += data.OnClosing;

			data.Self = GCHandle.Alloc(data);
			viewport->PlatformUserData = (void*)GCHandle.ToIntPtr(data.Self);
			viewport->PlatformHandle = (void*)window.WindowPtr;
			viewport->PlatformHandleRaw = (void*)window.Win32Window;
			controller.AttachWindow(window);
		}

		private void Destroy(ImGuiViewport* viewport)
		{
			ViewportWindow data = Of(viewport);
			if (data != null)
			{
				data.Viewport = null;
				if (data.Owned)
				{
					NativeWindow window = data.Window;
					ForgetMaximizedIfDocked(data.Name);
					controller.DetachWindow(window);
					window.Move -= data.OnMove;
					window.Resize -= data.OnResize;
					window.Closing -= data.OnClosing;
					window.Maximized -= data.OnMaximized;
					if (window.Exists)
					{
						// Its renderer's objects and its context's own go in its context.
						window.MakeCurrent();
						data.Renderer?.Dispose();
						window.Dispose();
					}

					if (mainWindow.Exists && mainWindow.Context != null)
					{
						mainWindow.MakeCurrent();
					}

					controller.Activate();
				}

				data.Self.Free();
			}

			viewport->PlatformUserData = null;
			viewport->PlatformHandle = null;
			viewport->PlatformHandleRaw = null;
		}

		private static void Show(ViewportWindow data)
		{
			NativeWindow window = data.Window;
			if (OperatingSystem.IsWindows() && instance != null)
			{
				// Owned by the editor's window (Unity's floating windows): always above it, minimized with it, and no button of
				// its own in the taskbar (GLFW makes every window an "app window": that style goes).
				IntPtr handle = window.Win32Window;
				SetWindowLongPtrW(handle, GWLP_HWNDPARENT, instance.mainWindow.Win32Window);
				long style = GetWindowLongPtrW(handle, GWL_EXSTYLE).ToInt64();
				SetWindowLongPtrW(handle, GWL_EXSTYLE, new IntPtr(style & ~WS_EX_APPWINDOW));
			}

			window.IsVisible = true;
			if (data.Name != null && instance != null && instance.maximized.TryGetValue(data.Name, out int[] normal))
			{
				// Maximized when it was last shown: again, restoring to its place before.
				instance.stateRequests.Add((window, WindowState.Maximized, normal));
			}
		}

		/// <summary>The window's place while it is neither maximized nor minimized (what restoring goes back to).</summary>
		private static void RememberNormal(ViewportWindow data)
		{
			NativeWindow window = data.Window;
			if (!window.Exists || Glfw.GetWindowAttrib(window.Handle, GlfwWindowAttrib.Maximized) != 0 || Glfw.GetWindowAttrib(window.Handle, GlfwWindowAttrib.Iconified) != 0)
			{
				return;
			}

			Vector2i location = window.ClientLocation;
			Vector2i size = window.ClientSize;
			data.Normal = new[] { location.X, location.Y, size.X, size.Y };
		}

		/// <summary>
		///     A viewport's window goes: when its ImGui window went back into the editor (docked, the main window's), it
		///     no longer opens maximized. Closed, or the editor closing, it does.
		/// </summary>
		private void ForgetMaximizedIfDocked(string name)
		{
			if (name == null || !maximized.ContainsKey(name) || disposed)
			{
				return;
			}

			ImGuiWindowPtr window = ImGuiP.FindWindowByName(name);
			if (window.IsNull || !(window.Active || window.WasActive))
			{
				return;
			}

			if (window.DockIsActive || window.ViewportId == ImGui.GetMainViewport().ID)
			{
				maximized.Remove(name);
				SaveMaximized();
			}
		}

		private void LoadMaximized()
		{
			try
			{
				if (maximizedFile == null || !System.IO.File.Exists(maximizedFile))
				{
					return;
				}

				var read = System.Text.Json.JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<string, int[]>>(System.IO.File.ReadAllText(maximizedFile));
				foreach (var entry in read ?? new System.Collections.Generic.Dictionary<string, int[]>())
				{
					if (entry.Key != null && entry.Value != null && entry.Value.Length == 4)
					{
						maximized[entry.Key] = entry.Value;
					}
				}
			}
			catch (Exception e) when (e is System.IO.IOException || e is System.Text.Json.JsonException || e is UnauthorizedAccessException)
			{
				Debug.LogWarning("[Editor] Cannot read the maximized windows: " + e.Message);
			}
		}

		private void SaveMaximized()
		{
			if (maximizedFile == null || !maximizedWritable)
			{
				return;
			}

			try
			{
				System.IO.File.WriteAllText(maximizedFile, System.Text.Json.JsonSerializer.Serialize(maximized));
			}
			catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException)
			{
				Debug.LogWarning("[Editor] Cannot save the maximized windows: " + e.Message);
			}
		}

		private static void Guarded(Action action)
		{
			try
			{
				action();
			}
			catch (Exception e)
			{
				// Nothing may leave a function the native side called.
				Debug.LogException(e);
			}
		}

		// ---------------------------------------------------------------- Dear ImGui's platform callbacks

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void CreateWindow(ImGuiViewport* viewport)
		{
			Guarded(() => instance?.Create(viewport));
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void DestroyWindow(ImGuiViewport* viewport)
		{
			Guarded(() =>
			{
				if (instance != null)
				{
					instance.Destroy(viewport);
				}
				else
				{
					viewport->PlatformUserData = null;
					viewport->PlatformHandle = null;
				}
			});
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void ShowWindow(ImGuiViewport* viewport)
		{
			Guarded(() =>
			{
				ViewportWindow data = Of(viewport);
				if (data != null && data.Owned)
				{
					Show(data);
				}
			});
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void SetWindowPos(ImGuiViewport* viewport, NVector2 position)
		{
			Guarded(() =>
			{
				ViewportWindow data = Of(viewport);
				if (data != null)
				{
					data.IgnoreMoveFrame = ImGui.GetFrameCount();
					data.Window.ClientLocation = new Vector2i((int)position.X, (int)position.Y);
				}
			});
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void GetWindowPos(ImGuiViewport* viewport, NVector2* position)
		{
			NVector2 result = default;
			Guarded(() =>
			{
				ViewportWindow data = Of(viewport);
				if (data != null)
				{
					Vector2i client = data.Window.ClientLocation;
					result = new NVector2(client.X, client.Y);
				}
			});
			*position = result;
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void SetWindowSize(ImGuiViewport* viewport, NVector2 size)
		{
			Guarded(() =>
			{
				ViewportWindow data = Of(viewport);
				if (data != null)
				{
					data.IgnoreSizeFrame = ImGui.GetFrameCount();
					data.Window.ClientSize = new Vector2i(Math.Max(1, (int)size.X), Math.Max(1, (int)size.Y));
				}
			});
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void GetWindowSize(ImGuiViewport* viewport, NVector2* size)
		{
			NVector2 result = default;
			Guarded(() =>
			{
				ViewportWindow data = Of(viewport);
				if (data != null)
				{
					Vector2i client = data.Window.ClientSize;
					result = new NVector2(client.X, client.Y);
				}
			});
			*size = result;
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void SetWindowFocus(ImGuiViewport* viewport)
		{
			Guarded(() => Of(viewport)?.Window.Focus());
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static byte GetWindowFocus(ImGuiViewport* viewport)
		{
			ViewportWindow data = Of(viewport);
			return data != null && data.Window.Exists && Glfw.GetWindowAttrib(data.Window.Handle, GlfwWindowAttrib.Focused) != 0 ? (byte)1 : (byte)0;
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static byte GetWindowMinimized(ImGuiViewport* viewport)
		{
			ViewportWindow data = Of(viewport);
			return data != null && data.Window.Exists && Glfw.GetWindowAttrib(data.Window.Handle, GlfwWindowAttrib.Iconified) != 0 ? (byte)1 : (byte)0;
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void SetWindowTitle(ImGuiViewport* viewport, byte* title)
		{
			Guarded(() =>
			{
				ViewportWindow data = Of(viewport);
				if (data != null && data.Owned)
				{
					// Dear ImGui's title is the window's name: what follows "##" or "###" is its id, not shown.
					string text = Marshal.PtrToStringUTF8((IntPtr)title) ?? "";
					int hidden = text.IndexOf("##", StringComparison.Ordinal);
					data.Window.Title = hidden >= 0 ? text.Substring(0, hidden) : text;
				}
			});
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void SetWindowAlpha(ImGuiViewport* viewport, float alpha)
		{
			Guarded(() =>
			{
				ViewportWindow data = Of(viewport);
				if (data != null && data.Owned && data.Window.Exists)
				{
					Glfw.SetWindowOpacity(data.Window.Handle, Math.Clamp(alpha, 0f, 1f));
				}
			});
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static void UpdateWindow(ImGuiViewport* viewport)
		{
			Guarded(() =>
			{
				ViewportWindow data = Of(viewport);
				if (data == null || !data.Owned)
				{
					return;
				}

				// A window dragged for docking lets the mouse through to what is under it; tooltips stay above everything.
				bool passthrough = (viewport->Flags & ImGuiViewportFlags.NoInputs) != 0;
				if (passthrough != data.Passthrough)
				{
					data.Passthrough = passthrough;
					Glfw.SetWindowAttrib(data.Window.Handle, GlfwWindowAttrib.MousePassthrough, passthrough ? 1 : 0);
				}

				bool topMost = (viewport->Flags & ImGuiViewportFlags.TopMost) != 0;
				if (topMost != data.TopMost)
				{
					data.TopMost = topMost;
					Glfw.SetWindowAttrib(data.Window.Handle, GlfwWindowAttrib.Floating, topMost ? 1 : 0);
				}
			});
		}

		private const int GWL_EXSTYLE = -20;
		private const int GWLP_HWNDPARENT = -8;
		private const long WS_EX_APPWINDOW = 0x00040000;

		[DllImport("user32.dll")]
		private static extern IntPtr GetWindowLongPtrW(IntPtr window, int index);

		[DllImport("user32.dll")]
		private static extern IntPtr SetWindowLongPtrW(IntPtr window, int index, IntPtr value);

		#endregion
	}
}
