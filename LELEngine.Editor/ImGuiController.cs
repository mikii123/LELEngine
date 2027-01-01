using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Hexa.NET.ImGui;
using Hexa.NET.ImGuizmo;
using LELEngine.Graphics;
using LELEngine.Interop.Glfw;
using LELEngine.Mathematics;
using LELEngine.Windowing;
using NVector2 = System.Numerics.Vector2;

namespace LELEngine.Editor
{
	/// <summary>
	///     Dear ImGui platform and renderer backend for an engine window: feeds window input into ImGui and draws
	///     its draw lists with the engine's graphics commands. Implements the ImGui 1.92 texture protocol (the backend creates, updates and
	///     destroys the textures ImGui asks for, e.g. the font atlas as glyphs are added).
	/// </summary>
	internal sealed unsafe class ImGuiController : IDisposable
	{
		#region PublicFields

		public ImGuiContextPtr Context { get; }

		#endregion

		#region PrivateFields

		private readonly NativeWindow window;

		/// <summary>The layout file as ImGui's own ini file (UTF-8, ImGui writes it as the layout changes); null: read-only.</summary>
		private IntPtr iniPath;

		private string iniFileName;

		/// <summary>The preferences' theme version this context shows (<see cref="ApplyStyle" />).</summary>
		private int themeVersion = -1;

		private readonly ImGuiRenderer renderer;
		private ImGuiMouseCursor lastCursor = (ImGuiMouseCursor)(-2);
		private MouseCursor shownCursor = MouseCursor.Default;

		/// <summary>The windows whose input this context takes: its own, then (multi-viewports) every window of a viewport.</summary>
		private readonly List<InputSource> sources = new List<InputSource>();

		/// <summary>Multi-viewports: the window the mouse is in (null: none of them, as far as their events tell).</summary>
		private NativeWindow mouseWindow;

		/// <summary>Files dropped on one of the windows since the last frame began, and the drop's place in this context.</summary>
		private string[] pendingFiles;
		private NVector2 pendingFilesAt;

		#endregion

		#region Constructors

		public ImGuiController(NativeWindow window, string iniFile)
		{
			this.window = window;
			LayoutFile = iniFile;
			Context = ImGui.CreateContext();
			ImGui.SetCurrentContext(Context);
			ImGuizmo.SetImGuiContext(Context);

			ImGuiIOPtr io = ImGui.GetIO();
			io.ConfigFlags |= ImGuiConfigFlags.DockingEnable | ImGuiConfigFlags.NavEnableKeyboard;
			io.BackendFlags |= ImGuiBackendFlags.RendererHasVtxOffset | ImGuiBackendFlags.RendererHasTextures | ImGuiBackendFlags.HasMouseCursors;

			// The layout follows its changes like the rest of the editor's state (ImGui's default waits 5 s).
			io.IniSavingRate = 0.5f;
			SetLayoutFile(io, iniFile);

			string font = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeui.ttf");
			if (File.Exists(font))
			{
				io.Fonts.AddFontFromFileTTF(font, 17f);
			}
			else
			{
				io.Fonts.AddFontDefault();
			}

			// The bold face marks overridden prefab values in the inspector (EditorFonts.PushBold).
			string bold = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeuib.ttf");
			if (File.Exists(bold))
			{
				EditorFonts.Register((nint)Context.Handle, io.Fonts.AddFontFromFileTTF(bold, 17f));
			}

			// Source code (the console's source view): Consolas or Cascadia Mono, else ImGui's own monospaced font.
			string fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
			string mono = Array.Find(new[] { "consola.ttf", "CascadiaMono.ttf" }, name => File.Exists(Path.Combine(fonts, name)));
			EditorFonts.RegisterMono((nint)Context.Handle, mono != null ? io.Fonts.AddFontFromFileTTF(Path.Combine(fonts, mono), 15f) : io.Fonts.AddFontDefault());

			renderer = new ImGuiRenderer();
			AttachWindow(window);
		}

		#endregion

		#region PublicMethods

		/// <summary>
		///     Applies the editor's theme to this context; again before the next frame when the preferences' theme
		///     changed. A window with a look of its own on top (the Audio Studio) sets its own.
		/// </summary>
		public Action ApplyStyle = EditorStyle.Apply;

		/// <summary>
		///     Whether a key press of the window reaches this context (null: every press does). Releases always reach it, so a
		///     key let go while presses were held back never stays down in the UI.
		/// </summary>
		public Func<KeyboardKeyEventArgs, bool> KeyPressFilter;

		/// <summary>Whether text typed in the window reaches this context now (null: always).</summary>
		public Func<bool> TextInputFilter;

		/// <summary>
		///     Writes the docking layout now, with every dock's front tab (ImGui writes it on its own only when a window moves
		///     or resizes; a tab brought to the front was lost at the next start). Not for read-only layouts.
		/// </summary>
		public void SaveLayout()
		{
			if (iniFileName == null)
			{
				return;
			}

			ImGuiContextPtr previous = ImGui.GetCurrentContext();
			ImGui.SetCurrentContext(Context);
			ImGui.SaveIniSettingsToDisk(iniFileName);
			ImGui.SetCurrentContext(previous);
		}

		/// <summary>
		///     Another project opens in this window: its layout file takes the place of the one read (that one written first,
		///     when writable), its docking and windows' places in place of theirs. Returns whether the file existed (else the
		///     caller builds its default docking). Between frames only.
		/// </summary>
		public bool UseLayout(string iniFile)
		{
			if (string.Equals(Path.GetFullPath(iniFile), Path.GetFullPath(LayoutFile), StringComparison.OrdinalIgnoreCase))
			{
				return File.Exists(iniFile);
			}

			SaveLayout();
			ImGuiContextPtr previous = ImGui.GetCurrentContext();
			ImGui.SetCurrentContext(Context);
			// Every dock node and window setting of the other layout goes; the windows that exist take the new file's places.
			ImGuiP.ClearIniSettings();
			SetLayoutFile(ImGui.GetIO(), iniFile);
			ImGui.SetCurrentContext(previous);
			return File.Exists(iniFile);
		}

		/// <summary>The layout file this context reads (a project's UserSettings/Layout.ini); written only when <see cref="LayoutWritable" />.</summary>
		public string LayoutFile { get; private set; }

		/// <summary>The layout is saved (not an automated run reading the user's).</summary>
		public bool LayoutWritable => iniFileName != null;

		/// <summary>layoutfile=path: the editor's docking layout is read from and written to that file (automated runs too).</summary>
		public static string LayoutFileOverride;

		/// <summary>Automated runs: layout files (layout.ini, ...) are read, never saved.</summary>
		public static bool ReadOnlyLayouts;

		/// <summary>Makes this controller's ImGui context the current one (several windows have their own).</summary>
		public void Activate()
		{
			ImGui.SetCurrentContext(Context);
			ImGuizmo.SetImGuiContext(Context);
		}

		public void NewFrame(float deltaTime, int width, int height)
		{
			Activate();
			if (themeVersion != EditorPreferences.ThemeVersion)
			{
				themeVersion = EditorPreferences.ThemeVersion;
				ApplyStyle();
			}

			ImGuiIOPtr io = ImGui.GetIO();
			io.DisplaySize = new NVector2(Math.Max(1, width), Math.Max(1, height));
			io.DisplayFramebufferScale = new NVector2(1f, 1f);
			io.DeltaTime = deltaTime > 0f ? deltaTime : 1f / 60f;
			UpdateCursor();
			if (Viewports != null)
			{
				Viewports.NewFrame();
				UpdateMouseOutside();
			}

			DroppedFiles = pendingFiles;
			if (pendingFiles != null)
			{
				// The frame that takes them has the mouse where they were dropped, also when it has moved on since.
				pendingFiles = null;
				io.AddMousePosEvent(pendingFilesAt.X, pendingFilesAt.Y);
			}

			ImGui.NewFrame();
			if (Viewports != null)
			{
				// ImGuizmo's own window (a transparent one over the whole main viewport, its default draw list) stays in the main
				// window: on its own it would be a window of the system covering the editor.
				ImGui.SetNextWindowViewport(ImGui.GetMainViewport().ID);
			}

			ImGuizmo.BeginFrame();
			HasDrawn = true;
		}

		/// <summary>
		///     Multi-viewports (<see cref="ImGuiViewports" />): a window taken out of the dock space becomes a window of the
		///     system of its own. Positions in this context are the desktop's from then on (the main window's content at its
		///     place on the desktop), as Dear ImGui's multi-viewports want. Before the context's first frame.
		/// </summary>
		public void EnableViewports()
		{
			if (Viewports == null)
			{
				Activate();
				Viewports = new ImGuiViewports(this);
			}
		}

		/// <summary>The windows of the viewports (null: this context has the one window, positions are its content's).</summary>
		public ImGuiViewports Viewports { get; private set; }

		/// <summary>
		///     After the frame's own window is drawn: the windows of the other viewports are made, moved, resized or closed as
		///     the frame left them, and each draws its part of the frame and presents it. This window's context is current again
		///     after.
		/// </summary>
		public void RenderViewports()
		{
			Viewports?.UpdateAndRender();
		}

		/// <summary>The window of the system a viewport of this context is shown in (this context's own window when it has no other).</summary>
		public NativeWindow WindowOfViewport(uint viewportId)
		{
			return Viewports?.WindowOf(viewportId) ?? window;
		}

		/// <summary>
		///     A position of this context's (an item's place) on the desktop: the same with viewports, else from the window's
		///     content.
		/// </summary>
		public NVector2 ToScreen(NVector2 position)
		{
			if (Viewports != null)
			{
				return position;
			}

			Vector2i client = window.ClientLocation;
			return position + new NVector2(client.X, client.Y);
		}

		/// <summary>A window's input now reaches this context (the windows of its viewports).</summary>
		public void AttachWindow(NativeWindow source)
		{
			if (sources.Exists(s => s.Window == source))
			{
				return;
			}

			if (source.WindowBorder != WindowBorder.Hidden)
			{
				EditorIcon.Apply(source.Win32Window);
			}

			var input = new InputSource(this, source);
			sources.Add(input);
			if (!ReferenceEquals(shownCursor, MouseCursor.Default))
			{
				source.Cursor = shownCursor;
			}

			WindowAttached?.Invoke(source);
		}

		/// <summary>A window's input no longer reaches this context (it is going away).</summary>
		public void DetachWindow(NativeWindow source)
		{
			int index = sources.FindIndex(s => s.Window == source);
			if (index < 0)
			{
				return;
			}

			WindowDetached?.Invoke(source);
			sources[index].Unsubscribe();
			sources.RemoveAt(index);
			if (mouseWindow == source)
			{
				mouseWindow = null;
			}
		}

		/// <summary>
		///     Files and folders dropped from outside (Explorer) on to one of the windows, full paths: there for the one frame
		///     that has the mouse where they were dropped (null in any other), until a window's UI takes them
		///     (<see cref="TakeDroppedFiles" />).
		/// </summary>
		public string[] DroppedFiles { get; private set; }

		/// <summary>The dropped files for the caller alone: what is drawn after it no longer sees them.</summary>
		public string[] TakeDroppedFiles()
		{
			string[] files = DroppedFiles;
			DroppedFiles = null;
			return files;
		}

		/// <summary>The windows whose input reaches this context: its own first.</summary>
		public IEnumerable<NativeWindow> Windows
		{
			get
			{
				foreach (InputSource source in sources)
				{
					yield return source.Window;
				}
			}
		}

		/// <summary>A window's input reaches this context from now on (the editor subscribes the game's input to each).</summary>
		public event Action<NativeWindow> WindowAttached;

		/// <summary>A window's input stops reaching this context (it closes).</summary>
		public event Action<NativeWindow> WindowDetached;

		/// <summary>One of the windows whose input reaches this context has the keyboard focus.</summary>
		public bool AnyWindowFocused
		{
			get
			{
				foreach (InputSource source in sources)
				{
					if (source.Window.IsFocused)
					{
						return true;
					}
				}

				return false;
			}
		}

		/// <summary>Ends the ImGui frame (call before rendering anything the frame's UI shows).</summary>
		public void EndFrame()
		{
			DroppedFiles = null;
			Activate();
			ImGui.Render();
		}

		/// <summary>Draws the ended frame into the bound framebuffer.</summary>
		public void RenderDrawData(int framebufferWidth, int framebufferHeight)
		{
			Activate();
			renderer.Render(framebufferWidth, framebufferHeight);
		}
		/// <summary>The window whose input and GL context this ImGui context has.</summary>
		public NativeWindow Window => window;

		/// <summary>
		///     The ImGui context drew a frame since it was made (window captures copy its layout and window state; a context
		///     that never drew, as the editor's in batch mode, has the layout it read only).
		/// </summary>
		public bool HasDrawn { get; private set; }

		/// <summary>
		///     Contexts sharing this one's font atlas (window captures, menu passes) need it set up by a frame of its owner:
		///     a context that never drew (batch mode) runs one empty frame first.
		/// </summary>
		public void EnsureAtlasReady()
		{
			if (HasDrawn)
			{
				return;
			}

			ImGuiContextPtr previous = ImGui.GetCurrentContext();
			NewFrame(1f / 60f, 64, 64);
			ImGui.EndFrame();
			// With viewports every frame ends with the platform windows updated (ImGui asserts on a frame without).
			Viewports?.UpdateWithoutRender();
			ImGui.SetCurrentContext(previous);
			ImGuizmo.SetImGuiContext(previous);
		}

		public void Dispose()
		{
			Activate();
			// The viewports' windows go first (their input, their renderers in their own contexts).
			Viewports?.Dispose();
			Viewports = null;
			Activate();
			while (sources.Count > 0)
			{
				DetachWindow(sources[^1].Window);
			}

			ImGuiRenderer.DestroyOwnTextures();
			renderer.Dispose();
			EditorFonts.Forget((nint)Context.Handle);
			ImGui.DestroyContext(Context);
			// ImGuizmo is linked with its own copy of ImGui, whose context pointer was this one. Left dangling, the process
			// crashed when it exited after a gizmo drag: ImGuizmo's static state frees its buffers through that copy's
			// MemFree, which reads the (freed) context's allocation statistics (access violation in cimguizmo.dll).
			ImGuizmo.SetImGuiContext(ImGui.GetCurrentContext());
			Marshal.FreeCoTaskMem(iniPath);
			iniPath = IntPtr.Zero;
		}

		#endregion

		#region PrivateMethods

		/// <summary>
		///     Reads <paramref name="iniFile" /> into the context (the current one), which then writes its changes there; read only
		///     for automated runs (<see cref="ReadOnlyLayouts" />: a test docking windows would move the user's).
		/// </summary>
		private void SetLayoutFile(ImGuiIOPtr io, string iniFile)
		{
			io.IniFilename = null;
			Marshal.FreeCoTaskMem(iniPath);
			iniPath = IntPtr.Zero;
			iniFileName = null;
			LayoutFile = iniFile;
			if (File.Exists(iniFile))
			{
				ImGui.LoadIniSettingsFromDisk(iniFile);
			}

			if (ReadOnlyLayouts)
			{
				return;
			}

			UserSettings.PrepareFolder(iniFile);
			// ImGui opens its ini file by a UTF-8 path.
			iniPath = Marshal.StringToCoTaskMemUTF8(iniFile);
			iniFileName = iniFile;
			io.IniFilename = (byte*)iniPath;
		}

		private void UpdateCursor()
		{
			ImGuiMouseCursor cursor = ImGui.GetMouseCursor();
			if (cursor == lastCursor)
			{
				return;
			}

			lastCursor = cursor;
			switch (cursor)
			{
				case ImGuiMouseCursor.TextInput:
					shownCursor = MouseCursor.IBeam;
					break;
				case ImGuiMouseCursor.ResizeEw:
					shownCursor = MouseCursor.ResizeEW;
					break;
				case ImGuiMouseCursor.ResizeNs:
					shownCursor = MouseCursor.ResizeNS;
					break;
				case ImGuiMouseCursor.ResizeNesw:
					shownCursor = MouseCursor.ResizeNESW;
					break;
				case ImGuiMouseCursor.ResizeNwse:
					shownCursor = MouseCursor.ResizeNWSE;
					break;
				case ImGuiMouseCursor.ResizeAll:
					shownCursor = MouseCursor.ResizeAll;
					break;
				case ImGuiMouseCursor.NotAllowed:
					shownCursor = MouseCursor.NotAllowed;
					break;
				case ImGuiMouseCursor.Hand:
					shownCursor = MouseCursor.PointingHand;
					break;
				default:
					shownCursor = MouseCursor.Default;
					break;
			}

			// Every window of the context shows it (the mouse is over one of them, or drags across them).
			foreach (InputSource source in sources)
			{
				source.Window.Cursor = shownCursor;
			}
		}

		/// <summary>
		///     Multi-viewports: while the mouse is in none of the windows (a window dragged out past them all, a press held
		///     outside), its place on the desktop is read from the window that has the keyboard focus, as Dear ImGui's GLFW
		///     backend does: a drag goes on wherever the mouse is.
		/// </summary>
		private void UpdateMouseOutside()
		{
			if (mouseWindow != null)
			{
				return;
			}

			foreach (InputSource source in sources)
			{
				NativeWindow focused = source.Window;
				if (!focused.IsFocused || focused.CursorState == CursorState.Grabbed)
				{
					continue;
				}

				Glfw.GetCursorPos(focused.Handle, out double x, out double y);
				Vector2i client = focused.ClientLocation;
				ImGui.GetIO().AddMousePosEvent((float)x + client.X, (float)y + client.Y);
				return;
			}
		}

		/// <summary>One window's events for the context: subscribed while the window's input reaches it.</summary>
		private sealed class InputSource
		{
			public readonly NativeWindow Window;
			private readonly Action<KeyboardKeyEventArgs> keyDown;
			private readonly Action<KeyboardKeyEventArgs> keyUp;
			private readonly Action<TextInputEventArgs> textInput;
			private readonly Action<MouseButtonEventArgs> mouseDown;
			private readonly Action<MouseButtonEventArgs> mouseUp;
			private readonly Action<MouseMoveEventArgs> mouseMove;
			private readonly Action<MouseWheelEventArgs> mouseWheel;
			private readonly Action<FocusedChangedEventArgs> focusChanged;
			private readonly Action mouseEnter;
			private readonly Action mouseLeave;
			private readonly Action<FileDropEventArgs> fileDrop;

			public InputSource(ImGuiController controller, NativeWindow window)
			{
				Window = window;
				keyDown = controller.OnKeyDown;
				keyUp = controller.OnKeyUp;
				textInput = controller.OnTextInput;
				mouseDown = controller.OnMouseDown;
				mouseUp = controller.OnMouseUp;
				mouseMove = e => controller.OnMouseMove(window, e);
				mouseWheel = controller.OnMouseWheel;
				focusChanged = controller.OnFocusChanged;
				mouseEnter = () => controller.OnMouseEnter(window);
				mouseLeave = () => controller.OnMouseLeave(window);
				fileDrop = e => controller.OnFileDrop(window, e);
				window.KeyDown += keyDown;
				window.KeyUp += keyUp;
				window.TextInput += textInput;
				window.MouseDown += mouseDown;
				window.MouseUp += mouseUp;
				window.MouseMove += mouseMove;
				window.MouseWheel += mouseWheel;
				window.FocusedChanged += focusChanged;
				window.MouseEnter += mouseEnter;
				window.MouseLeave += mouseLeave;
				window.FileDrop += fileDrop;
			}

			public void Unsubscribe()
			{
				Window.KeyDown -= keyDown;
				Window.KeyUp -= keyUp;
				Window.TextInput -= textInput;
				Window.MouseDown -= mouseDown;
				Window.MouseUp -= mouseUp;
				Window.MouseMove -= mouseMove;
				Window.MouseWheel -= mouseWheel;
				Window.FocusedChanged -= focusChanged;
				Window.MouseEnter -= mouseEnter;
				Window.MouseLeave -= mouseLeave;
				Window.FileDrop -= fileDrop;
			}
		}

		// Window events arrive for one window at a time; each handler feeds its own context.

		// What the user does in the editor may change what the views show through code that tells nobody (an editor
		// script's button calling into a component): a key, a click or the wheel draws the views for this many frames (and
		// they settle after, ViewRefresh), a drag for as long as it goes. Moving the mouse alone draws nothing: an editor
		// nobody touches stays idle.
		private const int ActedFrames = 30;

		private void OnKeyDown(KeyboardKeyEventArgs e)
		{
			if (KeyPressFilter != null && !KeyPressFilter(e))
			{
				// Held back whole, modifiers too (Alt alone toggles ImGui's menu layer).
				return;
			}

			Application.RequestRepaint(ActedFrames);
			ImGui.SetCurrentContext(Context);
			UpdateModifiers(e.Modifiers);
			ImGuiKey key = MapKey(e.Key);
			if (key != ImGuiKey.None)
			{
				ImGui.GetIO().AddKeyEvent(key, true);
			}
		}

		private void OnKeyUp(KeyboardKeyEventArgs e)
		{
			ImGui.SetCurrentContext(Context);
			UpdateModifiers(e.Modifiers);
			ImGuiKey key = MapKey(e.Key);
			if (key != ImGuiKey.None)
			{
				ImGui.GetIO().AddKeyEvent(key, false);
			}
		}

		private static void UpdateModifiers(KeyModifiers modifiers)
		{
			ImGuiIOPtr io = ImGui.GetIO();
			io.AddKeyEvent(ImGuiKey.ModCtrl, (modifiers & KeyModifiers.Control) != 0);
			io.AddKeyEvent(ImGuiKey.ModShift, (modifiers & KeyModifiers.Shift) != 0);
			io.AddKeyEvent(ImGuiKey.ModAlt, (modifiers & KeyModifiers.Alt) != 0);
			io.AddKeyEvent(ImGuiKey.ModSuper, (modifiers & KeyModifiers.Super) != 0);
		}

		private void OnTextInput(TextInputEventArgs e)
		{
			if (TextInputFilter != null && !TextInputFilter())
			{
				return;
			}

			Application.RequestRepaint(ActedFrames);
			ImGui.SetCurrentContext(Context);
			ImGui.GetIO().AddInputCharacter((uint)e.Unicode);
		}

		private void OnMouseDown(MouseButtonEventArgs e)
		{
			Application.RequestRepaint(ActedFrames);
			ImGui.SetCurrentContext(Context);
			int button = MapMouseButton(e.Button);
			if (button >= 0)
			{
				ImGui.GetIO().AddMouseButtonEvent(button, true);
			}
		}

		private void OnMouseUp(MouseButtonEventArgs e)
		{
			Application.RequestRepaint(ActedFrames);
			ImGui.SetCurrentContext(Context);
			int button = MapMouseButton(e.Button);
			if (button >= 0)
			{
				ImGui.GetIO().AddMouseButtonEvent(button, false);
			}
		}

		private void OnMouseMove(NativeWindow source, MouseMoveEventArgs e)
		{
			// A drag (a button held while the mouse moves): a slider or a handle of a script's own changes values as it goes.
			if (source.MouseState.IsAnyButtonDown)
			{
				Application.RequestRepaint(2);
			}

			ImGui.SetCurrentContext(Context);
			// A grabbed cursor (game view mouse look) has no meaningful position for the UI.
			if (source.CursorState == CursorState.Grabbed)
			{
				return;
			}

			if (Viewports != null)
			{
				// The desktop's coordinates (a window held by the mouse reports moves past its edges too).
				Vector2i client = source.ClientLocation;
				ImGui.GetIO().AddMousePosEvent(e.X + client.X, e.Y + client.Y);
			}
			else
			{
				ImGui.GetIO().AddMousePosEvent(e.X, e.Y);
			}
		}

		private void OnMouseEnter(NativeWindow source)
		{
			mouseWindow = source;
		}

		private void OnMouseLeave(NativeWindow source)
		{
			if (Viewports == null || mouseWindow != source)
			{
				return;
			}

			mouseWindow = null;
			// Out of every window: nothing of the UI is under the mouse (a press held goes on: UpdateMouseOutside reads it).
			if (!source.MouseState.IsAnyButtonDown)
			{
				ImGui.SetCurrentContext(Context);
				ImGui.GetIO().AddMousePosEvent(-float.MaxValue, -float.MaxValue);
			}
		}

		private void OnFileDrop(NativeWindow source, FileDropEventArgs e)
		{
			Application.RequestRepaint(ActedFrames);
			pendingFiles = e.FileNames;
			pendingFilesAt = new NVector2(e.Position.X, e.Position.Y);
			if (Viewports != null)
			{
				Vector2i client = source.ClientLocation;
				pendingFilesAt += new NVector2(client.X, client.Y);
			}
		}

		private void OnMouseWheel(MouseWheelEventArgs e)
		{
			Application.RequestRepaint(ActedFrames);
			ImGui.SetCurrentContext(Context);
			ImGui.GetIO().AddMouseWheelEvent(e.OffsetX, e.OffsetY);
		}

		private void OnFocusChanged(FocusedChangedEventArgs e)
		{
			ImGui.SetCurrentContext(Context);
			ImGui.GetIO().AddFocusEvent(e.IsFocused);
		}

		private static int MapMouseButton(MouseButton button)
		{
			switch (button)
			{
				case MouseButton.Left: return 0;
				case MouseButton.Right: return 1;
				case MouseButton.Middle: return 2;
				case MouseButton.Button4: return 3;
				case MouseButton.Button5: return 4;
				default: return -1;
			}
		}

		/// <summary>ImGui's key for a window key (ImGuiKey.None for keys ImGui does not know); the Input Manager listens with it.</summary>
		internal static ImGuiKey MapKey(Keys key)
		{
			if (key >= Keys.A && key <= Keys.Z)
			{
				return ImGuiKey.A + (key - Keys.A);
			}

			if (key >= Keys.D0 && key <= Keys.D9)
			{
				return ImGuiKey.Key0 + (key - Keys.D0);
			}

			if (key >= Keys.F1 && key <= Keys.F12)
			{
				return ImGuiKey.F1 + (key - Keys.F1);
			}

			if (key >= Keys.KeyPad0 && key <= Keys.KeyPad9)
			{
				return ImGuiKey.Keypad0 + (key - Keys.KeyPad0);
			}

			switch (key)
			{
				case Keys.Tab: return ImGuiKey.Tab;
				case Keys.Left: return ImGuiKey.LeftArrow;
				case Keys.Right: return ImGuiKey.RightArrow;
				case Keys.Up: return ImGuiKey.UpArrow;
				case Keys.Down: return ImGuiKey.DownArrow;
				case Keys.PageUp: return ImGuiKey.PageUp;
				case Keys.PageDown: return ImGuiKey.PageDown;
				case Keys.Home: return ImGuiKey.Home;
				case Keys.End: return ImGuiKey.End;
				case Keys.Insert: return ImGuiKey.Insert;
				case Keys.Delete: return ImGuiKey.Delete;
				case Keys.Backspace: return ImGuiKey.Backspace;
				case Keys.Space: return ImGuiKey.Space;
				case Keys.Enter: return ImGuiKey.Enter;
				case Keys.KeyPadEnter: return ImGuiKey.KeypadEnter;
				case Keys.Escape: return ImGuiKey.Escape;
				case Keys.LeftControl: return ImGuiKey.LeftCtrl;
				case Keys.RightControl: return ImGuiKey.RightCtrl;
				case Keys.LeftShift: return ImGuiKey.LeftShift;
				case Keys.RightShift: return ImGuiKey.RightShift;
				case Keys.LeftAlt: return ImGuiKey.LeftAlt;
				case Keys.RightAlt: return ImGuiKey.RightAlt;
				case Keys.LeftSuper: return ImGuiKey.LeftSuper;
				case Keys.RightSuper: return ImGuiKey.RightSuper;
				case Keys.Menu: return ImGuiKey.Menu;
				case Keys.Apostrophe: return ImGuiKey.Apostrophe;
				case Keys.Comma: return ImGuiKey.Comma;
				case Keys.Minus: return ImGuiKey.Minus;
				case Keys.Period: return ImGuiKey.Period;
				case Keys.Slash: return ImGuiKey.Slash;
				case Keys.Semicolon: return ImGuiKey.Semicolon;
				case Keys.Equal: return ImGuiKey.Equal;
				case Keys.LeftBracket: return ImGuiKey.LeftBracket;
				case Keys.Backslash: return ImGuiKey.Backslash;
				case Keys.RightBracket: return ImGuiKey.RightBracket;
				case Keys.GraveAccent: return ImGuiKey.GraveAccent;
				case Keys.CapsLock: return ImGuiKey.CapsLock;
				case Keys.ScrollLock: return ImGuiKey.ScrollLock;
				case Keys.NumLock: return ImGuiKey.NumLock;
				case Keys.PrintScreen: return ImGuiKey.PrintScreen;
				case Keys.Pause: return ImGuiKey.Pause;
				case Keys.KeyPadDecimal: return ImGuiKey.KeypadDecimal;
				case Keys.KeyPadDivide: return ImGuiKey.KeypadDivide;
				case Keys.KeyPadMultiply: return ImGuiKey.KeypadMultiply;
				case Keys.KeyPadSubtract: return ImGuiKey.KeypadSubtract;
				case Keys.KeyPadAdd: return ImGuiKey.KeypadAdd;
				case Keys.KeyPadEqual: return ImGuiKey.KeypadEqual;
				default: return ImGuiKey.None;
			}
		}

		#endregion
	}
}
