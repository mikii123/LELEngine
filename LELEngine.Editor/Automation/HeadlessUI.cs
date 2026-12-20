using System;
using System.Collections.Generic;
using Hexa.NET.ImGui;
using Hexa.NET.ImGuizmo;
using NVector2 = System.Numerics.Vector2;

namespace LELEngine.Editor.Automation
{
	/// <summary>
	///     The editor windows' code for automation in batch mode, which draws no UI. An element is invoked by its ImGui id
	///     (<see cref="UIAutomation" />), but what a click does is the code around the widget (<c>if (Button(...)) ...</c>),
	///     and that runs only while the window's code runs: so a UI command (elements, click, input, context, scroll) runs
	///     the windows' code for a few frames of an ImGui context of this class's own, right then. A frame is NewFrame, the
	///     windows' Draw and EndFrame: no draw data, nothing rendered, nothing shown, no input (no mouse, no keyboard: the
	///     elements are activated by id, wherever they are). Between commands nothing runs.
	///     <para>
	///         The context lasts (a combo opened by one command is open for the next) and shares only the editor's fonts and
	///         style: the editor's own context, its layout and its layout file are never touched. The windows float in it,
	///         each as wide as a capture of it (<see cref="IEditorPanel.DefaultCaptureSize" />) and very tall, so nothing in
	///         them is clipped (ImGui does not submit a clipped widget: a combo far down the inspector closed its popup the
	///         frame after it opened): every open docked window (the Scene and Game views only when a command names them),
	///         and any window a command named, open or not. Windows of their own OS window (UI Builder, Audio Studio) are
	///         not drawn here.
	///     </para>
	/// </summary>
	internal static unsafe class HeadlessUI
	{
		#region PrivateFields

		private static readonly HashSet<IEditorPanel> named = new HashSet<IEditorPanel>();

		// Windows as tall as ImGui lets them be, the display holding them: nothing is clipped (a clipped widget is not
		// submitted, and a combo that is not submits no popup: it closed the frame after it opened). Positions mean nothing
		// here: elements are invoked by id.
		private const float WindowHeight = 16384f;
		private static readonly NVector2 DisplaySize = new NVector2(4096f, WindowHeight);
		private static ImGuiContextPtr context;
		private static bool made;

		#endregion

		#region PublicMethods

		/// <summary>The context the windows' code runs in (0 before the first command).</summary>
		public static nint Context => made ? (nint)context.Handle : 0;

		/// <summary>The context as ImGui's pointer (null before the first command).</summary>
		public static ImGuiContextPtr ContextPtr => made ? context : default;

		/// <summary>
		///     Runs the windows' code for <paramref name="frames" /> frames now (between editor frames: from a command);
		///     <paramref name="panel" /> among the windows from now on, even when it is closed.
		/// </summary>
		public static void Draw(EditorApplication editor, int frames, IEditorPanel panel = null)
		{
			if (editor == null || editor.HasUI)
			{
				return;
			}

			if (WindowCapture.UIFrameDepth > 0 || WindowCapture.Active)
			{
				throw new InvalidOperationException("The windows' code runs between frames (a command), not while a frame or a capture is built.");
			}

			if (panel != null && !panel.IsWholeContext && panel.ImGuiName != null)
			{
				named.Add(panel);
			}

			ImGuiController owner = editor.Window?.Controller ?? throw new InvalidOperationException("The editor has no window.");
			ImGuiContextPtr previous = ImGui.GetCurrentContext();
			Ensure(owner);
			try
			{
				for (int i = 0; i < Math.Max(1, frames); i++)
				{
					Frame(editor, owner);
				}
			}
			finally
			{
				ImGui.SetCurrentContext(previous);
				ImGuizmo.SetImGuiContext(previous);
			}
		}

		/// <summary>Closes the popups open in the context (a combo left open by a failed choice).</summary>
		public static void ClosePopups()
		{
			if (!made)
			{
				return;
			}

			ImGuiContextPtr previous = ImGui.GetCurrentContext();
			ImGui.SetCurrentContext(context);
			ImGuiP.ClosePopupToLevel(0, false);
			ImGui.SetCurrentContext(previous);
		}

		/// <summary>
		///     The editor scripts unload: their windows leave the windows commands named (a named window stays among those
		///     whose code runs, open or not, and a script's window is an object of the scripts being unloaded). A command
		///     that names one again after the reload names the new scripts' window.
		/// </summary>
		public static void ForgetScriptWindows()
		{
			named.RemoveWhere(panel => panel is ScriptWindowPanel);
		}

		/// <summary>The editor is closing: the context goes.</summary>
		public static void Shutdown()
		{
			if (!made)
			{
				return;
			}

			ImGuiContextPtr previous = ImGui.GetCurrentContext();
			bool wasCurrent = previous.Handle == context.Handle;
			ImGui.SetCurrentContext(context);
			EditorFonts.Forget((nint)context.Handle);
			ImGui.DestroyContext(context);
			if (!wasCurrent)
			{
				ImGui.SetCurrentContext(previous);
			}

			made = false;
			named.Clear();
		}

		#endregion

		#region PrivateMethods

		// The context, made once: the owner's fonts (its atlas made ready first) and style, no settings file.
		private static void Ensure(ImGuiController owner)
		{
			if (made)
			{
				return;
			}

			owner.EnsureAtlasReady();
			ImGuiContextPtr ownerContext = owner.Context;
			context = ImGui.CreateContext(ownerContext.IO.Fonts);
			ImGui.SetCurrentContext(context);
			ImGuizmo.SetImGuiContext(context);
			ImGuiIOPtr io = ImGui.GetIO();
			var ownerIo = new ImGuiIOPtr(&ownerContext.Handle->IO);
			io.IniFilename = null;
			// Laid out off screen: no window of the system of its own (the owner's viewports).
			io.ConfigFlags = ownerIo.ConfigFlags & ~ImGuiConfigFlags.ViewportsEnable;
			io.BackendFlags = ownerIo.BackendFlags & ~(ImGuiBackendFlags.PlatformHasViewports | ImGuiBackendFlags.RendererHasViewports);
			io.FontDefault = ownerIo.FontDefault;
			context.Style = ownerContext.Style;
			EditorFonts.Share((nint)ownerContext.Handle, (nint)context.Handle);
			made = true;
		}

		// One frame: the windows' code between NewFrame and EndFrame, each window floating at the corner with its capture size.
		private static void Frame(EditorApplication editor, ImGuiController owner)
		{
			ImGui.SetCurrentContext(context);
			ImGuizmo.SetImGuiContext(context);
			ImGuiIOPtr io = ImGui.GetIO();
			io.DisplaySize = DisplaySize;
			io.DisplayFramebufferScale = new NVector2(1f, 1f);
			io.DeltaTime = 1f / 60f;
			ImGui.NewFrame();
			ImGuizmo.BeginFrame();
			TestAnchors.NextFrame();
			EditorMenu.NewFrame();
			WindowCapture.UIFrameDepth++;
			try
			{
				foreach (IEditorPanel panel in editor.GetPanels())
				{
					if (panel == null || panel.IsWholeContext || panel.ImGuiName == null || panel.Owner != owner)
					{
						continue;
					}

					bool asked = named.Contains(panel);
					bool view = ReferenceEquals(panel, editor.SceneView) || ReferenceEquals(panel, editor.GameView);
					if (!asked && (view || !panel.PanelOpen))
					{
						continue;
					}

					bool wasOpen = panel.PanelOpen;
					panel.PanelOpen = true;
					try
					{
						ImGui.SetNextWindowPos(NVector2.Zero, ImGuiCond.Always);
						ImGui.SetNextWindowSize(new NVector2(panel.DefaultCaptureSize.X, WindowHeight), ImGuiCond.Always);
						panel.Draw();
					}
					catch (Exception e)
					{
						Debug.LogException(e);
					}
					finally
					{
						if (!wasOpen)
						{
							panel.PanelOpen = false;
						}
					}
				}
			}
			finally
			{
				WindowCapture.UIFrameDepth--;
				ImGui.EndFrame();
			}
		}

		#endregion
	}
}
