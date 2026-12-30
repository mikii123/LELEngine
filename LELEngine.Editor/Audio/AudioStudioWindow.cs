using System;
using LELEngine.Audio;
using LELEngine.Rendering;
using LELEngine.Graphics;
using LELEngine.Mathematics;
using LELEngine.Windowing;

namespace LELEngine.Editor.Audio
{
	/// <summary>
	///     The Audio Studio's own operating-system window (like the UI Builder's): a second GLFW window of the editor
	///     process with a GL context shared with the editor's and its own Dear ImGui context. The editor pumps it once
	///     per frame after its own window; events come from the shared GLFW poll.
	/// </summary>
	internal sealed class AudioStudioWindow : IDisposable
	{
		#region PublicFields

		public AudioStudio Studio { get; }

		/// <summary>The window's ImGui context (captures share its fonts and copy its layout).</summary>
		public ImGuiController Controller => imgui;
		public bool IsOpen => native != null && native.Exists && !closeRequested;

		/// <summary>Set by the test hooks: the next frame is written to this folder.</summary>
		public static string ScreenshotFolder;

		#endregion

		#region PrivateFields

		private readonly MainWindow owner;
		private NativeWindow native;
		private ImGuiController imgui;
		private bool closeRequested;
		private bool disposed;
		private readonly WindowPlacement placement;
		private readonly bool rememberPlacement;
		private bool boundsChanged = true;
		private bool insideEditor;
		private int inputFrames = 2;
		private float elapsed;

		#endregion

		#region Constructors

		public AudioStudioWindow(EditorApplication editor, MainWindow owner)
		{
			this.owner = owner;
			native = new NativeWindow(new NativeWindowSettings
			{
				ClientSize = new Vector2i(1500, 900),
				Title = "LELEngine Audio Studio",
				APIVersion = owner.APIVersion,
				Profile = ContextProfile.Core,
				Flags = ContextFlags.ForwardCompatible,
				SharedContext = owner.Context,
				StartFocused = Window.StartFocused,
				StartVisible = false
			});
			native.Closing += OnClosing;
			rememberPlacement = !editor.IsAutomated;
			placement = new WindowPlacement(native, "audio-studio-window.json");
			native.Move += OnMoved;
			native.Resize += OnResized;
			native.Refresh += Repaint;
			native.FocusedChanged += OnFocusChanged;
			native.MouseMove += OnMouseMove;
			native.MouseWheel += OnMouseWheel;
			native.MouseUp += OnMouseUp;
			native.MouseLeave += Repaint;
			owner.Move += OnOwnerMoved;
			owner.Resize += OnOwnerResized;
			placement.Restore(rememberPlacement);

			native.MakeCurrent();
			native.Context.SwapInterval = 0;
			string layout = UserSettings.WindowLayout(editor.Project, UserSettings.AudioStudioLayout);
			imgui = new ImGuiController(native, layout);
			imgui.ApplyStyle = () =>
			{
				EditorStyle.Apply();
				StudioUi.ApplyStyle();
			};
			imgui.ApplyStyle();
			// A saved layout from before a panel existed would leave that panel floating: rebuild the default then.
			Studio = new AudioStudio(editor, this, AudioStudio.LayoutIsCurrent(layout));
			owner.MakeEditorCurrent();
		}

		#endregion

		#region PublicMethods

		/// <summary>Runs one frame of the window (UI and present) and returns to the editor context.</summary>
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

			// A covered Studio must not switch contexts, build UI or present a second swap chain.
			// Its preview transport still advances at the editor's rate.
			elapsed += deltaTime;
			if (!ShouldDraw())
			{
				Studio.TickWithoutDrawing();
				return;
			}

			Vector2i size = native.ClientSize;
			if (size.X <= 0 || size.Y <= 0)
			{
				Studio.TickWithoutDrawing();
				return;
			}

			if (inputFrames > 0) inputFrames--;
			using var profile = FrameProfiler.Begin("Audio Studio");
			native.MakeCurrent();
			try
			{
				imgui.NewFrame(elapsed, size.X, size.Y);
				elapsed = 0f;
				Automation.WindowCapture.UIFrameDepth++;
				try
				{
					Studio.Draw();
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
				CommandList commands = Gfx.Commands;
				commands.BeginRenderPass(Gfx.Device.Backbuffer, null, LoadOperation.Clear, new ClearValue(0.11f, 0.11f, 0.12f, 1f));
				commands.SetViewport(0, 0, size.X, size.Y);
				imgui.RenderDrawData(size.X, size.Y);
				if (ScreenshotFolder != null)
				{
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
				if (native.WindowState == WindowState.Minimized) native.WindowState = WindowState.Normal;
				Repaint();
				native.Focus();
			}
		}

		/// <summary>Closes the window like its close button (unsaved changes ask first). Safe mid-frame.</summary>
		public void Close()
		{
			if (Studio.RequestClose())
			{
				closeRequested = true;
			}
			else Focus();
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
				Studio.Dispose();
				Automation.WindowCapture.Forget(native);
				imgui.Dispose();
			}

			owner.Move -= OnOwnerMoved;
			owner.Resize -= OnOwnerResized;
			if (native != null)
			{
				native.Closing -= OnClosing;
				native.Move -= OnMoved;
				native.Resize -= OnResized;
				native.Refresh -= Repaint;
				native.FocusedChanged -= OnFocusChanged;
				native.MouseMove -= OnMouseMove;
				native.MouseWheel -= OnMouseWheel;
				native.MouseUp -= OnMouseUp;
				native.MouseLeave -= Repaint;
			}

			native?.Dispose();
			native = null;
			owner.MakeEditorCurrent();
		}

		#endregion

		#region PrivateMethods

		private bool ShouldDraw()
		{
			if (native.WindowState == WindowState.Minimized) return false;
			// Hidden test windows still need their scripted frames, including injected drags.
			if (!rememberPlacement || ScreenshotFolder != null || Automation.WindowCapture.Active || Studio.NeedsUiFrame) return true;
			if (!native.IsVisible) return false;
			if (native.IsFocused || inputFrames > 0 || native.IsAnyMouseButtonDown) return true;

			// A focused editor on Windows is in front of this independent window. Only suppress
			// the entire frame on full containment. Desktop coordinates can be unavailable on Wayland.
			if (OperatingSystem.IsWindows() && owner.IsFocused && owner.IsVisible && CoveredByEditor()) return false;

			// On another monitor or partially exposed, keep the live meters and playhead moving.
			return elapsed >= (AudioSystem.ActiveInstances > 0 ? 1f / 30f : 1f / 5f);
		}

		private bool CoveredByEditor()
		{
			if (boundsChanged)
			{
				Vector2i outer = owner.ClientLocation;
				Vector2i inner = native.ClientLocation;
				Vector2i end = outer + owner.ClientSize;
				Vector2i corner = inner + native.ClientSize;
				insideEditor = inner.X >= outer.X && inner.Y >= outer.Y && corner.X <= end.X && corner.Y <= end.Y;
				boundsChanged = false;
			}

			return insideEditor;
		}

		// Also draw the following frame so ImGui can process a queued release or popup.
		private void Repaint() => inputFrames = 2;
		private void OnFocusChanged(FocusedChangedEventArgs e) => Repaint();
		private void OnMouseMove(MouseMoveEventArgs e) => Repaint();
		private void OnMouseWheel(MouseWheelEventArgs e) => Repaint();
		private void OnMouseUp(MouseButtonEventArgs e) => Repaint();
		private void OnOwnerMoved(WindowPositionEventArgs e) => boundsChanged = true;
		private void OnOwnerResized(ResizeEventArgs e) => boundsChanged = true;

		private void OnMoved(WindowPositionEventArgs e)
		{
			boundsChanged = true;
			Repaint();
			placement.Track();
		}

		private void OnResized(ResizeEventArgs e)
		{
			boundsChanged = true;
			Repaint();
			placement.Track();
		}

		private void OnClosing(System.ComponentModel.CancelEventArgs e)
		{
			if (!Studio.RequestClose())
			{
				e.Cancel = true;
				Focus();
				return;
			}

			closeRequested = true;
			if (rememberPlacement)
			{
				placement.Save();
			}
		}

		#endregion
	}

	internal sealed partial class AudioStudio
	{
		internal bool NeedsUiFrame => injectedInput.Count != 0 || openCloseConfirm || liveUpdatePending;

		internal void TickWithoutDrawing()
		{
			// In particular, retrigger looping previews as soon as the previous instance ends.
			if (preview != null || previewSnapshot != null) UpdatePreviewState();
		}
	}
}
