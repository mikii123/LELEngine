using System;
using System.IO;
using LELEngine.Rendering;
using LELEngine.Graphics;
using LELEngine.Mathematics;
using LELEngine.Windowing;

namespace LELEngine.Editor.UIBuilder
{
	/// <summary>
	///     The UI Builder's own operating-system window: a second GLFW window of the editor process with a GL context
	///     shared with the editor's (textures and buffers in common) and its own Dear ImGui context. The editor pumps
	///     it once per frame after its own window; events come from the shared GLFW poll.
	/// </summary>
	internal sealed class BuilderWindow : IDisposable
	{
		#region PublicFields

		public UIBuilder Builder { get; }
		public bool IsOpen => native != null && native.Exists && !closeRequested;

		/// <summary>The window's ImGui context (captures share its fonts and copy its layout).</summary>
		public ImGuiController Controller => imgui;

		/// <summary>Set by the test hooks: the next builder frame is written to this folder.</summary>
		public static string ScreenshotFolder;

		#endregion

		#region PrivateFields

		private readonly MainWindow owner;
		private NativeWindow native;
		private ImGuiController imgui;
		private bool closeRequested;
		private bool disposed;

		/// <summary>Where the window is, kept between runs (not for automated runs).</summary>
		private readonly WindowPlacement placement;
		private readonly bool rememberPlacement;

		#endregion

		#region Constructors

		public BuilderWindow(EditorApplication editor, MainWindow owner)
		{
			this.owner = owner;
			native = new NativeWindow(new NativeWindowSettings
			{
				ClientSize = new Vector2i(1440, 860),
				Title = "LELEngine UI Builder",
				APIVersion = owner.APIVersion,
				Profile = ContextProfile.Core,
				Flags = ContextFlags.ForwardCompatible,
				SharedContext = owner.Context,
				StartFocused = Window.StartFocused,
				// Shown once it is where it was last time.
				StartVisible = false
			});
			native.Closing += OnClosing;
			rememberPlacement = !editor.IsAutomated;
			placement = new WindowPlacement(native, "builder-window.json");
			native.Move += OnMoved;
			native.Resize += OnResized;
			placement.Restore(rememberPlacement);

			native.MakeCurrent();
			// The editor's window swaps with vsync; a second vsync wait per frame would halve the frame rate.
			native.Context.SwapInterval = 0;
			string layout = UserSettings.WindowLayout(editor.Project, UserSettings.UIBuilderLayout);
			imgui = new ImGuiController(native, layout);
			EditorStyle.Apply();
			Builder = new UIBuilder(editor, this);
			owner.MakeEditorCurrent();
		}

		#endregion

		#region PublicMethods

		/// <summary>Runs one frame of the builder window (UI, preview render, present) and returns to the editor context.</summary>
		public void Frame(float deltaTime)
		{
			if (!IsOpen)
			{
				return;
			}

			if (rememberPlacement)
			{
				placement.Update();
			}

			native.MakeCurrent();
			try
			{
				Vector2i size = native.ClientSize;
				if (size.X <= 0 || size.Y <= 0 || native.WindowState == WindowState.Minimized)
				{
					return;
				}

				imgui.NewFrame(deltaTime, size.X, size.Y);
				Automation.WindowCapture.UIFrameDepth++;
				try
				{
					Builder.Draw();
				}
				catch (Exception e)
				{
					Debug.LogException(e);
				}
				finally
				{
					Automation.WindowCapture.UIFrameDepth--;
				}

				imgui.EndFrame();
				Builder.RenderPreview();

				CommandList commands = Gfx.Commands;
				commands.BeginRenderPass(Gfx.Device.Backbuffer, null, LoadOperation.Clear, new ClearValue(0.11f, 0.11f, 0.12f, 1f));
				commands.SetViewport(0, 0, size.X, size.Y);
				imgui.RenderDrawData(size.X, size.Y);
				if (ScreenshotFolder != null)
				{
					// Testing aid: one frame of this window as a BMP.
					var dumper = new FrameDumper();
					dumper.Start(ScreenshotFolder, 1);
					dumper.Capture(Gfx.Device.Backbuffer, size.X, size.Y);
					ScreenshotFolder = null;
				}

				native.Context.SwapBuffers();
			}
			finally
			{
				owner.MakeEditorCurrent();
			}
		}

		public void Focus()
		{
			// A window that is not shown (hidden=1) takes no keyboard focus.
			if (native != null && native.IsVisible)
			{
				native.Focus();
			}
		}

		/// <summary>
		///     Closes the window like its close button (unsaved changes ask first). Safe mid-frame: the window is disposed
		///     by the editor after the frame, never while its ImGui context is drawing.
		/// </summary>
		public void Close()
		{
			if (Builder.RequestClose())
			{
				closeRequested = true;
			}
		}

		public void Dispose()
		{
			if (disposed)
			{
				return;
			}

			disposed = true;
			if (native != null && native.Exists)
			{
				if (rememberPlacement)
				{
					placement.Save();
				}

				native.MakeCurrent();
				Builder.Dispose();
				Automation.WindowCapture.Forget(native);
				imgui.Dispose();
			}

			native?.Closing -= OnClosing;
			if (native != null)
			{
				native.Move -= OnMoved;
				native.Resize -= OnResized;
			}
			native?.Dispose();
			native = null;
			owner.MakeEditorCurrent();
		}

		#endregion

		#region PrivateMethods

		private void OnMoved(WindowPositionEventArgs e)
		{
			placement.Track();
		}

		private void OnResized(ResizeEventArgs e)
		{
			placement.Track();
		}

		private void OnClosing(System.ComponentModel.CancelEventArgs e)
		{
			if (!Builder.RequestClose())
			{
				e.Cancel = true;
				return;
			}

			closeRequested = true;
			// Now, while the window still exists (its close button may destroy it before the editor disposes this).
			if (rememberPlacement)
			{
				placement.Save();
			}
		}

		#endregion
	}
}
