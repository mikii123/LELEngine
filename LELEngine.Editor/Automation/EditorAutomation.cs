using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Hexa.NET.ImGui;
using LELEngine.Editor.Automation;
using NVector2 = System.Numerics.Vector2;

namespace LELEngine.Editor
{
	/// <summary>
	///     Driving the editor from code: its windows (list, open, close, focus, <see cref="GetScreenshot" />), their named
	///     items (<see cref="GetAnchors" />), mouse and keyboard input, menus, the scene and selection, play mode, undo, the
	///     console, and waiting for frames or for the editor to settle.
	///     <para>
	///         Everything runs on the main thread between two editor frames. Methods returning a Task run over several frames
	///         (input sequences, waits): start automation code with <see cref="Run" /> (or from -executeMethod / an automation
	///         command, which do it), so its awaits continue between frames too. The same operations are commands of the
	///         editor's automation server (<see cref="AutomationCommands" />), which LELEngine.Editor.Console -command sends.
	///     </para>
	///     <para>
	///         Batch mode has no UI: nothing is drawn but the windows captured on request; mouse and keyboard input need the
	///         editor's window (the other operations work in both).
	///     </para>
	///     <para>
	///         Files and objects (<c>EditorAutomation.Assets.cs</c>): asset files made, copied, moved, found and traced to
	///         what uses them; list elements inserted, removed and moved; objects deleted, copied, (de)activated, made from
	///         and saved as prefabs.
	///     </para>
	/// </summary>
	public static partial class EditorAutomation
	{
		#region PrivateFields

		private static EditorApplication editor;
		private static readonly AutomationContext context = new AutomationContext();
		private static readonly List<(int frame, TaskCompletionSource tcs)> frameWaiters = new List<(int, TaskCompletionSource)>();
		private static int frame;
		private static AutomationServer server;
		private static string pendingMethod;

		// Editor ticks since the project's load ended; commands start after SettleFrames of them (see Pump).
		private static int framesSinceLoad;
		private const int SettleFrames = 8;
		private static string[] pendingMethodArgs;

		// Commands on their way: received by the server and not answered yet; when the count last left zero; how many of
		// them asked for frames at the clock's pace; and the signal that one came (see CommandHurries, WaitForCommand).
		private static int commandsInFlight;
		private static long inFlightSince;
		private static int pacedWaits;
		private static readonly System.Threading.AutoResetEvent commandArrived = new System.Threading.AutoResetEvent(false);

		#endregion

		#region PublicFields

		/// <summary>An editor is running with a project open.</summary>
		public static bool IsRunning => editor?.Project != null;

		/// <summary>The editor draws its UI (false in batch mode: windows are drawn only when captured).</summary>
		public static bool HasUI => editor != null && editor.HasUI;

		/// <summary>Ticks of the editor since automation started (one per editor frame; one per batch-mode tick).</summary>
		public static int Frame => frame;

		public static string ProjectPath => Editor.Project?.RootPath;

		/// <summary>The open scene's asset path (null for an unsaved scene).</summary>
		public static string ScenePath => Editor.Scene?.Path;

		/// <summary>The prefab open in prefab mode (the innermost stage), or null.</summary>
		public static string PrefabPath => Editor.Stage?.AssetPath;

		public static bool IsPlaying => Editor.IsPlaying;
		public static bool IsPaused => Editor.PlayState == PlayState.Paused;

		/// <summary><see cref="Play" /> was called while the scripts compiled: play mode starts after their build, if it has no errors.</summary>
		public static bool IsWaitingToPlay => Editor.IsWaitingToPlay;

		/// <summary>The scene has unsaved changes.</summary>
		public static bool IsSceneDirty => Editor.SceneDirty;

		/// <summary>Scripts are building, assets refreshing or a scene loading (see <see cref="WaitForIdle" />).</summary>
		public static bool IsBusy => Editor.IsBusy;

		/// <summary>The last script build failed (the previous scripts stay loaded; no play mode, no game build until one succeeds).</summary>
		public static bool HasScriptErrors => Editor.Scripts?.HasErrors ?? false;

		/// <summary>The name of the automation server's pipe (null when it is not listening).</summary>
		public static string ServerName => server?.PipeName;

		internal static EditorApplication Editor => editor ?? throw new InvalidOperationException("The editor is not running.");

		/// <summary>
		///     A command is on its way through an editor that has nothing else to do: the frames it waits for need not wait
		///     for the clock (the batch editor's ticks: <c>BatchEditor</c>). Not in play mode (the game runs at the clock's
		///     pace), not while the editor is busy (a build, an import: ticking faster would only spin), and not for a command
		///     that asked for frames as time (<see cref="PacedFrames" />).
		/// </summary>
		internal static bool CommandHurries
		{
			get
			{
				EditorApplication running = editor;
				return System.Threading.Volatile.Read(ref commandsInFlight) > 0 && System.Threading.Volatile.Read(ref pacedWaits) == 0 && running != null && !running.IsPlaying && !running.IsBusy;
			}
		}

		/// <summary>A command waits for frames meant as time (<see cref="PacedFrames" />).</summary>
		internal static bool PacedWaiting => System.Threading.Volatile.Read(ref pacedWaits) > 0;

		/// <summary>Seconds the commands on their way have been so (0 with none).</summary>
		internal static double CommandSeconds => System.Threading.Volatile.Read(ref commandsInFlight) > 0
			? System.Diagnostics.Stopwatch.GetElapsedTime(System.Threading.Volatile.Read(ref inFlightSince)).TotalSeconds
			: 0;

		#endregion

		#region PublicMethods

		// ---------------------------------------------------------------- running

		/// <summary>
		///     Runs automation code on the main thread between two editor frames; its awaits continue there. The task ends
		///     when the code does (with its exception, if any).
		/// </summary>
		public static Task Run(Func<Task> script)
		{
			var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			context.Post(async _ =>
			{
				try
				{
					await script();
					done.SetResult();
				}
				catch (Exception e)
				{
					done.SetException(e);
				}
			}, null);
			return done.Task;
		}

		/// <summary>As <see cref="Run(Func{Task})" />, with a result.</summary>
		public static Task<T> Run<T>(Func<Task<T>> script)
		{
			var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
			context.Post(async _ =>
			{
				try
				{
					done.SetResult(await script());
				}
				catch (Exception e)
				{
					done.SetException(e);
				}
			}, null);
			return done.Task;
		}

		/// <summary>Completes after <paramref name="frames" /> editor frames (UI drawn, views rendered in between).</summary>
		public static Task NextFrame(int frames = 1)
		{
			var tcs = new TaskCompletionSource();
			frameWaiters.Add((frame + Math.Max(1, frames), tcs));
			return tcs.Task;
		}

		/// <summary>
		///     As <see cref="NextFrame" />, the frames meant as time: a batch editor ticks them at its clock's pace (60 a
		///     second) even while a command waits for them (the <c>wait &lt;frames&gt;</c> command: "wait 60" is a second).
		/// </summary>
		public static async Task PacedFrames(int frames)
		{
			System.Threading.Interlocked.Increment(ref pacedWaits);
			try
			{
				await NextFrame(frames);
			}
			finally
			{
				System.Threading.Interlocked.Decrement(ref pacedWaits);
			}
		}

		/// <summary>The server received a command (any thread): it is on its way until <see cref="CommandAnswered" />.</summary>
		internal static void CommandArrived()
		{
			if (System.Threading.Interlocked.Increment(ref commandsInFlight) == 1)
			{
				System.Threading.Volatile.Write(ref inFlightSince, System.Diagnostics.Stopwatch.GetTimestamp());
			}

			commandArrived.Set();
		}

		/// <summary>The command's answer is made (or its client went away).</summary>
		internal static void CommandAnswered()
		{
			System.Threading.Interlocked.Decrement(ref commandsInFlight);
		}

		/// <summary>Waits until a command comes, at most <paramref name="atMost" />: an idle batch editor's rest between two ticks.</summary>
		internal static void WaitForCommand(TimeSpan atMost)
		{
			commandArrived.WaitOne(atMost);
		}

		/// <summary>Waits frame by frame until <paramref name="condition" /> holds; false after the timeout.</summary>
		public static async Task<bool> WaitUntil(Func<bool> condition, double timeoutSeconds = 60)
		{
			DateTime end = DateTime.UtcNow.AddSeconds(timeoutSeconds);
			while (!condition())
			{
				if (DateTime.UtcNow > end)
				{
					return false;
				}

				await NextFrame();
			}

			return true;
		}

		/// <summary>Waits until scripts are built, assets refreshed and loads done (and a few frames for the UI to show it); false after the timeout.</summary>
		public static async Task<bool> WaitForIdle(double timeoutSeconds = 120)
		{
			// The file watchers report a change with a delay: give them a moment before trusting "idle" (a moment of time:
			// three ticks by the clock, not three a hurried command runs through in a millisecond).
			await PacedFrames(3);
			bool idle = await WaitUntil(() => !Editor.IsBusy, timeoutSeconds);
			await NextFrame(2);
			return idle && !Editor.IsBusy;
		}

		// ---------------------------------------------------------------- windows

		/// <summary>Every window of the editor: "Editor" (the main window), the panels, the scripts' windows, UI Builder, Audio Studio.</summary>
		public static IReadOnlyList<EditorWindowInfo> GetWindows()
		{
			return Editor.GetPanels().Select(Describe).ToList();
		}

		/// <summary>A window by name (case-insensitive; a script window also by its class name), or null.</summary>
		public static EditorWindowInfo? GetWindow(string name)
		{
			IEditorPanel panel = FindPanel(name);
			return panel != null ? Describe(panel) : null;
		}

		/// <summary>Opens (and brings to the front) a window: a panel, "UI Builder", "Audio Studio", or a script window by its class name.</summary>
		public static void OpenWindow(string name)
		{
			IEditorPanel panel = FindPanel(name);
			if (panel != null)
			{
				panel.Focus();
				return;
			}

			if (Editor.Extensions.OpenWindowOfType(name) == null)
			{
				throw new ArgumentException(UnknownWindow(name));
			}
		}

		public static void CloseWindow(string name)
		{
			IEditorPanel panel = RequirePanel(name);
			if (panel.IsWholeContext && panel is MainWindowPanel)
			{
				throw new InvalidOperationException("The editor's main window is not closed through automation.");
			}

			panel.PanelOpen = false;
		}

		public static void FocusWindow(string name)
		{
			RequirePanel(name).Focus();
		}

		/// <summary>
		///     An image of a window: <paramref name="width" /> x <paramref name="height" /> pixels (0: its size on screen, or a
		///     default when it is not shown). Only that window is in the image, never another one over it. At its size on screen
		///     it is drawn as the editor's last frame drew it (with the menus and popups it opened); at any other size, with
		///     <paramref name="layout" />, or in batch mode, it is laid out again off screen at that size, as it is now (open
		///     headers, scroll), without input. A view (Scene, Game) renders <paramref name="viewFrames" /> frames for a size it
		///     does not show.
		/// </summary>
		public static EditorScreenshot GetScreenshot(string window, int width = 0, int height = 0, bool layout = false, int viewFrames = WindowCapture.DefaultViewFrames)
		{
			return WindowCapture.Capture(RequirePanel(window), width, height, new CaptureOptions { Layout = layout, ViewFrames = viewFrames });
		}

		/// <summary>
		///     The UI elements a window drew in the last frames ("button:Add Component", "checkbox:Always Refresh", "tree:Cube",
		///     "hierarchy:Cube", "menu:Duplicate", ...), with their rectangles relative to its top-left corner (the main window:
		///     every element). Invoke them by name: <see cref="Click" />, <see cref="DoubleClick" />, <see cref="OpenContextMenu" />,
		///     <see cref="Input" />. Without UI (batch mode): the elements of a capture at the window's default size.
		/// </summary>
		public static IReadOnlyList<UIAnchor> GetElements(string window)
		{
			IEditorPanel panel = RequirePanel(window);
			if (!HasUI && !panel.IsWholeContext)
			{
				// Batch mode: the window's code runs (HeadlessUI); its elements as clicks and inputs will find them.
				HeadlessUI.Draw(Editor, 2, panel);
				ImGuiWindowPtr drawn = WindowCapture.FindWindow(HeadlessUI.ContextPtr, panel.ImGuiName);
				return drawn.IsNull ? new List<UIAnchor>() : TestAnchors.GetAnchors(drawn.ID, drawn.Pos);
			}

			if (!HasUI || !WindowCapture.TryGetScreenRect(panel, Editor, out NVector2 min, out _))
			{
				return GetScreenshot(window, 0, 0, true).Anchors;
			}

			uint? id = panel.IsWholeContext ? null : WindowCapture.FindWindow(panel.Owner.Context, panel.ImGuiName).ID;
			return TestAnchors.GetAnchors(id, min);
		}

		// ---------------------------------------------------------------- UI elements (need the editor's window)

		/// <summary>
		///     Clicks a UI element (<see cref="GetElements" />): its action runs as if clicked (a button presses, a row is
		///     selected, a checkbox toggles, a menu item runs, a tab is chosen, a text field starts editing), without the mouse,
		///     whatever covers it; a window behind another tab is brought forward first. <paramref name="window" />: the window
		///     whose element is meant, when several windows have one of that name.
		/// </summary>
		/// <param name="ctrl">The click holds Ctrl (a hierarchy row joins the selection or leaves it).</param>
		/// <param name="shift">The click holds Shift (the hierarchy rows from the one clicked before to this one).</param>
		public static Task Click(string element, string window = null, bool ctrl = false, bool shift = false)
		{
			return Run(() => InvokeElement(element, window, UIAutomation.Action.Click, ctrl, shift));
		}

		/// <summary>Double-clicks a UI element (rows that open on a double click: project files, console messages, object fields).</summary>
		public static Task DoubleClick(string element, string window = null)
		{
			return Run(() => InvokeElement(element, window, UIAutomation.Action.DoubleClick));
		}

		/// <summary>Opens a UI element's context menu (its right-click menu); its items are then elements too ("menu:Duplicate").</summary>
		public static Task OpenContextMenu(string element, string window = null)
		{
			return Run(() => InvokeElement(element, window, UIAutomation.Action.ContextMenu));
		}

		/// <summary>
		///     Sets a value field's value (its element: a text, number, vector, color field or checkbox, an enum or other
		///     combo), as an edit of it that ended: the code drawing it applies it as a typed value (with undo in the
		///     inspector). <paramref name="text" />: "12.5", "1, 2, 3" (vectors), "#FF8800" or "1, 0.5, 0" (colors), "true",
		///     a combo's option ("Fast"). Elements are named as the inspector shows them: "Speed", "Mover/Speed",
		///     "input:Mover/Speed".
		/// </summary>
		public static Task Input(string element, string text, string window = null)
		{
			return Run(async () =>
			{
				TestAnchors.Match target = await ResolveElement(element, window);
				string kind = TestAnchors.KindOf(target.Name);
				if (kind == "combo")
				{
					await InvokeResolved(target, UIAutomation.Action.Click);
					await ChooseOption(target, text);
					return;
				}

				if (kind != "input" && kind != "color" && kind != "checkbox")
				{
					throw new ArgumentException($"'{target.Name}' is not a value field (click it instead).");
				}

				Task<bool> request = UIAutomation.Invoke(ContextOfWindow(target.Window), target.Window, target.Entry.Item, target.Name, UIAutomation.Action.SetValue, 0, text);
				HeadlessUI.Draw(Editor, 2);
				if (!await request)
				{
					throw new InvalidOperationException(UIAutomation.LastError ?? $"'{target.Name}' was not drawn in the next frames.");
				}

				await NextFrame(2);
				HeadlessUI.Draw(Editor, 1);
			});
		}

		/// <summary>
		///     Scrolls a window by <paramref name="pixels" /> (positive: down), or to its top / bottom
		///     (<see cref="float.NegativeInfinity" /> / <see cref="float.PositiveInfinity" />): the part of it that scrolls (its
		///     own content, or the child area with the most to scroll, as the hierarchy's list).
		/// </summary>
		public static Task Scroll(string window, float pixels)
		{
			return Run(async () =>
			{
				IEditorPanel panel = RequirePanel(window);
				if (!HasUI && !panel.IsWholeContext)
				{
					// Batch mode: the window in the context its code runs in (HeadlessUI), scrolled there.
					HeadlessUI.Draw(Editor, 2, panel);
					WindowCapture.ScrollWindow(HeadlessUI.ContextPtr, panel.ImGuiName, pixels);
					HeadlessUI.Draw(Editor, 2, panel);
					return;
				}

				RequireUI();
				if (panel.IsWholeContext || !WindowCapture.TryGetScreenRect(panel, Editor, out _, out _))
				{
					throw new InvalidOperationException($"{panel.PanelName} is not a window on screen (open or focus it first).");
				}

				WindowCapture.ScrollWindow(panel.Owner.Context, panel.ImGuiName, pixels);
				await NextFrame(2);
			});
		}

		/// <summary>
		///     Where <see cref="Key" /> and <see cref="TypeText" /> send input: the game in play mode, the editor in edit mode or
		///     when a <paramref name="window" /> is named or <paramref name="editor" /> asks for it.
		/// </summary>
		public static bool InputGoesToGame(string window = null, bool editor = false)
		{
			return window == null && !editor && Editor.IsPlaying;
		}

		/// <summary>
		///     Presses keys: "Enter", "F2", "Ctrl+S", "Q", "Space", "1" (ImGui key names; Ctrl / Shift / Alt / Super
		///     modifiers), held <paramref name="holdSeconds" /> (at least a frame). In play mode the game gets them (its
		///     keyboard, as with the game view focused; batch mode too), otherwise (<see cref="InputGoesToGame" />) the
		///     focused editor window: <paramref name="window" /> names the OS window's editor window (null: the main one).
		/// </summary>
		public static Task Key(string keys, string window = null, double holdSeconds = 0, bool editor = false)
		{
			return Run(async () =>
			{
				if (InputGoesToGame(window, editor))
				{
					await GameKeyboard.Press(Editor.GameInput, keys, holdSeconds);
				}
				else
				{
					await EditorInput.Keys(InputOwner(window), keys, holdSeconds);
				}
			});
		}

		/// <summary>Types text: in play mode into the game UI's focused text field, else into the editor's active one.</summary>
		public static Task TypeText(string text, string window = null, bool editor = false)
		{
			return Run(async () =>
			{
				if (InputGoesToGame(window, editor))
				{
					await GameKeyboard.Text(text);
				}
				else
				{
					await EditorInput.Text(InputOwner(window), text);
				}
			});
		}

		// ---------------------------------------------------------------- actions

		/// <summary>
		///     Every editor action by the path of its menu item ("File/Save", "GameObject/Cube", "Assets/Force Reserialize All
		///     Assets"), the editor scripts' [MenuItem]s too.
		/// </summary>
		public static IReadOnlyList<MenuItemInfo> GetActions()
		{
			return Editor.ListActions().Select(e => new MenuItemInfo(e.path, e.enabled, e.ticked, e.shortcut)).ToList();
		}

		/// <summary>
		///     Runs the action itself (not its menu, no window, nothing asked); false when there is none. An action that cannot run
		///     now, or not without the user's word, throws <see cref="InvalidOperationException" /> with the reason.
		/// </summary>
		public static bool RunAction(string path)
		{
			return Editor.RunAction(path);
		}

		/// <summary>
		///     Assets > Force Reserialize All Assets, the action: runs it (nothing asked) and completes when it has ended, with its
		///     summary line.
		/// </summary>
		public static async Task<string> ReserializeAllAssets()
		{
			Editor.ForceReserializeAllAssets();
			await WaitUntil(() => !Editor.IsReserializing, 3600);
			return Editor.LastReserializeReport;
		}

		// ---------------------------------------------------------------- scene, selection, objects

		/// <summary>Opens a scene; unsaved changes (the scene, prefab stages) as <paramref name="unsaved" /> says (refused: an exception naming them).</summary>
		public static void OpenScene(string assetPath, UnsavedChanges unsaved = UnsavedChanges.Refuse)
		{
			Editor.OpenSceneAction(assetPath, unsaved);
		}

		/// <summary>A new scene; unsaved changes as <paramref name="unsaved" /> says.</summary>
		public static void NewScene(UnsavedChanges unsaved = UnsavedChanges.Refuse)
		{
			Editor.NewSceneAction(unsaved);
		}

		/// <summary>Saves the scene (prefab mode: the prefab), to <paramref name="assetPath" /> when given (a scene without a file needs one).</summary>
		public static void SaveScene(string assetPath = null)
		{
			Editor.SaveSceneAction(assetPath);
		}

		/// <summary>
		///     A GameObject of the open scene: "Parent/Child" (a path from a root), a name when it is unique, or "#id" (its
		///     object id); null when there is none.
		/// </summary>
		public static GameObject FindObject(string path)
		{
			Scene scene = Editor.Scene ?? throw new InvalidOperationException("No scene is open.");
			if (path.StartsWith("#", StringComparison.Ordinal) && ulong.TryParse(path.Substring(1), out ulong id))
			{
				return scene.GameObjects.FirstOrDefault(go => go.Id == id && !go.IsDestroyed);
			}

			string[] parts = path.Split('/');
			if (parts.Length > 1)
			{
				GameObject current = scene.GetRootGameObjects().FirstOrDefault(go => go.Name == parts[0] && !go.IsDestroyed);
				for (int i = 1; i < parts.Length && current != null; i++)
				{
					current = current.transform.Children.Select(t => t.gameObject).FirstOrDefault(go => go.Name == parts[i] && !go.IsDestroyed);
				}

				return current;
			}

			List<GameObject> named = scene.GameObjects.Where(go => go.Name == path && !go.IsDestroyed).ToList();
			if (named.Count > 1)
			{
				throw new ArgumentException($"{named.Count} objects are named '{path}': give the path from a root (Parent/Child) or #id.");
			}

			return named.FirstOrDefault();
		}

		/// <summary>Selects a GameObject (path as in <see cref="FindObject" />; null or "none" clears the selection).</summary>
		public static void Select(string path)
		{
			Select(path, false);
		}

		/// <summary>
		///     Selects a GameObject; with <paramref name="add" /> it joins the objects already selected (and becomes the active
		///     one) instead of replacing them.
		/// </summary>
		public static void Select(string path, bool add)
		{
			if (string.IsNullOrEmpty(path) || string.Equals(path, "none", StringComparison.OrdinalIgnoreCase))
			{
				Editor.ClearSelection();
				return;
			}

			GameObject go = RequireObject(path);
			if (!add)
			{
				Editor.Select(go);
				return;
			}

			var objects = new List<GameObject>(Editor.SelectedObjects);
			objects.Remove(go);
			objects.Add(go);
			Editor.SelectObjects(objects, go);
		}

		/// <summary>Selects several GameObjects and no others (paths as in <see cref="FindObject" />); the last is the active one.</summary>
		public static void SelectObjects(params string[] paths)
		{
			var objects = new List<GameObject>();
			foreach (string path in paths ?? Array.Empty<string>())
			{
				objects.Add(RequireObject(path));
			}

			Editor.SelectObjects(objects);
		}

		/// <summary>The selected GameObjects (the active one, what the inspector shows, is the last).</summary>
		public static IReadOnlyList<GameObject> GetSelection()
		{
			var objects = new List<GameObject>(Editor.SelectedObjects);
			GameObject active = Editor.Selected;
			if (active != null && objects.Remove(active))
			{
				objects.Add(active);
			}

			return objects;
		}

		/// <summary>Selects a project file (the inspector shows it): "Materials/Ground.material".</summary>
		public static void SelectAsset(string assetPath)
		{
			Editor.SelectAsset(assetPath);
		}

		/// <summary>
		///     Selects a project file; with <paramref name="add" /> it joins the files already selected (and becomes the
		///     active one) instead of replacing them.
		/// </summary>
		public static void SelectAsset(string assetPath, bool add)
		{
			if (!add)
			{
				Editor.SelectAsset(assetPath);
				return;
			}

			var paths = new List<string>(Editor.SelectedAssets);
			paths.RemoveAll(path => string.Equals(path, assetPath, StringComparison.OrdinalIgnoreCase));
			paths.Add(assetPath);
			Editor.SelectAssets(paths, assetPath);
		}

		/// <summary>
		///     Deletes a project file (with its meta file) or folder, as the project panel's Delete does without its question:
		///     to the Recycle Bin on Windows. Throws with the reason when it is not deleted (play mode, the open scene, a prefab
		///     open for editing, a missing path).
		/// </summary>
		public static void DeleteAsset(string assetPath)
		{
			List<string> errors = Editor.DeleteAssets(new[] { assetPath });
			if (errors.Count > 0)
			{
				throw new InvalidOperationException(string.Join("\n", errors));
			}
		}

		/// <summary>
		///     The open scene's objects as an indented tree: name, components, inactive marks, ids; in play mode the other
		///     loaded scenes' after it, each under its name (as the Hierarchy shows them: the DontDestroyOnLoad scene).
		/// </summary>
		public static string DescribeHierarchy()
		{
			Scene scene = Editor.Scene ?? throw new InvalidOperationException("No scene is open.");
			var text = new StringBuilder();
			text.Append("Scene ").Append(scene.Path ?? "(unsaved)").Append(Editor.SceneDirty ? " *" : "").Append('\n');
			foreach (GameObject root in scene.GetRootGameObjects())
			{
				DescribeTree(root, 1, text);
			}

			if (Editor.IsPlaying && Editor.Stage == null)
			{
				foreach (Scene other in SceneManager.LoadedScenes)
				{
					if (other == scene)
					{
						continue;
					}

					text.Append("Scene ").Append(other.Path ?? other.Name).Append('\n');
					foreach (GameObject root in other.GetRootGameObjects())
					{
						DescribeTree(root, 1, text);
					}
				}
			}

			return text.ToString();
		}

		/// <summary>A GameObject's components and their serialized fields with values; a ScriptableObject asset's fields (<see cref="DescribeAsset" />).</summary>
		public static string DescribeObject(string path)
		{
			if (path != null && path.EndsWith(ScriptableObjectAssets.Extension, StringComparison.OrdinalIgnoreCase))
			{
				return DescribeAsset(path);
			}

			GameObject go = RequireObject(path);
			var text = new StringBuilder();
			text.Append(go.Name).Append(" #").Append(go.Id).Append(go.activeSelf ? "" : " (inactive)").Append(", layer ").Append(go.layer).Append(go.isStatic ? ", static" : "").Append('\n');
			foreach (Behaviour component in go.Components)
			{
				if (component.IsDestroyed)
				{
					continue;
				}

				text.Append("  ").Append(component.GetType().Name).Append('\n');
				foreach (Serialization.SerializedField field in Serialization.SerializationUtility.GetFields(component.GetType()))
				{
					text.Append("    ").Append(field.Name).Append(" = ").Append(Clip(DescribeValue(field.GetValue(component)), 300)).Append('\n');
				}
			}

			return text.ToString();
		}

		/// <summary>A component's field or property: "Light.intensity", "Transform.position", "Ship.stats.speed" (nested).</summary>
		public static string GetField(string objectPath, string fieldPath)
		{
			if (AssetFieldTarget(objectPath, fieldPath, out ScriptableObject asset, out string[] assetPath, out int first))
			{
				object read = asset;
				for (int i = first; i < assetPath.Length; i++)
				{
					read = ReadMember(read, assetPath[i]);
				}

				return DescribeValue(read);
			}

			(Behaviour component, string[] path) = ResolveField(objectPath, fieldPath);
			object value = component;
			for (int i = 1; i < path.Length; i++)
			{
				value = ReadMember(value, path[i]);
			}

			return DescribeValue(value);
		}

		/// <summary>
		///     A value as text that <see cref="SetField" /> takes back where it can: rotations as their quaternion and Euler
		///     degrees, curves and gradients in their set syntax; the rest as the test hooks describe it.
		/// </summary>
		public static string DescribeValue(object value)
		{
			var culture = CultureInfo.InvariantCulture;
			switch (value)
			{
				case LELEngine.Mathematics.Quaternion q:
				{
					LELEngine.Mathematics.Vector3 euler = q.ToEulerAngles() * (180f / MathF.PI);
					return string.Format(culture, "{0:0.#####}, {1:0.#####}, {2:0.#####}, {3:0.#####} (Euler {4:0.###}, {5:0.###}, {6:0.###})", q.X, q.Y, q.Z, q.W, euler.X, euler.Y, euler.Z);
				}
				case AnimationCurve curve:
					return ValueText.CurveText(curve);
				case Gradient gradient:
					return ValueText.GradientText(gradient);
				default:
					return TestHooks.Describe(value);
			}
		}

		/// <summary>
		///     Sets a component's field or property from text, as one undo step: numbers, true / false, enum names, vectors
		///     "x,y,z", "null", "new:ClassName" (a polymorphic field), asset paths for Prefab fields.
		/// </summary>
		public static void SetField(string objectPath, string fieldPath, string value)
		{
			if (AssetFieldTarget(objectPath, fieldPath, out ScriptableObject asset, out string[] assetPath, out int first))
			{
				// A ScriptableObject asset: one undo step, written to its file as the inspector writes it.
				Editor.Edits.Begin(asset);
				writingAsset = true;
				try
				{
					WriteMember(asset, assetPath, first, value);
				}
				finally
				{
					writingAsset = false;
				}

				asset.Validate();
				Editor.Edits.RequestCommit();
				Editor.NotifySceneChanged();
				return;
			}

			(Behaviour component, string[] path) = ResolveField(objectPath, fieldPath);
			TempObjects.RequireEditable(component.gameObject);
			Editor.Edits.Begin(component);
			WriteMember(component, path, 1, value);
			Editor.Edits.RequestCommit();
			Editor.NotifyChanged(component.gameObject);
		}

		/// <summary>
		///     Sets an object's static flag (<see cref="GameObject.isStatic" />) as one undo step; returns how many objects
		///     changed. <paramref name="children" />: true changes everything under it too, false the object alone. An object
		///     with children needs the answer (the inspector asks it): null throws there.
		/// </summary>
		public static int SetStatic(string objectPath, bool value, bool? children = null)
		{
			GameObject go = RequireObject(objectPath);
			TempObjects.RequireEditable(go);
			return Editor.SetStatic(go, value, ChildrenAnswer(go, children, "static"));
		}

		/// <summary>
		///     Sets an object's layer (a name or an index 0..31) as one undo step; returns how many objects changed.
		///     <paramref name="children" /> as in <see cref="SetStatic" />.
		/// </summary>
		public static int SetLayer(string objectPath, string layer, bool? children = null)
		{
			GameObject go = RequireObject(objectPath);
			TempObjects.RequireEditable(go);
			if (!int.TryParse(layer, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index))
			{
				index = LayerMask.NameToLayer(layer);
			}

			if (index < 0 || index > 31)
			{
				throw new ArgumentException($"No layer '{layer}' (a layer's name, or its index 0..31).");
			}

			return Editor.SetLayer(go, index, ChildrenAnswer(go, children, "layer"));
		}

		// Whether a flag set on an object goes to its children: the caller's answer, which an object with children needs.
		private static bool ChildrenAnswer(GameObject go, bool? children, string what)
		{
			int count = go.transform.childCount;
			if (count > 0 && !children.HasValue)
			{
				throw new InvalidOperationException($"'{go.Name}' has children: say whether they change too (--children) or only this object (--self).");
			}

			return children ?? false;
		}

		/// <summary>
		///     Moves an object under another (null or "none": to the scene's roots; in prefab mode under the prefab's root),
		///     keeping its place in the world, to <paramref name="index" /> among its new siblings (null: after the last); one
		///     undo step.
		/// </summary>
		public static void Reparent(string objectPath, string parentPath, int? index = null)
		{
			GameObject go = RequireObject(objectPath);
			GameObject parent = string.IsNullOrEmpty(parentPath) || string.Equals(parentPath, "none", StringComparison.OrdinalIgnoreCase) ? null : RequireObject(parentPath);
			if (parent != null && (parent == go || parent.transform.IsChildOf(go.transform)))
			{
				throw new ArgumentException($"{parent.Name} is {go.Name} or inside it.");
			}

			TempObjects.RequireEditable(go);
			if (parent != null)
			{
				TempObjects.RequireEditable(parent);
			}

			Transform target = parent?.transform ?? (Editor.Stage != null ? Editor.StageRoot?.transform : null);
			Place(go, target, index ?? int.MaxValue, go.transform.parent != target || index.HasValue);
		}

		/// <summary>Moves an object to <paramref name="index" /> (clamped) among its siblings, the scene's roots for a root; one undo step.</summary>
		public static void Reorder(string objectPath, int index)
		{
			GameObject go = RequireObject(objectPath);
			TempObjects.RequireEditable(go);
			Place(go, go.transform.parent, index, true);
		}

		/// <summary>The object under <paramref name="parent" /> at <paramref name="index" /> of its siblings without it; what the hierarchy's rules refuse throws.</summary>
		private static void Place(GameObject go, Transform parent, int index, bool reorder)
		{
			List<Transform> siblings = Editor.Siblings(parent);
			siblings.Remove(go.transform);
			int at = Math.Clamp(index, 0, siblings.Count);
			Transform before = at < siblings.Count ? siblings[at] : null;
			Editor.MoveObjects(new[] { go }, parent, before, reorder, reason => throw new InvalidOperationException(reason));
		}

		/// <summary>Renames an object; one undo step.</summary>
		public static void Rename(string objectPath, string name)
		{
			GameObject go = RequireObject(objectPath);
			TempObjects.RequireEditable(go);
			Editor.RecordStructural("Rename " + go.Name, () => go.Name = name);
		}

		/// <summary>Adds a component by type name (as one undo step) and returns it.</summary>
		public static Behaviour AddComponent(string objectPath, string typeName)
		{
			GameObject go = RequireObject(objectPath);
			TempObjects.RequireEditable(go);
			Type type = ComponentType(typeName);
			Behaviour added = null;
			Editor.RecordStructural("Add " + type.Name, () =>
			{
				added = go.AddComponent(type);
				added?.Reset();
			});
			return added;
		}

		/// <summary>
		///     Makes an empty object named <paramref name="name" /> under <paramref name="parentPath" /> (null or "none": the
		///     scene's roots, at the world's origin; in prefab mode under the prefab's root) at its parent's origin, with the components
		///     <paramref name="components" /> (type names, each reset as Add Component does), as one undo step; it is selected.
		/// </summary>
		public static GameObject CreateObject(string name, string parentPath = null, IReadOnlyList<string> components = null)
		{
			if (Editor.Scene == null)
			{
				throw new InvalidOperationException("No scene is open.");
			}

			GameObject parent = string.IsNullOrEmpty(parentPath) || string.Equals(parentPath, "none", StringComparison.OrdinalIgnoreCase) ? null : RequireObject(parentPath);
			if (parent != null)
			{
				TempObjects.RequireEditable(parent);
			}

			var types = new List<Type>();
			foreach (string typeName in components ?? Array.Empty<string>())
			{
				types.Add(ComponentType(typeName));
			}

			return Editor.CreateObject(string.IsNullOrWhiteSpace(name) ? "GameObject" : name, go =>
			{
				if (parent == null)
				{
					// At the world's origin (the menu's Create Empty puts a root object where the scene view looks).
					go.transform.position = LELEngine.Mathematics.Vector3.Zero;
				}

				foreach (Type type in types)
				{
					go.AddComponent(type)?.Reset();
				}
			}, parent?.transform);
		}

		/// <summary>
		///     Calls a method of a component, as a button of its inspector would: "DriveCone.ApplyPreset" with the arguments
		///     as text (each parsed as <see cref="SetField" /> parses values: numbers, enum names, vectors, rotations, curves,
		///     ...), the component's state recorded first as one undo step. A public instance method of that name taking as
		///     many arguments (optional ones may be left out); returns its result as text (null for void).
		/// </summary>
		public static string InvokeMethod(string objectPath, string componentMethod, IReadOnlyList<string> args)
		{
			(Behaviour component, string[] path) = ResolveField(objectPath, componentMethod);
			if (path.Length != 2)
			{
				throw new ArgumentException("A method is Component.Method: " + componentMethod);
			}

			TempObjects.RequireEditable(component.gameObject);
			args ??= Array.Empty<string>();
			List<MethodInfo> candidates = component.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public)
				.Where(m => m.Name == path[1] && !m.IsGenericMethodDefinition)
				.Where(m =>
				{
					ParameterInfo[] parameters = m.GetParameters();
					return parameters.Length >= args.Count && parameters.Skip(args.Count).All(p => p.IsOptional);
				})
				.OrderBy(m => m.GetParameters().Length)
				.ToList();
			if (candidates.Count == 0)
			{
				throw new ArgumentException($"{component.GetType().Name} has no public method {path[1]} taking {args.Count} argument{(args.Count == 1 ? "" : "s")}.");
			}

			Exception parseError = null;
			foreach (MethodInfo method in candidates)
			{
				ParameterInfo[] parameters = method.GetParameters();
				object[] values = new object[parameters.Length];
				try
				{
					for (int i = 0; i < parameters.Length; i++)
					{
						values[i] = i < args.Count ? ParseValue(parameters[i].ParameterType, args[i]) : parameters[i].DefaultValue;
					}
				}
				catch (Exception e) when (e is FormatException || e is ArgumentException || e is InvalidCastException || e is OverflowException || e is InvalidOperationException)
				{
					parseError = e;
					continue;
				}

				Editor.Edits.Begin(component);
				object result;
				try
				{
					result = method.Invoke(component, values);
				}
				catch (TargetInvocationException e) when (e.InnerException != null)
				{
					System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
					throw;
				}
				finally
				{
					Editor.Edits.RequestCommit();
					Editor.NotifyChanged(component.gameObject);
				}

				return method.ReturnType == typeof(void) ? null : DescribeValue(result);
			}

			throw new ArgumentException($"The arguments do not fit {component.GetType().Name}.{path[1]}: {parseError?.Message}");
		}

		// ---------------------------------------------------------------- impostors

		/// <summary>
		///     Makes an impostor asset of a prefab or model file next to it ("Name Impostor.asset"), bakes it and selects it;
		///     returns the asset's path. Throws <see cref="InvalidOperationException" /> when the file is no source.
		/// </summary>
		public static string CreateImpostor(string sourceAssetPath)
		{
			return Editor.CreateImpostor(sourceAssetPath);
		}

		/// <summary>
		///     Bakes an impostor asset again into its files (atlases, proxy model, material); the summary of what it made.
		///     Throws with the reason when it cannot (no impostor, no source, nothing to draw, the game plays).
		/// </summary>
		public static string BakeImpostor(string assetPath)
		{
			Impostor impostor = EditorApplication.LoadImpostor(assetPath) ?? throw new ArgumentException(assetPath + " is no impostor asset.");
			Rendering.Impostors.ImpostorBake bake = Editor.BakeImpostor(impostor);
			return $"{bake.Frames} x {bake.Frames} views of {bake.FrameSize} texels, {bake.SourceTriangles} triangles, {bake.Milliseconds:0} ms";
		}

		/// <summary>Bakes every impostor asset of the project that has a source; returns how many.</summary>
		public static int BakeAllImpostors()
		{
			return Editor.BakeAllImpostors();
		}

		/// <summary>
		///     Adds a baked impostor asset to an object's LOD group as its last level (an object without a group gets one, its
		///     own renderers the first level); one undo step. Returns the child that draws the impostor.
		/// </summary>
		public static GameObject AddImpostorLevel(string objectPath, string assetPath)
		{
			GameObject target = RequireObject(objectPath);
			Impostor impostor = EditorApplication.LoadImpostor(assetPath) ?? throw new ArgumentException(assetPath + " is no impostor asset.");
			return Editor.AddImpostorLevel(target, impostor);
		}

		// ---------------------------------------------------------------- play mode, undo

		/// <summary>
		///     Play mode (it waits for scripts being compiled, see <see cref="IsWaitingToPlay" />). Prefab mode is left first;
		///     a prefab with unsaved changes that does not save itself stops it (save it: <see cref="SaveScene" />).
		/// </summary>
		public static void Play()
		{
			if (Editor.IsPlaying)
			{
				return;
			}

			if (Editor.Stage != null && Editor.SceneDirty && !Editor.Stage.AutoSave)
			{
				throw new InvalidOperationException("The prefab " + Editor.Stage.AssetPath + " has unsaved changes: save it first (scene save).");
			}

			Editor.EnterPlayMode();
		}

		public static void Stop()
		{
			if (Editor.IsPlaying)
			{
				Editor.ExitPlayMode();
			}
		}

		/// <summary>Pauses or resumes play mode.</summary>
		public static void Pause()
		{
			if (Editor.IsPlaying)
			{
				Editor.TogglePause();
			}
		}

		/// <summary>One game frame while paused.</summary>
		public static void Step()
		{
			Editor.Step();
		}

		public static void Undo()
		{
			Editor.UndoLast();
		}

		public static void Redo()
		{
			Editor.RedoLast();
		}

		/// <summary>
		///     Imports the files changed on disk now (as the file watchers do after a moment while the editor is in front; an
		///     editor in the background waits for the user to come back otherwise): assets, settings, the scene, scripts.
		/// </summary>
		public static void RefreshAssets()
		{
			Editor.ImportChangesNow();
			Editor.NotifyAssetsChanged();
		}

		// ---------------------------------------------------------------- console

		/// <summary>The console's last <paramref name="count" /> messages (oldest first), optionally only warnings and errors.</summary>
		public static IReadOnlyList<ConsoleMessage> GetConsole(int count = 50, bool warningsAndErrors = false)
		{
			List<ConsoleEntry> entries = Editor.Log.Snapshot();
			IEnumerable<ConsoleEntry> shown = warningsAndErrors ? entries.Where(e => e.Type != LogType.Log) : entries;
			return shown.TakeLast(Math.Max(1, count)).Select(e => new ConsoleMessage(e.Type, e.Text, e.StackTrace, e.Time, e.File, e.Line)).ToList();
		}

		public static void ClearConsole()
		{
			Editor.Log.Clear();
		}

		#endregion

		#region InternalMethods

		/// <summary>The editor opened: automation is ready; the server listens unless listen=0 (batch mode: with -listen).</summary>
		internal static void Start(EditorApplication application, string[] args, bool listen = true)
		{
			editor = application;
			TestAnchors.Enabled = true;
			CommandLine options = CommandLine.Parse(args);
			if (listen && Array.IndexOf(args, "listen=0") < 0 && application.Project != null)
			{
				try
				{
					server = new AutomationServer(application.Project.RootPath);
					server.Start();
					Debug.Log("[Automation] Listening on " + server.PipeName + " (LELEngine.Editor.Console -command help)");
				}
				catch (Exception e)
				{
					Debug.LogWarning("[Automation] The command server could not start: " + e.Message);
					server = null;
				}
			}

			// -executeMethod in the editor: runs once the project's scripts are built (see Pump).
			pendingMethod = application.HasUI ? options.Get("executemethod") ?? GetValue(args, "executemethod") : null;
			pendingMethodArgs = args;
		}

		/// <summary>An automation command asked to end: batch mode's loop ends (see <see cref="BatchEditor" />).</summary>
		internal static bool QuitRequested { get; private set; }

		/// <summary>
		///     Ends the editor (batch mode: the run). Unsaved changes (the scene, prefab stages, the tools' documents) as
		///     <paramref name="unsaved" /> says: refused, an exception names them and nothing closes. Nothing is asked.
		/// </summary>
		internal static void Quit(UnsavedChanges unsaved)
		{
			Editor.PrepareClose(unsaved);
			QuitRequested = true;
			if (Editor.HasUI)
			{
				Editor.Window.Close();
			}
		}

		/// <summary>The editor is closing: the server stops, nothing more runs.</summary>
		internal static void Shutdown()
		{
			server?.Dispose();
			server = null;
			HeadlessUI.Shutdown();
			editor = null;
		}

		/// <summary>
		///     Once per editor tick, between frames: frame waiters, then everything posted (scripts, commands, continuations).
		///     The editor's window calls it after its update and before its next UI frame; batch mode once per tick.
		/// </summary>
		internal static void Pump()
		{
			// A project that loads over frames (EditorApplication.OpenProject): commands wait until it is there, and then
			// for the first frames after it, in which the windows restore and take their places and the editor drops the
			// focus they took by appearing (a focus change closes ImGui's popups: a question opened then was closed again).
			if (editor == null || editor.IsLoadingProject)
			{
				framesSinceLoad = 0;
				return;
			}

			if (++framesSinceLoad <= SettleFrames)
			{
				return;
			}

			frame++;
			UIAutomation.Tick();
			for (int i = frameWaiters.Count - 1; i >= 0; i--)
			{
				if (frameWaiters[i].frame <= frame)
				{
					TaskCompletionSource tcs = frameWaiters[i].tcs;
					frameWaiters.RemoveAt(i);
					context.Post(_ => tcs.TrySetResult(), null);
				}
			}

			if (pendingMethod != null && frame > 3 && editor.Project != null && !editor.IsBusy)
			{
				string method = pendingMethod;
				pendingMethod = null;
				_ = ExecuteMethod(method, pendingMethodArgs).ContinueWith(t =>
				{
					if (t.IsFaulted)
					{
						Debug.LogException(t.Exception?.InnerException ?? t.Exception);
					}
				}, TaskScheduler.Default);
			}

			context.Drain();
		}

		/// <summary>
		///     Runs a static method of the scripts (Editor folders included), the engine or the editor between frames:
		///     no parameters or (string[] args); void, bool, int, Task, Task&lt;bool&gt; or Task&lt;int&gt;. The result as an
		///     exit code: 0 success.
		/// </summary>
		internal static Task<int> ExecuteMethod(string name, string[] args)
		{
			return Run(async () =>
			{
				MethodInfo method = FindMethod(name, out object[] parameters, args);
				Debug.Log("[Automation] Executing " + method.DeclaringType?.FullName + "." + method.Name);
				object result;
				try
				{
					result = method.Invoke(null, parameters);
				}
				catch (TargetInvocationException e)
				{
					throw e.InnerException ?? e;
				}

				if (result is Task task)
				{
					await task;
					PropertyInfo resultProperty = task.GetType().GetProperty("Result");
					result = task.GetType().IsGenericType ? resultProperty?.GetValue(task) : null;
				}

				switch (result)
				{
					case bool success:
						return success ? 0 : 1;
					case int code:
						return code;
					default:
						return 0;
				}
			});
		}

		internal static IEditorPanel FindPanel(string name)
		{
			if (string.IsNullOrWhiteSpace(name))
			{
				return null;
			}

			name = name.Trim();
			IReadOnlyList<IEditorPanel> panels = Editor.GetPanels();
			return panels.FirstOrDefault(p => string.Equals(p.PanelName, name, StringComparison.OrdinalIgnoreCase))
				?? panels.FirstOrDefault(p => p is ScriptWindowPanel script && (string.Equals(script.Window.GetType().Name, name, StringComparison.OrdinalIgnoreCase) || string.Equals(script.Window.GetType().FullName, name, StringComparison.OrdinalIgnoreCase)))
				?? panels.FirstOrDefault(p => p.ImGuiName != null && string.Equals(p.ImGuiName.TrimStart('#'), name.TrimStart('#'), StringComparison.OrdinalIgnoreCase));
		}

		internal static IEditorPanel RequirePanel(string name)
		{
			return FindPanel(name) ?? throw new ArgumentException(UnknownWindow(name));
		}

		internal static EditorWindowInfo Describe(IEditorPanel panel)
		{
			bool shown = WindowCapture.TryGetScreenRect(panel, Editor, out NVector2 min, out NVector2 size);
			string kind = panel switch
			{
				MainWindowPanel _ => "editor",
				UIBuilderPanel _ => "os-window",
				AudioStudioPanel _ => "os-window",
				ScriptWindowPanel _ => "script",
				_ => "panel"
			};
			return new EditorWindowInfo(panel.PanelName, kind, panel.PanelOpen, shown, min.X, min.Y, size.X, size.Y);
		}

		#endregion

		#region PrivateMethods

		private static string UnknownWindow(string name)
		{
			return $"No window '{name}'. Windows: {string.Join(", ", Editor.GetPanels().Select(p => p.PanelName))}";
		}

		/// <summary>
		///     Asks for a UI element to be invoked (<see cref="UIAutomation" />) and waits for it to react; the element's OS
		///     window's ImGui context. Its window comes forward first when it was not drawn lately (a tab behind another).
		/// </summary>
		private static async Task<ImGuiController> InvokeElement(string element, string window, UIAutomation.Action action, bool ctrl = false, bool shift = false)
		{
			return await InvokeResolved(await ResolveElement(element, window), action, ctrl, shift);
		}

		/// <summary>
		///     The one element a name means (<see cref="TestAnchors.FindElements" />: whole name, path or its end, as the
		///     inspector names fields), in <paramref name="window" /> when given; drawn now (a window behind a tab is
		///     brought forward). No element or several: an error naming them.
		/// </summary>
		private static async Task<TestAnchors.Match> ResolveElement(string element, string window)
		{
			IEditorPanel panel = window != null ? RequirePanel(window) : null;
			if (!HasUI && panel != null && panel.IsWholeContext)
			{
				throw new InvalidOperationException($"{panel.PanelName} has an OS window of its own: batch mode runs only the docked windows' code (use the GUI editor).");
			}

			// Batch mode: the windows' code runs now (HeadlessUI), the element recorded as it is drawn.
			HeadlessUI.Draw(Editor, 2, panel);
			uint? windowId = null;
			if (panel != null)
			{
				windowId = panel.IsWholeContext ? null : WindowCapture.FindWindow(HasUI ? panel.Owner.Context : HeadlessUI.ContextPtr, panel.ImGuiName).ID;
			}

			List<TestAnchors.Match> found = TestAnchors.FindElements(element, windowId);
			if (found.Count == 0)
			{
				// Elements are recorded as they are drawn: one may appear on the next frame (a window just opened).
				await NextFrame(2);
				HeadlessUI.Draw(Editor, 2, panel);
				found = TestAnchors.FindElements(element, windowId);
			}

			if (found.Count == 0)
			{
				throw new ArgumentException($"No element '{element}' was drawn{(window != null ? " in " + window : "")} (list a window's elements: elements <window>).");
			}

			if (found.Count > 1)
			{
				throw new ArgumentException($"'{element}' means several elements: {string.Join(", ", found.Take(8).Select(m => m.Name + " (" + WindowNameOf(m.Window) + ")"))}. Give more of the path, the kind or the window.");
			}

			TestAnchors.Match match = found[0];
			if (TestAnchors.Frame - match.Entry.Frame > 2 && !HasUI)
			{
				throw new InvalidOperationException($"'{match.Name}' is not drawn any more (another object or asset is shown, it is folded away, or its window is closed: name the window).");
			}

			if (TestAnchors.Frame - match.Entry.Frame > 2)
			{
				// Drawn before, not now: its window is behind another tab (or closed). Bring it forward.
				IEditorPanel owning = PanelOfWindow(match.Window) ?? throw new InvalidOperationException($"'{match.Name}' is not shown any more (its window is closed).");
				owning.Focus();
				await NextFrame(3);
				found = TestAnchors.FindElements(match.Name, match.Window);
				if (found.Count != 1 || TestAnchors.Frame - found[0].Entry.Frame > 2)
				{
					throw new InvalidOperationException($"'{match.Name}' is not shown any more (another object or asset is shown, or it is folded away).");
				}

				match = found[0];
			}

			return match;
		}

		private static async Task<ImGuiController> InvokeResolved(TestAnchors.Match match, UIAutomation.Action action, bool ctrl = false, bool shift = false)
		{
			ImGuiController owner = OwnerOfWindow(match.Window);
			Task<bool> request = UIAutomation.Invoke(ContextOfWindow(match.Window), match.Window, match.Entry.Item, match.Name, action, 0, null, ctrl, shift);
			// Batch mode: the frames that answer it run now (the element is activated by its id as its window's code runs).
			HeadlessUI.Draw(Editor, 2);
			if (!await request)
			{
				string what = action == UIAutomation.Action.ContextMenu ? "has no context menu" : action == UIAutomation.Action.DoubleClick ? "does nothing on a double click" : "did not react to a click";
				throw new InvalidOperationException($"'{match.Name}' {what} (or it was not drawn in the next frames).");
			}

			await NextFrame(2);
			// What the click opened (a combo's options, a context menu) is drawn and recorded for the next command.
			HeadlessUI.Draw(Editor, 1);
			return owner;
		}

		/// <summary>The ImGui context a window's elements are invoked in: its OS window's, or in batch mode the one its code runs in.</summary>
		private static unsafe nint ContextOfWindow(uint windowId)
		{
			return HasUI ? (nint)OwnerOfWindow(windowId).Context.Handle : HeadlessUI.Context;
		}

		/// <summary>In a combo just opened: clicks its option <paramref name="option" /> (its items are in its scope: "item:Mover/Mode/Fast").</summary>
		private static async Task ChooseOption(TestAnchors.Match combo, string option)
		{
			string path = TestAnchors.PathOf(combo.Name) + "/" + option.Trim();
			List<TestAnchors.Match> options = TestAnchors.FindElements(path, combo.Window).Where(m => TestAnchors.Frame - m.Entry.Frame <= 2).ToList();
			if (options.Count != 1)
			{
				string prefix = TestAnchors.PathOf(combo.Name) + "/";
				IEnumerable<string> shown = TestAnchors.GetAnchors(combo.Window, NVector2.Zero).Select(a => TestAnchors.PathOf(a.Name))
					.Where(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Select(p => p.Substring(prefix.Length)).ToList();
				if (HasUI)
				{
					await EditorInput.Keys(OwnerOfWindow(combo.Window), "Escape");
				}
				else
				{
					HeadlessUI.ClosePopups();
				}

				throw new ArgumentException(options.Count == 0
					? $"'{combo.Name}' has no option '{option}' (options: {string.Join(", ", shown)})."
					: $"'{option}' means several options of '{combo.Name}': {string.Join(", ", options.Select(m => m.Name))}.");
			}

			await InvokeResolved(options[0], UIAutomation.Action.Click);
		}

		/// <summary>The window a panel draws (by its ImGui window's id), or null.</summary>
		private static IEditorPanel PanelOfWindow(uint windowId)
		{
			foreach (IEditorPanel panel in Editor.GetPanels())
			{
				if (panel.IsWholeContext || panel.Owner == null)
				{
					continue;
				}

				// A panel never drawn has no ImGui window yet.
				ImGuiWindowPtr window = WindowCapture.FindWindow(panel.Owner.Context, panel.ImGuiName);
				if (!window.IsNull && window.ID == windowId)
				{
					return panel;
				}
			}

			return null;
		}

		private static string WindowNameOf(uint windowId)
		{
			return PanelOfWindow(windowId)?.PanelName ?? "window " + windowId.ToString("X8");
		}

		/// <summary>The ImGui context that has a window with this id (main window, UI Builder, Audio Studio).</summary>
		private static ImGuiController OwnerOfWindow(uint? windowId)
		{
			var owners = new List<ImGuiController> { Editor.Window.Controller, Editor.UIBuilderWindow?.Controller, Editor.AudioStudioWindow?.Controller };
			if (windowId != null)
			{
				foreach (ImGuiController owner in owners)
				{
					if (owner == null)
					{
						continue;
					}

					ImGuiContextPtr previous = ImGui.GetCurrentContext();
					ImGui.SetCurrentContext(owner.Context);
					bool has = !ImGuiP.FindWindowByID(windowId.Value).IsNull;
					ImGui.SetCurrentContext(previous);
					if (has)
					{
						return owner;
					}
				}
			}

			return Editor.Window.Controller;
		}

		private static ImGuiController InputOwner(string window)
		{
			RequireUI();
			return window == null ? Editor.Window.Controller : RequirePanel(window).Owner ?? throw new InvalidOperationException(window + " is not open.");
		}

		private static void RequireUI()
		{
			if (!HasUI)
			{
				throw new InvalidOperationException("Keys and text for the editor's windows need the editor's window (batch mode has no focused window): set values with input, click elements, or use the GUI editor. Keys to the game work in play mode.");
			}
		}

		private static GameObject RequireObject(string path)
		{
			return FindObject(path) ?? throw new ArgumentException($"No object '{path}' in the open scene.");
		}

		// A ScriptableObject asset named by its path (Data/Thing.asset) instead of a scene object: its field is "Field" or
		// "Class.Field" (nested fields after it), as a component's is.
		private static bool AssetFieldTarget(string objectPath, string fieldPath, out ScriptableObject asset, out string[] path, out int first)
		{
			asset = null;
			path = null;
			first = 0;
			if (objectPath == null || !objectPath.EndsWith(ScriptableObjectAssets.Extension, StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}

			asset = ScriptableObjectAssets.Load(objectPath.Replace('\\', '/')) ?? throw new ArgumentException($"No ScriptableObject asset at '{objectPath}'.");
			path = fieldPath.Split('.');
			first = path.Length > 1 && (path[0] == asset.GetType().Name || path[0] == asset.GetType().FullName) ? 1 : 0;
			return true;
		}

		private static (Behaviour component, string[] path) ResolveField(string objectPath, string fieldPath)
		{
			GameObject go = RequireObject(objectPath);
			string[] path = fieldPath.Split('.');
			if (path.Length < 2)
			{
				throw new ArgumentException("A field is Component.field: " + fieldPath);
			}

			Type type = TypeRegistry.Resolve(path[0]);
			Behaviour component = (type != null ? go.GetComponent(type) : null) ?? TestHooks.FindComponentByName(go, path[0]);
			return (component ?? throw new ArgumentException($"{go.Name} has no {path[0]}"), path);
		}

		private const BindingFlags MemberFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

		private static object ReadMember(object target, string name)
		{
			if (target == null)
			{
				throw new ArgumentException("null has no member " + name);
			}

			// A list's or an array's element by its index ("Items.3"), and an array's length as a list's ("Count").
			if (target is IList list && IsIndex(name, out int element))
			{
				if (element >= list.Count)
				{
					throw new ArgumentException($"No element {element}: the list has {list.Count}" + (list.Count > 0 ? $" (0..{list.Count - 1})" : ""));
				}

				return list[element];
			}

			if (target is Array array && name == "Count")
			{
				return array.Length;
			}

			Type type = target.GetType();
			FieldInfo field = FindField(type, name);
			if (field != null)
			{
				return field.GetValue(target);
			}

			PropertyInfo property = type.GetProperty(name, MemberFlags);
			if (property != null && property.GetIndexParameters().Length == 0)
			{
				return property.GetValue(target);
			}

			throw new ArgumentException($"{type.Name} has no field or property {name}");
		}

		/// <summary>
		///     Sets the member at path[index] (through nested fields: value types are written back on the way out). A list's or
		///     an array's element is a number in the path ("Items.3", "Stock.2.Count"); the number just past the last element
		///     adds one (a class's new instance, a value type's default, an empty reference), and "Count" (or "Length") as the
		///     last name sets how many there are, as the inspector's count field does; an array is replaced by a copy of the new
		///     length.
		/// </summary>
		private static void WriteMember(object target, string[] path, int index, string text)
		{
			string name = path[index];
			if (target is IList list && IsIndex(name, out int element))
			{
				WriteElement(list, path, index, element, text);
				return;
			}

			Type type = target.GetType();
			FieldInfo field = FindField(type, name);
			PropertyInfo property = field == null ? type.GetProperty(name, MemberFlags) : null;
			if (field == null && (property == null || property.GetIndexParameters().Length != 0))
			{
				throw new ArgumentException($"{type.Name} has no field or property {name}");
			}

			Type memberType = field?.FieldType ?? property.PropertyType;
			object value;
			if (index < path.Length - 1)
			{
				value = field != null ? field.GetValue(target) : property.GetValue(target);
				if (typeof(IList).IsAssignableFrom(memberType))
				{
					// The list's length, or an element just past its end: an array (fixed size) gets a longer copy, a missing
					// list is made; a list grows in place (WriteElement).
					string next = path[index + 1];
					bool resize = index + 1 == path.Length - 1 && (next == "Count" || next == "Length");
					int count = value is IList existing ? existing.Count : 0;
					int wanted = resize ? ParseCount(text) : IsIndex(next, out int at) && at == count && (value == null || value is Array) ? count + 1 : -1;
					if (wanted >= 0)
					{
						value = Resized(value as IList, memberType, wanted);
						if (!resize)
						{
							// The new element is written into the new copy (an array's, or the missing list) before the field
							// takes it: a value that does not parse leaves the field as it was.
							WriteMember(value, path, index + 1, text);
						}

						SetMember(target, field, property, value, name);
						return;
					}
				}

				if (value == null)
				{
					throw new ArgumentException($"{type.Name}.{name} is null: set it first (null, new:Class or an asset path)");
				}

				WriteMember(value, path, index + 1, text);
				if (!memberType.IsValueType)
				{
					return;
				}
			}
			else
			{
				value = ParseValue(memberType, text);
			}

			SetMember(target, field, property, value, name);
		}

		private static void SetMember(object target, FieldInfo field, PropertyInfo property, object value, string name)
		{
			if (field != null)
			{
				field.SetValue(target, value);
			}
			else if (property.CanWrite)
			{
				property.SetValue(target, value);
			}
			else
			{
				throw new ArgumentException($"{target.GetType().Name}.{name} cannot be set");
			}
		}

		// The element at path[index] (a number) of a list: set from the text when it is the path's last name, else the
		// element's member further down (a value type is written back). The number just past the end adds an element.
		private static void WriteElement(IList list, string[] path, int index, int element, string text)
		{
			Type elementType = ElementType(list.GetType());
			if (element > list.Count || (element == list.Count && list.IsFixedSize))
			{
				throw new ArgumentException($"No element {element}: the list has {list.Count}" + (list.Count > 0 ? $" (0..{list.Count - 1})" : "") + (list.IsFixedSize ? "" : $"; {list.Count} adds one"));
			}

			if (index == path.Length - 1)
			{
				// Parsed before the list changes: a value that does not parse ("new:" a class that is not there) adds nothing.
				object parsed = ParseValue(elementType, text);
				if (element == list.Count)
				{
					list.Add(parsed);
				}
				else
				{
					list[element] = parsed;
				}

				return;
			}

			if (element == list.Count)
			{
				// Added once its member was written: a value that does not parse adds nothing.
				object added = NewElement(elementType) ?? throw new ArgumentException($"Element {element} is null: set it first (null, new:Class or an asset path)");
				WriteMember(added, path, index + 1, text);
				list.Add(added);
				return;
			}

			object value = list[element];
			if (value == null)
			{
				value = NewElement(elementType) ?? throw new ArgumentException($"Element {element} is null: set it first (null, new:Class or an asset path)");
				list[element] = value;
			}

			WriteMember(value, path, index + 1, text);
			if (elementType.IsValueType)
			{
				list[element] = value;
			}
		}

		private static bool IsIndex(string name, out int index)
		{
			return int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out index);
		}

		private static int ParseCount(string text)
		{
			return int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int count) ? count : throw new ArgumentException($"A count is a number of 0 or more: {text}");
		}

		private static Type ElementType(Type listType)
		{
			if (listType.IsArray)
			{
				return listType.GetElementType();
			}

			for (Type t = listType; t != null; t = t.BaseType)
			{
				if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))
				{
					return t.GetGenericArguments()[0];
				}
			}

			Type generic = listType.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IList<>));
			return generic != null ? generic.GetGenericArguments()[0] : typeof(object);
		}

		// What a list's new element starts as: a value type's default, a serialized class's new instance, an empty reference
		// for objects and assets (EngineObject), strings, interfaces and abstract classes.
		private static object NewElement(Type type)
		{
			if (type.IsValueType)
			{
				return Activator.CreateInstance(type);
			}

			if (type == typeof(string) || type.IsAbstract || type.IsInterface || typeof(EngineObject).IsAssignableFrom(type) || typeof(IAsset).IsAssignableFrom(type))
			{
				return null;
			}

			return type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null) != null ? Activator.CreateInstance(type, true) : null;
		}

		// A list of the member's type with `count` elements: the same list grown or cut, or (an array, a missing list) a new
		// one holding the old elements that fit.
		private static IList Resized(IList list, Type memberType, int count)
		{
			Type elementType = ElementType(memberType);
			if (memberType.IsArray)
			{
				Array array = Array.CreateInstance(elementType, count);
				for (int i = 0; i < count; i++)
				{
					array.SetValue(list != null && i < list.Count ? list[i] : NewElement(elementType), i);
				}

				return array;
			}

			IList result = list ?? (IList)Activator.CreateInstance(memberType.IsInterface || memberType.IsAbstract ? typeof(List<>).MakeGenericType(elementType) : memberType);
			while (result.Count > count)
			{
				result.RemoveAt(result.Count - 1);
			}

			while (result.Count < count)
			{
				result.Add(NewElement(elementType));
			}

			return result;
		}

		private static FieldInfo FindField(Type type, string name)
		{
			for (Type t = type; t != null; t = t.BaseType)
			{
				FieldInfo field = t.GetField(name, MemberFlags | BindingFlags.DeclaredOnly);
				if (field != null)
				{
					return field;
				}
			}

			return null;
		}

		/// <summary>
		///     Text as a value of the type: the test hooks' rules plus vectors of 2 and 4, rotations (3 numbers: Euler degrees
		///     X, Y, Z; 4: a quaternion x, y, z, w), colors, booleans, curves ("time:value; ...") and gradients
		///     ("time:r,g,b,a; ..." or "time:#RRGGBBAA; ..."): <see cref="ValueText.ParseCurve" />, <see cref="ValueText.ParseGradient" />.
		/// </summary>
		private static object ParseValue(Type type, string text)
		{
			var culture = CultureInfo.InvariantCulture;
			float[] Numbers()
			{
				return text.Split(',').Select(n => float.Parse(n.Trim(), culture)).ToArray();
			}

			if (type == typeof(AnimationCurve))
			{
				return ValueText.ParseCurve(text);
			}

			if (type == typeof(Gradient))
			{
				return ValueText.ParseGradient(text);
			}

			if (type == typeof(LELEngine.Mathematics.Vector2))
			{
				float[] v = Numbers();
				return new LELEngine.Mathematics.Vector2(v[0], v[1]);
			}

			if (type == typeof(LELEngine.Mathematics.Vector4))
			{
				float[] v = Numbers();
				return new LELEngine.Mathematics.Vector4(v[0], v[1], v[2], v[3]);
			}

			if (type == typeof(LELEngine.Mathematics.Color4))
			{
				float[] v = Numbers();
				return new LELEngine.Mathematics.Color4(v[0], v[1], v[2], v.Length > 3 ? v[3] : 1f);
			}

			if (type == typeof(LELEngine.Mathematics.Quaternion))
			{
				float[] v = Numbers();
				if (v.Length == 4)
				{
					// A quaternion as get prints it: x, y, z, w.
					var q = new LELEngine.Mathematics.Quaternion(v[0], v[1], v[2], v[3]);
					return q.Length > 1e-6f ? q.Normalized() : throw new ArgumentException("A quaternion of length 0: " + text);
				}

				if (v.Length == 3)
				{
					// Euler angles in degrees, as the inspector's Rotation: Quaternion.FromEulerAngles (q = qX * qY * qZ).
					return LELEngine.Mathematics.Quaternion.FromEulerAngles(LELEngine.Mathematics.MathHelper.DegreesToRadians(v[0]), LELEngine.Mathematics.MathHelper.DegreesToRadians(v[1]), LELEngine.Mathematics.MathHelper.DegreesToRadians(v[2]));
				}

				throw new ArgumentException($"A rotation is 3 numbers (Euler degrees X, Y, Z) or 4 (a quaternion x, y, z, w): {text}");
			}

			if (type == typeof(bool))
			{
				return text == "1" || bool.Parse(text);
			}

			// An inline instance of a class ("new:Burn"): a polymorphic slot's, an interface field's among them.
			if (text.StartsWith("new:", StringComparison.Ordinal))
			{
				return TestHooks.ParseValue(type, text);
			}

			// An interface field holds a component that has it, or a ScriptableObject asset that implements it: a path in the
			// project is the asset (below), anything else names an object of the scene.
			bool interfaceAsset = type.IsInterface && !typeof(IAsset).IsAssignableFrom(type) && AssetDatabase.GetGuid(ReferencePath(text)) != null;

			// An object of the open scene (or of the prefab open for editing) for a GameObject field, its component of the
			// field's type for a component's (or an interface a component has): "Parent/Child", a unique name or "#id", as
			// every command names objects; what a drag from the hierarchy onto the field sets.
			if (text != "null" && !interfaceAsset && (type == typeof(GameObject) || typeof(Behaviour).IsAssignableFrom(type) || (type.IsInterface && !typeof(IAsset).IsAssignableFrom(type))))
			{
				return SceneReference(type, text);
			}

			// An asset reference by its path in the project ("Data/Shakes/Rumble.asset", a sub-asset after '#'), as the
			// inspector's field takes it by a drag from the Project panel.
			if (text != "null" && (interfaceAsset || (typeof(EngineObject).IsAssignableFrom(type) && !typeof(Behaviour).IsAssignableFrom(type) && type != typeof(GameObject)) || typeof(IAsset).IsAssignableFrom(type)))
			{
				int hash = text.IndexOf('#');
				string path = hash >= 0 ? text[..hash] : text;
				string subAsset = hash >= 0 ? text[(hash + 1)..] : null;
				object asset = AssetDatabase.Load(type, path, subAsset);
				return asset ?? throw new ArgumentException($"No {type.Name} at '{text}' (an asset path in the project, a sub-asset after '#')");
			}

			return TestHooks.ParseValue(type, text);
		}

		// The asset path of an asset reference's text (a sub-asset's name after '#' left out).
		private static string ReferencePath(string text)
		{
			int hash = text.IndexOf('#');
			return hash >= 0 ? text[..hash] : text;
		}

		// While a ScriptableObject asset's field is written: an asset cannot hold an object of a scene.
		private static bool writingAsset;

		private static object SceneReference(Type type, string text)
		{
			if (writingAsset)
			{
				throw new ArgumentException($"An asset cannot hold an object of a scene ('{text}'): a {type.Name} field of an asset takes null only");
			}

			GameObject go = FindObject(text) ?? throw new ArgumentException($"No object '{text}' in the open scene (a path from a root, Parent/Child, a unique name or #id)");
			if (type == typeof(GameObject))
			{
				return go;
			}

			return go.GetComponent(type) ?? throw new ArgumentException($"{go.Name} has no {type.Name}");
		}

		private static void DescribeTree(GameObject go, int depth, StringBuilder text)
		{
			if (go.IsDestroyed || (go.hideFlags & HideFlags.HideInHierarchy) != 0)
			{
				return;
			}

			text.Append(' ', depth * 2).Append(go.Name).Append(" #").Append(go.Id);
			if (!go.activeSelf)
			{
				text.Append(" (inactive)");
			}

			if (go.prefabInstance != null)
			{
				text.Append(" (prefab)");
			}

			if (go.isStatic)
			{
				text.Append(" (static)");
			}

			string components = string.Join(", ", go.Components.Where(c => !c.IsDestroyed && c is not Transform).Select(c => c.GetType().Name));
			if (components.Length > 0)
			{
				text.Append(" [").Append(components).Append(']');
			}

			text.Append('\n');
			foreach (Transform child in go.transform.Children)
			{
				DescribeTree(child.gameObject, depth + 1, text);
			}
		}

		private static string Clip(string text, int length)
		{
			return text == null || text.Length <= length ? text : text.Substring(0, length) + "...";
		}

		private static MethodInfo FindMethod(string name, out object[] parameters, string[] args)
		{
			int dot = name.LastIndexOf('.');
			if (dot <= 0 || dot == name.Length - 1)
			{
				throw new ArgumentException("A method is Namespace.Type.Method: " + name);
			}

			string typeName = name.Substring(0, dot);
			string memberName = name.Substring(dot + 1);
			var assemblies = new List<Assembly>(TypeRegistry.Assemblies);
			if (Editor.Extensions.ScriptsAssembly != null)
			{
				assemblies.Add(Editor.Extensions.ScriptsAssembly);
			}

			assemblies.Add(typeof(EditorAutomation).Assembly);
			Type type = assemblies.Select(a => a.GetType(typeName, false)).FirstOrDefault(t => t != null);
			if (type == null)
			{
				List<Type> bySimpleName = assemblies.SelectMany(SafeTypes).Where(t => t.Name == typeName).ToList();
				type = bySimpleName.Count == 1 ? bySimpleName[0] : throw new ArgumentException(bySimpleName.Count == 0 ? "Type not found: " + typeName : "Several types are named " + typeName + ": give the namespace");
			}

			const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
			parameters = null;
			MethodInfo method = type.GetMethod(memberName, flags, null, Type.EmptyTypes, null);
			if (method == null)
			{
				method = type.GetMethod(memberName, flags, null, new[] { typeof(string[]) }, null);
				parameters = new object[] { args };
			}

			return method ?? throw new ArgumentException($"{type.FullName} has no static method {memberName}() or {memberName}(string[])");
		}

		private static IEnumerable<Type> SafeTypes(Assembly assembly)
		{
			try
			{
				return assembly.GetTypes();
			}
			catch (ReflectionTypeLoadException e)
			{
				return e.Types.Where(t => t != null);
			}
		}

		/// <summary>name=value arguments of the editor's own command line style.</summary>
		private static string GetValue(string[] args, string name)
		{
			foreach (string arg in args)
			{
				if (arg.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
				{
					return arg.Substring(name.Length + 1).Trim('"');
				}
			}

			return null;
		}

		#endregion
	}

	/// <summary>A window of the editor as <see cref="EditorAutomation.GetWindows" /> lists it.</summary>
	public readonly struct EditorWindowInfo
	{
		public EditorWindowInfo(string name, string kind, bool isOpen, bool isOnScreen, float x, float y, float width, float height)
		{
			Name = name;
			Kind = kind;
			IsOpen = isOpen;
			IsOnScreen = isOnScreen;
			X = x;
			Y = y;
			Width = width;
			Height = height;
		}

		public string Name { get; }

		/// <summary>"editor" (the main window), "panel", "script" (an editor script's window) or "os-window" (UI Builder, Audio Studio).</summary>
		public string Kind { get; }

		public bool IsOpen { get; }

		/// <summary>Drawn in the last frame and visible (not a tab behind another, not minimized). Never in batch mode.</summary>
		public bool IsOnScreen { get; }

		/// <summary>Place and size in its OS window (when on screen).</summary>
		public float X { get; }

		public float Y { get; }
		public float Width { get; }
		public float Height { get; }

		public override string ToString()
		{
			return $"{Name} [{Kind}] {(IsOpen ? IsOnScreen ? $"on screen at {X:0},{Y:0} {Width:0}x{Height:0}" : "open, not on screen" : "closed")}";
		}
	}

	/// <summary>An item of the main menu bar.</summary>
	public readonly struct MenuItemInfo
	{
		public MenuItemInfo(string path, bool enabled, bool selected, string shortcut)
		{
			Path = path;
			Enabled = enabled;
			Selected = selected;
			Shortcut = shortcut;
		}

		public string Path { get; }
		public bool Enabled { get; }

		/// <summary>Ticked (an open window, a setting that is on).</summary>
		public bool Selected { get; }

		public string Shortcut { get; }

		public override string ToString()
		{
			return Path + (Selected ? " [x]" : "") + (Enabled ? "" : " (disabled)") + (Shortcut != null ? "  " + Shortcut : "");
		}
	}

	/// <summary>A console message.</summary>
	public readonly struct ConsoleMessage
	{
		public ConsoleMessage(LogType type, string text, string stackTrace, DateTime time, string file, int line)
		{
			Type = type;
			Text = text;
			StackTrace = stackTrace;
			Time = time;
			File = file;
			Line = line;
		}

		public LogType Type { get; }
		public string Text { get; }
		public string StackTrace { get; }
		public DateTime Time { get; }

		/// <summary>The source file a script diagnostic names (null otherwise).</summary>
		public string File { get; }

		public int Line { get; }

		/// <summary>The message, then its call stack on the lines after it (only the console window folds it away).</summary>
		public override string ToString()
		{
			string message = $"[{Time:HH:mm:ss}] {Type}: {Text}" + (File != null ? $" ({File}:{Line})" : "");
			return StackTrace != null ? message + "\n" + StackTrace : message;
		}
	}
}
