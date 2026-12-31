using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using LELEngine.InputSystem;
using LELEngine.Interop.Glfw;
using LELEngine.Mathematics;
using LELEngine.Rendering;

namespace LELEngine.Editor
{
	/// <summary>
	///     Records every play mode session into the project's Library/PlaySessions (Preferences > Play Sessions: on or off,
	///     how many days and how much space they keep), so a problem seen once and hard to reproduce can be looked at
	///     afterwards. Per frame what the Game view's debug overlay shows (frame time, the game's update, the view's render
	///     on the CPU and the GPU, allocations and collections, draw calls, triangles, renderers, lights, objects, updating
	///     components, physics bodies, particles, memory) and more (the swap's wait, the Scene view's render, GC pauses,
	///     methods the JIT compiled, the thread pool, the camera's place, the mouse); as events every console message
	///     (with the frames.csv row of its frame), the player's input, scenes loaded, pauses and steps, the Game view's size,
	///     its GPU passes once a second, hitches and the hitch profiler's reports of them, controllers, an exception that
	///     ends the editor. The main thread only copies numbers into a queue; a <see cref="PlaySessionWriter" /> thread per
	///     session formats and writes them.
	///     <para>
	///         For problems the frame times do not show (2026-12-08: a game seen stuttering at half its speed while every
	///         number recorded was even), per frame also: the game's clock, its fixed steps and their interpolation, the
	///         bodies teleported; the swaps as measured and the refresh the frame pacing knows; where the window's monitor
	///         was scanning when the swap returned and the compositor's clock (<see cref="DisplayTiming" />, Windows); the
	///         hitch profiler's parts of the frame and how late its stall watch woke; the process's and the system's CPU
	///         load and the GPU's memory; the game's own values (<see cref="FrameProbes" />). As events the displays (every
	///         monitor, the window's, vsync, the compositor's rate) when the session starts and whenever they change.
	///     </para>
	///     <para>
	///         Automated runs record only with a preferences file of their own (preferencesfile=), as they save no other
	///         preference.
	///     </para>
	/// </summary>
	internal sealed class PlaySessionRecorder
	{
		#region PublicFields

		/// <summary>Bumped when the project's sessions change (one started, ended, written, deleted): lists read them again.</summary>
		public int Version => version;

		/// <summary>The project's sessions folder (null: no project).</summary>
		public string Root { get; private set; }

		/// <summary>A session records now.</summary>
		public bool IsRecording => current != null;

		/// <summary>The folder being recorded into now, or null.</summary>
		public string CurrentFolder => current?.Folder;

		/// <summary>Why the session that ends next ends, when the editor ends it for a reason of its own (the project closing).</summary>
		public string EndReason;

		/// <summary>The last listing of the project's sessions (<see cref="RequestListing" />), newest first; null before the first.</summary>
		public List<PlaySessionListing> Listing => listing;

		/// <summary>The <see cref="Version" /> the <see cref="Listing" /> was read at.</summary>
		public int ListingVersion => listingVersion;

		/// <summary>Sessions are recorded: the preference, and a preferences file (automated runs without one record nothing).</summary>
		public static bool Enabled => EditorPreferences.ProjectFile != null && EditorPreferences.Project.PlaySessions.Record;

		#endregion

		#region PrivateFields

		// The slow numbers are read four times a second (as the overlay does), the GPU passes and the displays once a second.
		private const double SlowSeconds = 0.25;
		private const double GpuSeconds = 1.0;
		private const double DisplaySeconds = 1.0;

		// The hitch profiler's parts of a frame recorded per row (the names its scopes have).
		private const string PartStart = "Start, UI input";
		private const string PartFixed = "Fixed steps";
		private const string PartPhysics = "Physics2D step";
		private const string PartUpdate = "Update callbacks";
		private const string PartLateUpdate = "LateUpdate callbacks";
		private const string PartEditorUI = "Editor UI";

		private readonly EditorApplication editor;
		private readonly object writersSync = new object();
		private readonly List<PlaySessionWriter> writers = new List<PlaySessionWriter>();
		private volatile PlaySessionWriter current;
		private int version;
		private volatile List<PlaySessionListing> listing;
		private volatile int listingVersion = -1;
		private int maintaining;
		private int listingRunning;

		// The session's clock and rows.
		private long started;
		private long rows;
		private long statsTaken;
		private bool stepped;
		private bool profilerStarted;

		// Paused time.
		private long pausedAt;
		private double pausedSeconds;

		// The runtime's counters at the last row (and at the start, for the totals).
		private TimeSpan gcPause;
		private TimeSpan gcPauseStart;
		private long jitMethods;
		private long jitMethodsStart;
		private TimeSpan jitTime;
		private long processAllocated;
		private long processAllocatedStart;
		private readonly int[] collectionsStart = new int[3];

		// What was last seen of the views.
		private int gameViewFrame;
		private int sceneViewFrame;
		private int viewWidth;
		private int viewHeight;
		private int viewRenderWidth;
		private int viewRenderHeight;
		private int viewCameras;
		private bool inFront = true;

		// The slow numbers.
		private long nextSlow;
		private long nextGpu;
		private int objects;
		private int behaviours;
		private int bodies;
		private int particles;
		private float heapMB;
		private float processMB;
		private int poolThreads;
		private long poolQueue;

		// Hitches: the frame times before this one.
		private readonly float[] recent = new float[32];
		private readonly float[] sorted = new float[32];
		private int recentCount;

		// The frame's input, read before the game's frame ends (Input.EndFrame forgets it) into buffers that do not allocate:
		// the game's update measures its allocations.
		private readonly List<int> keysDown = new List<int>(16);
		private readonly List<int> keysUp = new List<int>(16);
		private int mouseDown;
		private int mouseUp;
		private float wheelX;
		private float wheelY;
		private InputConfiguration actionsConfiguration;
		private int actionsPlayers = -1;
		private string[] actionNames = Array.Empty<string>();
		private int[] actionIds = Array.Empty<int>();
		private InputPlayer[] actionPlayers = Array.Empty<InputPlayer>();
		private float[] actionValues = Array.Empty<float>();
		private float[] actionWritten = Array.Empty<float>();
		private bool actionsSampled;

		// Past what the engine measures: the display and the machine (DisplayTiming), the game's values of the frame, the
		// bodies teleported and the swaps seen so far, the displays' state as last written.
		private readonly DisplayTiming display = new DisplayTiming();
		private readonly Action<long> onPresented;
		private readonly SessionProbe[] probeValues = new SessionProbe[FrameProbes.Capacity];
		private long teleportsSeen;
		private long presentSeen;
		private long compositorFrames;
		private long nextDisplay;
		private int displaySignature;
		private bool displayWritten;
		private float cpuProcess;
		private float cpuSystem;
		private float vramMB;
		private float vramBudgetMB;

		#endregion

		#region Constructors

		public PlaySessionRecorder(EditorApplication editor)
		{
			this.editor = editor;
			onPresented = display.SampleScanLine;
			editor.Log.EntryAdded += OnEntry;
			FrameProfiler.HitchReported += OnHitchReport;
			SceneManager.SceneLoaded += OnSceneLoaded;
			SceneManager.SceneUnloaded += OnSceneUnloaded;
			SceneManager.ActiveSceneChanged += OnActiveSceneChanged;
			InputManager.ControllerConnected += OnControllerConnected;
			InputManager.ControllerDisconnected += OnControllerDisconnected;
			AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
			AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
		}

		#endregion

		#region PublicMethods

		/// <summary>A project opened: its sessions folder, kept within the preferences (on a worker thread).</summary>
		public void ProjectOpened(ProjectInfo project)
		{
			Root = PlaySessionStore.RootOf(project);
			listing = null;
			listingVersion = -1;
			version++;
			MaintainLater();
		}

		public void ProjectClosed()
		{
			End(EndReason ?? "the project closed");
			Root = null;
			listing = null;
			listingVersion = -1;
			version++;
		}

		/// <summary>Play mode starts (before the edit scene goes): a session of <paramref name="scenePath" /> begins recording.</summary>
		public void Begin(string scenePath)
		{
			End(EndReason ?? "a new session started");
			EndReason = null;
			if (!Enabled || Root == null)
			{
				return;
			}

			DateTimeOffset now = DateTimeOffset.Now;
			PlaySessionPreferences preferences = EditorPreferences.Project.PlaySessions;
			if (preferences.HitchReports && !FrameProfiler.Enabled)
			{
				// Only while the session records, its reports into the session alone (the console would get each line as a
				// message); a profiler switched on from outside (LEL_HITCH) stays as it is and logs as asked.
				FrameProfiler.WritesReports = false;
				FrameProfiler.Configure("1", null, null);
				profilerStarted = true;
			}

			SessionHeader header = Header(now, scenePath);
			started = Stopwatch.GetTimestamp();
			Interlocked.Exchange(ref rows, 0);
			statsTaken = editor.GameView.Stats.Taken;
			stepped = false;
			pausedAt = 0;
			pausedSeconds = 0;
			gcPause = gcPauseStart = GC.GetTotalPauseDuration();
			jitMethods = jitMethodsStart = System.Runtime.JitInfo.GetCompiledMethodCount();
			jitTime = System.Runtime.JitInfo.GetCompilationTime();
			processAllocated = processAllocatedStart = GC.GetTotalAllocatedBytes();
			for (int generation = 0; generation < collectionsStart.Length; generation++)
			{
				collectionsStart[generation] = GC.CollectionCount(generation);
			}

			gameViewFrame = editor.GameView.ViewRenderer?.Renderer?.LastFrame.Frame ?? 0;
			sceneViewFrame = editor.SceneView.ViewRenderer?.Renderer?.LastFrame.Frame ?? 0;
			viewWidth = viewHeight = viewRenderWidth = viewRenderHeight = viewCameras = -1;
			inFront = true;
			nextSlow = 0;
			nextGpu = started + (long)(GpuSeconds * Stopwatch.Frequency);
			recentCount = 0;
			ClearInput();
			actionsConfiguration = null;
			actionsPlayers = -1;

			MainWindow window = editor.Window;
			teleportsSeen = Rigidbody2D.Teleports;
			presentSeen = window?.LastPresentTimestamp ?? 0;
			compositorFrames = -1;
			nextDisplay = 0;
			displayWritten = false;
			cpuProcess = cpuSystem = vramMB = vramBudgetMB = float.NaN;
			display.CpuLoad(out _, out _);
			FrameProbes.Clear();
			FrameProbes.Recording = true;
			if (window != null && editor.HasUI)
			{
				// The scan line is read right as each swap returns (a recording only: the window does nothing otherwise).
				window.Presented = onPresented;
			}

			var writer = new PlaySessionWriter(PlaySessionStore.NewFolder(Root, now.LocalDateTime, scenePath), header);
			lock (writersSync)
			{
				writers.RemoveAll(w => w.Finished);
				writers.Add(writer);
			}

			current = writer;
			version++;
		}

		/// <summary>
		///     The game's frame is about to end (before <see cref="Input.EndFrame" />): the keys and buttons pressed and released
		///     in it, and the input actions' values. Allocates nothing (the game's update measures what it allocates).
		/// </summary>
		public void SampleInput()
		{
			if (current == null)
			{
				return;
			}

			foreach (LELEngine.Windowing.Keys key in Input.keysPressed)
			{
				if (keysDown.Count < 64)
				{
					keysDown.Add((int)key);
				}
			}

			foreach (LELEngine.Windowing.Keys key in Input.keysReleased)
			{
				if (keysUp.Count < 64)
				{
					keysUp.Add((int)key);
				}
			}

			for (int button = 0; button < 8; button++)
			{
				if (Input.GetMouseButtonDown((LELEngine.Windowing.MouseButton)button))
				{
					mouseDown |= 1 << button;
				}

				if (Input.GetMouseButtonUp((LELEngine.Windowing.MouseButton)button))
				{
					mouseUp |= 1 << button;
				}
			}

			wheelX += Input.mouseScrollDelta.X;
			wheelY += Input.mouseScrollDelta.Y;
			if (InputManager.Configuration != actionsConfiguration || InputManager.Players.Count != actionsPlayers)
			{
				// Read the next time outside the game's update (it allocates the names once).
				actionsSampled = false;
				return;
			}

			for (int i = 0; i < actionIds.Length; i++)
			{
				actionValues[i] = actionPlayers[i].GetAxis(actionIds[i]);
			}

			actionsSampled = true;
		}

		/// <summary>One frame of the paused game ran (Step): its row is marked as a step.</summary>
		public void Stepped()
		{
			if (current != null)
			{
				stepped = true;
				Note("step");
			}
		}

		/// <summary>The game paused (true) or went on (false).</summary>
		public void Paused(bool paused)
		{
			if (current == null)
			{
				return;
			}

			long now = Stopwatch.GetTimestamp();
			if (paused && pausedAt == 0)
			{
				pausedAt = now;
			}
			else if (!paused && pausedAt != 0)
			{
				pausedSeconds += (now - pausedAt) / (double)Stopwatch.Frequency;
				pausedAt = 0;
			}

			Note(paused ? "paused" : "resumed");
		}

		/// <summary>A change of the session's state worth a line (paused, the scripts reloaded, ...).</summary>
		public void Note(string what, string detail = null)
		{
			Add(new SessionNoteEvent { What = what, Detail = detail });
		}

		/// <summary>
		///     The editor's frame ended (the views rendered, the overlay's sample taken): the frame's row, when the game ran in
		///     it (playing, or a step while paused). <paramref name="gameView" />, <paramref name="sceneView" />: the views'
		///     renderers (null: none).
		/// </summary>
		public void EndFrame(GameViewStats stats, Renderer gameView, Renderer sceneView)
		{
			PlaySessionWriter writer = current;
			if (writer == null)
			{
				FinishedWriters();
				return;
			}

			if (!editor.IsPlaying)
			{
				End(EndReason ?? "play mode ended");
				return;
			}

			if (writer.Failure != null)
			{
				End("writing failed");
				Debug.LogWarning("[Editor] The play session stopped recording: " + writer.Failure + " (" + writer.Folder + ")");
				return;
			}

			long now = Stopwatch.GetTimestamp();
			if (editor.HasUI)
			{
				bool front = EditorFocus.IsInFront(editor.Window);
				if (front != inFront)
				{
					inFront = front;
					Note(front ? "editor in front" : "editor in the background");
				}
			}

			CheckDisplay(now);
			bool step = stepped;
			stepped = false;
			if ((editor.PlayState != PlayState.Playing && !step) || stats.Taken == statsTaken || stats.Count == 0)
			{
				// Paused (no frame of the game), or no sample yet.
				statsTaken = stats.Taken;
				FrameProbes.Clear();
				return;
			}

			statsTaken = stats.Taken;
			int slot = stats.Newest;
			long row = Interlocked.Read(ref rows);
			var frame = new SessionFrame
			{
				Row = row,
				Seconds = (now - started) / (double)Stopwatch.Frequency,
				GameFrame = Time.frameCount,
				Step = step,
				DeltaMs = (float)(Time.deltaTimeD * 1000.0),
				TimeScale = Time.timeScale,
				FrameMs = stats.FrameMs[slot],
				UpdateMs = stats.UpdateMs[slot],
				SwapMs = (float)Time.swapMs,
				AllocatedKB = stats.AllocatedKB[slot],
				Collected = stats.Collections[slot],
				RenderMs = float.NaN,
				GpuMs = float.NaN,
				SceneViewMs = float.NaN,
				DrawCalls = -1,
				IndirectDrawCalls = -1,
				Triangles = -1,
				Opaque = -1,
				Transparent = -1,
				Culled = -1,
				GpuInstances = -1,
				Lights = -1
			};

			// The runtime since the row before.
			TimeSpan pause = GC.GetTotalPauseDuration();
			frame.GcPauseMs = (float)(pause - gcPause).TotalMilliseconds;
			gcPause = pause;
			long methods = System.Runtime.JitInfo.GetCompiledMethodCount();
			TimeSpan compiling = System.Runtime.JitInfo.GetCompilationTime();
			frame.JitMethods = (int)(methods - jitMethods);
			frame.JitMs = (float)(compiling - jitTime).TotalMilliseconds;
			jitMethods = methods;
			jitTime = compiling;
			long allocated = GC.GetTotalAllocatedBytes();
			frame.ProcessAllocatedKB = (allocated - processAllocated) / 1024f;
			processAllocated = allocated;

			// What the Game view drew this frame (as the overlay shows it); nothing when it did not render.
			if (gameView != null && gameView.LastFrame.Frame != gameViewFrame)
			{
				RenderFrameStatistics drawn = gameView.LastFrame;
				gameViewFrame = drawn.Frame;
				frame.RenderMs = (float)drawn.CpuMilliseconds;
				frame.GpuMs = (float)gameView.Profiler.TotalMilliseconds;
				frame.DrawCalls = drawn.DrawCalls;
				frame.IndirectDrawCalls = drawn.IndirectDrawCalls;
				frame.Triangles = drawn.Triangles;
				frame.Opaque = drawn.OpaqueRenderers;
				frame.Transparent = drawn.TransparentRenderers;
				frame.Culled = drawn.CulledRenderers;
				frame.GpuInstances = drawn.GpuInstances;
				frame.Lights = drawn.Lights;
				if (drawn.Width != viewWidth || drawn.Height != viewHeight || drawn.RenderWidth != viewRenderWidth || drawn.RenderHeight != viewRenderHeight || drawn.Cameras != viewCameras)
				{
					viewWidth = drawn.Width;
					viewHeight = drawn.Height;
					viewRenderWidth = drawn.RenderWidth;
					viewRenderHeight = drawn.RenderHeight;
					viewCameras = drawn.Cameras;
					Add(new SessionViewEvent { Width = viewWidth, Height = viewHeight, RenderWidth = viewRenderWidth, RenderHeight = viewRenderHeight, Cameras = viewCameras });
				}

				if (now >= nextGpu)
				{
					nextGpu = now + (long)(GpuSeconds * Stopwatch.Frequency);
					var passes = new List<KeyValuePair<string, double>>(gameView.Profiler.Results);
					if (passes.Count > 0)
					{
						Add(new SessionGpuEvent { Passes = passes.ToArray() });
					}
				}
			}

			// The Scene view renders during play too when it is shown (its cost is in the frame).
			if (sceneView != null && sceneView.LastFrame.Frame != sceneViewFrame)
			{
				sceneViewFrame = sceneView.LastFrame.Frame;
				frame.SceneViewMs = (float)sceneView.LastFrame.CpuMilliseconds;
			}

			RefreshSlowNumbers(now);
			frame.Objects = objects;
			frame.Behaviours = behaviours;
			frame.Bodies = bodies;
			frame.Particles = particles;
			frame.HeapMB = heapMB;
			frame.ProcessMB = processMB;
			frame.PoolThreads = poolThreads;
			frame.PoolQueue = poolQueue;
			Camera camera = SceneManager.MainCamera;
			if (camera != null && camera.gameObject != null)
			{
				LELEngine.Mathematics.Vector3 position = camera.transform.position;
				frame.CameraX = position.X;
				frame.CameraY = position.Y;
				frame.CameraZ = position.Z;
			}
			else
			{
				frame.CameraX = frame.CameraY = frame.CameraZ = float.NaN;
			}

			frame.MouseX = Input.mousePosition.X;
			frame.MouseY = Input.mousePosition.Y;
			FillClockAndDisplay(ref frame);

			// The game's own values of the frame (FrameProbes), queued with it.
			int probeCount = Math.Min(FrameProbes.Count, probeValues.Length);
			for (int i = 0; i < probeCount; i++)
			{
				string name = FrameProbes.Get(i, out Vector4 value, out int components);
				probeValues[i] = new SessionProbe { Name = name, X = value.X, Y = value.Y, Z = value.Z, Components = components };
			}

			frame.ProbeCount = probeCount;
			FrameProbes.Clear();
			writer.Add(frame, probeValues);
			WriteInput();
			DetectHitch(frame);
			Interlocked.Increment(ref rows);
		}

		/// <summary>The session ends: the writer finishes it on its thread (the summary, the files closed).</summary>
		public void End(string reason)
		{
			PlaySessionWriter writer = current;
			if (writer == null)
			{
				return;
			}

			if (pausedAt != 0)
			{
				pausedSeconds += (Stopwatch.GetTimestamp() - pausedAt) / (double)Stopwatch.Frequency;
				pausedAt = 0;
			}

			writer.Add(new SessionNoteEvent { Seconds = Seconds(), Row = Interlocked.Read(ref rows), Frame = Time.frameCount, What = "ended", Detail = reason });
			current = null;
			EndReason = null;
			FrameProbes.Recording = false;
			FrameProbes.Clear();
			if (editor.Window != null && editor.Window.Presented == onPresented)
			{
				editor.Window.Presented = null;
			}

			display.Dispose();
			var totals = new SessionTotals
			{
				Gen0 = GC.CollectionCount(0) - collectionsStart[0],
				Gen1 = GC.CollectionCount(1) - collectionsStart[1],
				Gen2 = GC.CollectionCount(2) - collectionsStart[2],
				AllocatedMB = (GC.GetTotalAllocatedBytes() - processAllocatedStart) / (1024.0 * 1024.0),
				PausedSeconds = pausedSeconds,
				GcPauseMs = (GC.GetTotalPauseDuration() - gcPauseStart).TotalMilliseconds,
				JitMethods = (int)(System.Runtime.JitInfo.GetCompiledMethodCount() - jitMethodsStart)
			};
			writer.End(reason, totals);
			if (profilerStarted)
			{
				profilerStarted = false;
				FrameProfiler.Configure("0", null, null);
				FrameProfiler.WritesReports = true;
			}

			version++;
			Debug.Log("[Editor] Play session recorded: " + writer.Folder);
			MaintainLater();
		}

		/// <summary>The editor closes: the session ends and every writer gets up to <paramref name="milliseconds" /> to finish.</summary>
		public void Shutdown(int milliseconds)
		{
			End(EndReason ?? "the editor closed");
			JoinWriters(milliseconds);
		}

		/// <summary>A folder is being written now (never deleted).</summary>
		public bool InUse(string folder)
		{
			lock (writersSync)
			{
				foreach (PlaySessionWriter writer in writers)
				{
					if (!writer.Finished && string.Equals(writer.Folder, folder, StringComparison.OrdinalIgnoreCase))
					{
						return true;
					}
				}
			}

			return false;
		}

		/// <summary>Reads the project's sessions again on a worker thread (<see cref="Listing" /> when done).</summary>
		public void RequestListing()
		{
			string root = Root;
			if (root == null || Interlocked.Exchange(ref listingRunning, 1) == 1)
			{
				return;
			}

			int at = version;
			Task.Run(() =>
			{
				try
				{
					listing = PlaySessionStore.List(root, InUse);
					listingVersion = at;
				}
				finally
				{
					Interlocked.Exchange(ref listingRunning, 0);
				}
			});
		}

		/// <summary>Deletes every session of the project but the one recording now (worker thread).</summary>
		public void DeleteAll()
		{
			string root = Root;
			if (root == null)
			{
				return;
			}

			Task.Run(() =>
			{
				int deleted = PlaySessionStore.DeleteAll(root, InUse);
				Interlocked.Increment(ref version);
				Console.WriteLine($"[Editor] Deleted {deleted} recorded play session{(deleted == 1 ? "" : "s")} in {root}");
			});
		}

		#endregion

		#region PrivateMethods

		private double Seconds()
		{
			return (Stopwatch.GetTimestamp() - started) / (double)Stopwatch.Frequency;
		}

		/// <summary>Stamped with the session's time, the row of the frame being built and the game's frame; any thread.</summary>
		private void Add(SessionEvent record)
		{
			PlaySessionWriter writer = current;
			if (writer == null)
			{
				return;
			}

			record.Seconds = Seconds();
			record.Row = Interlocked.Read(ref rows);
			record.Frame = Time.frameCount;
			writer.Add(record);
		}

		/// <summary>
		///     The old sessions go (older than the preferences keep them, over their size) and interrupted ones are marked, on
		///     a worker thread; then the ones not sent to the play session server are offered to it (Upload on).
		/// </summary>
		private void MaintainLater()
		{
			string root = Root;
			if (root == null || Interlocked.Exchange(ref maintaining, 1) == 1)
			{
				return;
			}

			// The project's preferences and server as they are now: the worker may run on after the project closed.
			PlaySessionPreferences source = EditorPreferences.Project.PlaySessions;
			var preferences = new PlaySessionPreferences { KeepDays = source.KeepDays, MaxTotalMB = source.MaxTotalMB };
			PlaySessionServer.Settings server = PlaySessionServer.Instance.CurrentServer;
			Task.Run(() =>
			{
				try
				{
					int deleted = PlaySessionStore.Maintain(root, preferences, InUse);
					if (deleted > 0)
					{
						Interlocked.Increment(ref version);
						Console.WriteLine($"[Editor] Deleted {deleted} play session{(deleted == 1 ? "" : "s")} older than {preferences.KeepDays} days"
							+ (preferences.MaxTotalMB > 0 ? $" or over {preferences.MaxTotalMB} MB in all" : "") + $" ({root})");
					}

					// The play session server (Upload on): the sessions not sent yet, the one just ended among them (its
					// writer still finishing it: the sender waits), after the interrupted ones were marked above.
					PlaySessionServer.Instance.OfferPending(root, InUse, preferences.KeepDays, server);
				}
				catch (Exception e)
				{
					Console.WriteLine("[Editor] Cannot clean up the play sessions in " + root + ": " + e.Message);
				}
				finally
				{
					Interlocked.Exchange(ref maintaining, 0);
				}
			});
		}

		/// <summary>Writers that finished since are dropped; the sessions changed (a listing reads them again).</summary>
		private void FinishedWriters()
		{
			lock (writersSync)
			{
				if (writers.Count > 0 && writers.RemoveAll(w => w.Finished) > 0)
				{
					version++;
				}
			}
		}

		private void JoinWriters(int milliseconds)
		{
			PlaySessionWriter[] all;
			lock (writersSync)
			{
				all = writers.ToArray();
			}

			var clock = Stopwatch.StartNew();
			foreach (PlaySessionWriter writer in all)
			{
				writer.Join(Math.Max(0, milliseconds - (int)clock.ElapsedMilliseconds));
			}
		}

		private SessionHeader Header(DateTimeOffset now, string scenePath)
		{
			Assembly assembly = typeof(EditorApplication).Assembly;
			string built = "";
			try
			{
				built = System.IO.File.GetLastWriteTime(assembly.Location).ToString("o", System.Globalization.CultureInfo.InvariantCulture);
			}
			catch (Exception e) when (e is System.IO.IOException || e is ArgumentException || e is NotSupportedException)
			{
			}

			DateTimeOffset processStarted;
			using (Process process = Process.GetCurrentProcess())
			{
				processStarted = new DateTimeOffset(process.StartTime);
			}

			LELEngine.Graphics.DeviceCapabilities caps = LELEngine.Graphics.GraphicsDevice.Current?.Capabilities;
			Assembly game = editor.Scripts?.GameAssembly;
			return new SessionHeader
			{
				Id = Guid.NewGuid().ToString("N"),
				Started = now,
				ProjectName = editor.Project?.Name,
				ProjectPath = editor.Project?.RootPath,
				Scene = scenePath,
				EditorVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? assembly.GetName().Version?.ToString(),
				EditorBuilt = built,
				EditorFolder = AppContext.BaseDirectory,
				ProcessId = Environment.ProcessId,
				ProcessStarted = processStarted,
				CommandLine = Environment.CommandLine,
				Automated = editor.Automated,
				BatchMode = !editor.HasUI,
				ReloadScriptsOnPlay = editor.ReloadScriptsOnPlay,
				MaximizeOnPlay = GameViewPanel.MaximizeOnPlay,
				DebugOverlay = GameViewPanel.ShowOverlay,
				AlwaysRefresh = editor.SceneView.AlwaysRefresh,
				HitchReports = FrameProfiler.Enabled,
				HitchThresholdMs = FrameProfiler.ThresholdMs,
				GameScripts = game != null ? game.GetName().Name + " " + game.ManifestModule.ModuleVersionId : null,
				GraphicsApi = LELEngine.Graphics.GraphicsDevice.CurrentApi.ToString(),
				GpuVendor = caps?.Vendor,
				GpuRenderer = caps?.Renderer,
				GpuDriver = caps?.DriverVersion,
				DiscreteGpu = caps?.DiscreteGpu ?? false,
				SuperSampling = QualitySettings.superSampling,
				FixedDeltaTime = Time.fixedDeltaTimeD,
				MaximumDeltaTime = Time.maximumDeltaTimeD,
				VSync = editor.Window?.VSync.ToString(),
				FramesInFlight = caps?.FramesInFlight ?? 0
			};
		}

		private void RefreshSlowNumbers(long now)
		{
			if (now < nextSlow)
			{
				return;
			}

			nextSlow = now + (long)(SlowSeconds * Stopwatch.Frequency);
			objects = 0;
			behaviours = 0;
			bodies = 0;
			foreach (Scene scene in SceneManager.LoadedScenes)
			{
				objects += scene.GameObjects.Count;
				behaviours += scene.ActiveBehaviours.Count;
				bodies += scene.Physics2DIfCreated?.bodyCount ?? 0;
			}

			particles = 0;
			foreach (LELEngine.VFX.VfxInstance effect in LELEngine.VFX.VfxRuntime.Instances)
			{
				particles += effect.AliveCount;
			}

			heapMB = GC.GetTotalMemory(false) / (1024f * 1024f);
			processMB = Environment.WorkingSet / (1024f * 1024f);
			poolThreads = ThreadPool.ThreadCount;
			poolQueue = ThreadPool.PendingWorkItemCount;
			if (display.CpuLoad(out float own, out float system))
			{
				cpuProcess = own;
				cpuSystem = system;
			}

			if (LELEngine.Graphics.GraphicsDevice.Current is LELEngine.Graphics.Vulkan.VulkanDevice vulkan && vulkan.DeviceMemory(out ulong usage, out ulong budget))
			{
				vramMB = usage / (1024f * 1024f);
				vramBudgetMB = budget / (1024f * 1024f);
			}
		}

		/// <summary>
		///     The row's clock, fixed steps, swaps and display, the hitch profiler's parts and the machine's load (the numbers
		///     a frame time does not show: a stutter the display makes, a body teleported every frame, the machine held up).
		/// </summary>
		private void FillClockAndDisplay(ref SessionFrame frame)
		{
			frame.GameTime = Time.timeD;
			frame.FixedSteps = Time.fixedSteps;
			frame.FixedAlpha = Time.fixedInterpolation;
			long teleports = Rigidbody2D.Teleports;
			frame.Teleports = (int)Math.Clamp(teleports - teleportsSeen, 0, int.MaxValue);
			teleportsSeen = teleports;

			frame.PresentMs = frame.RefreshHz = frame.PacingDebtMs = frame.CompositorHz = frame.CompositorPhase = float.NaN;
			frame.ScanLine = -1;
			frame.ScanVBlank = -1;
			frame.CompositorFrames = -1;
			frame.PresentId = frame.ShownId = frame.ShownRefresh = frame.SyncRefresh = -1;
			frame.SyncMs = float.NaN;
			MainWindow window = editor.Window;
			long presented = window?.LastPresentTimestamp ?? 0;
			bool newPresent = presented != 0 && presented != presentSeen;
			presentSeen = presented;
			if (window != null)
			{
				double interval = window.LastPresentInterval;
				if (newPresent && interval > 0)
				{
					frame.PresentMs = (float)(interval * 1000.0);
				}

				double period = window.Pacing.MeasuredRefreshPeriod;
				frame.RefreshHz = period > 0 ? (float)(1.0 / period) : float.NaN;
				frame.PacingDebtMs = (float)(window.Pacing.Debt * 1000.0);
				if (newPresent && display.ScanTimestamp == presented && display.ScanLine >= 0)
				{
					frame.ScanLine = display.ScanLine;
					frame.ScanVBlank = (sbyte)(display.InVerticalBlank ? 1 : 0);
				}

				// What the display has shown of the presents so far: a swap's return says when a frame was handed over,
				// not whether the screen showed it (a late one can be shown a refresh later, or never). Read here, the
				// frame's render after the swap, not at the swap: read right after the blank, the count of presents shown
				// went up by 0 and by 2 in turn on a calm run (the system counts at the blank too). A call of a few
				// microseconds (3 measured, 10 at the 95th percentile).
				if (newPresent && window.Context != null && window.Context.TryGetPresentStatistics(out LELEngine.Windowing.PresentStatistics shown))
				{
					frame.PresentId = shown.Presented;
					frame.ShownId = shown.Shown;
					frame.ShownRefresh = shown.ShownAtRefresh;
					frame.SyncRefresh = shown.SyncRefresh;
					if (shown.SyncTimestamp != 0)
					{
						frame.SyncMs = (float)((presented - shown.SyncTimestamp) * 1000.0 / Stopwatch.Frequency);
					}
				}
			}

			if (display.ReadCompositor(out CompositorTiming compositor))
			{
				frame.CompositorHz = (float)compositor.RefreshHz;
				frame.CompositorFrames = compositorFrames >= 0 ? (int)Math.Clamp(compositor.Frames - compositorFrames, 0, int.MaxValue) : -1;
				compositorFrames = compositor.Frames;
				if (newPresent && compositor.RefreshPeriod > 0)
				{
					// Where in the compositor's refresh the swap returned (Stopwatch ticks are the QPC's on Windows, as DWM's are).
					double phase = (presented - compositor.VBlank) / (double)compositor.RefreshPeriod;
					frame.CompositorPhase = (float)(phase - Math.Floor(phase));
				}
			}

			frame.StartMs = (float)FrameProfiler.PartMilliseconds(PartStart);
			frame.FixedMs = (float)FrameProfiler.PartMilliseconds(PartFixed);
			frame.PhysicsMs = (float)FrameProfiler.PartMilliseconds(PartPhysics);
			frame.UpdateCallbacksMs = (float)FrameProfiler.PartMilliseconds(PartUpdate);
			frame.LateUpdateMs = (float)FrameProfiler.PartMilliseconds(PartLateUpdate);
			frame.EditorUIMs = editor.HasUI ? (float)FrameProfiler.PartMilliseconds(PartEditorUI) : float.NaN;
			frame.StallMs = (float)FrameProfiler.StallMilliseconds;
			frame.CpuProcessPercent = cpuProcess;
			frame.CpuSystemPercent = cpuSystem;
			frame.VramMB = vramMB;
			frame.VramBudgetMB = vramBudgetMB;
		}

		/// <summary>
		///     Once a second: the scan line follows the monitor the window's middle is on, and the displays are written as an
		///     event when they changed (a monitor's mode or place, the window's place, size or state, vsync, the compositor's
		///     rate) and when the session starts.
		/// </summary>
		private void CheckDisplay(long now)
		{
			if (now < nextDisplay)
			{
				return;
			}

			nextDisplay = now + (long)(DisplaySeconds * Stopwatch.Frequency);
			MainWindow window = editor.Window;
			if (window == null || !editor.HasUI)
			{
				return;
			}

			try
			{
				Vector2i location = window.ClientLocation;
				Vector2i size = window.ClientSize;
				display.FollowMonitorAt(location.X + size.X / 2, location.Y + size.Y / 2);
				GlfwMonitor at = window.MonitorAtCentre();
				display.ReadCompositor(out CompositorTiming compositor);

				// What the event would say, cheaply (the monitors' names are read only when it is written).
				var hash = new HashCode();
				ReadOnlySpan<GlfwMonitor> monitors = Glfw.GetMonitors();
				foreach (GlfwMonitor monitor in monitors)
				{
					GlfwVidMode mode = Glfw.GetVideoMode(monitor);
					Glfw.GetMonitorPos(monitor, out int left, out int top);
					hash.Add(monitor.Handle);
					hash.Add(left);
					hash.Add(top);
					hash.Add(mode.Width);
					hash.Add(mode.Height);
					hash.Add(mode.RefreshRate);
				}

				hash.Add(at.Handle);
				hash.Add(location.X);
				hash.Add(location.Y);
				hash.Add(size.X);
				hash.Add(size.Y);
				hash.Add(window.WindowState);
				hash.Add(window.VSync);
				hash.Add(Math.Round(compositor.RefreshHz, 1));
				string presentation = LELEngine.Graphics.GraphicsDevice.Current?.Capabilities.Presentation ?? "";
				hash.Add(presentation);
				int signature = hash.ToHashCode();
				if (displayWritten && signature == displaySignature)
				{
					return;
				}

				displayWritten = true;
				displaySignature = signature;
				GlfwMonitor primary = Glfw.GetPrimaryMonitor();
				var list = new SessionDisplayEvent.Monitor[monitors.Length];
				for (int i = 0; i < monitors.Length; i++)
				{
					GlfwVidMode mode = Glfw.GetVideoMode(monitors[i]);
					Glfw.GetMonitorPos(monitors[i], out int left, out int top);
					list[i] = new SessionDisplayEvent.Monitor
					{
						Name = Glfw.GetMonitorName(monitors[i]),
						X = left,
						Y = top,
						Width = mode.Width,
						Height = mode.Height,
						RefreshHz = mode.RefreshRate,
						Primary = monitors[i] == primary
					};
				}

				Add(new SessionDisplayEvent
				{
					Monitors = list,
					WindowMonitor = !at.IsNull ? Glfw.GetMonitorName(at) : null,
					WindowMonitorDevice = display.MonitorDevice,
					WindowX = location.X,
					WindowY = location.Y,
					WindowWidth = size.X,
					WindowHeight = size.Y,
					WindowState = window.WindowState.ToString(),
					Focused = EditorFocus.IsInFront(window),
					VSync = window.VSync.ToString(),
					CompositorHz = compositor.RefreshHz,
					Presentation = presentation
				});
			}
			catch (Exception e) when (!(e is OutOfMemoryException))
			{
				// The window system not there (closing): looked at again next second.
			}
		}

		/// <summary>The input read in the frame's update, as an event when anything happened or an action changed.</summary>
		private void WriteInput()
		{
			KeyValuePair<string, float>[] changed = null;
			if (!actionsSampled)
			{
				MapActions();
			}
			else
			{
				int count = 0;
				for (int i = 0; i < actionValues.Length; i++)
				{
					if (Changed(actionValues[i], actionWritten[i]))
					{
						count++;
					}
				}

				if (count > 0)
				{
					changed = new KeyValuePair<string, float>[count];
					count = 0;
					for (int i = 0; i < actionValues.Length; i++)
					{
						if (Changed(actionValues[i], actionWritten[i]))
						{
							changed[count++] = new KeyValuePair<string, float>(actionNames[i], actionValues[i]);
							actionWritten[i] = actionValues[i];
						}
					}
				}
			}

			actionsSampled = false;
			if (keysDown.Count > 0 || keysUp.Count > 0 || mouseDown != 0 || mouseUp != 0 || wheelX != 0f || wheelY != 0f || changed != null)
			{
				Add(new SessionInputEvent
				{
					KeysDown = keysDown.ToArray(),
					KeysUp = keysUp.ToArray(),
					MouseDown = mouseDown,
					MouseUp = mouseUp,
					WheelX = wheelX,
					WheelY = wheelY,
					Actions = changed
				});
			}

			ClearInput();
		}

		// An action's value is written when it moved by a hundredth, or reached (left) rest or a full press.
		private static bool Changed(float value, float written)
		{
			return MathF.Abs(value - written) >= 0.01f || (value != written && (value == 0f || MathF.Abs(value) == 1f));
		}

		/// <summary>The input system's actions per player, named "Player/Action" ("Action" with one player).</summary>
		private void MapActions()
		{
			InputConfiguration configuration = InputManager.Configuration;
			IReadOnlyList<InputPlayer> players = InputManager.Players;
			actionsConfiguration = configuration;
			actionsPlayers = players.Count;
			var names = new List<string>();
			var ids = new List<int>();
			var owners = new List<InputPlayer>();
			if (configuration != null)
			{
				foreach (InputPlayer player in players)
				{
					foreach (InputAction action in configuration.Actions)
					{
						names.Add(players.Count > 1 ? player.Name + "/" + action.Name : action.Name);
						ids.Add(action.Id);
						owners.Add(player);
					}
				}
			}

			actionNames = names.ToArray();
			actionIds = ids.ToArray();
			actionPlayers = owners.ToArray();
			actionValues = new float[actionIds.Length];
			actionWritten = new float[actionIds.Length];
		}

		private void ClearInput()
		{
			keysDown.Clear();
			keysUp.Clear();
			mouseDown = 0;
			mouseUp = 0;
			wheelX = 0f;
			wheelY = 0f;
		}

		/// <summary>
		///     A frame over the hitch profiler's threshold and its factor over the median of the frames before it is a hitch
		///     (the first frames, the scene's start, are always: there is nothing before them).
		/// </summary>
		private void DetectHitch(in SessionFrame frame)
		{
			float median = 0f;
			if (recentCount >= 8)
			{
				int count = Math.Min(recentCount, recent.Length);
				Array.Copy(recent, sorted, count);
				Array.Sort(sorted, 0, count);
				median = sorted[count / 2];
			}

			if (frame.FrameMs > FrameProfiler.ThresholdMs && frame.FrameMs > FrameProfiler.SpikeFactor * median)
			{
				Add(new SessionHitchEvent
				{
					FrameMs = frame.FrameMs,
					MedianMs = median,
					UpdateMs = frame.UpdateMs,
					RenderMs = float.IsNaN(frame.RenderMs) ? 0f : frame.RenderMs,
					GpuMs = float.IsNaN(frame.GpuMs) ? 0f : frame.GpuMs,
					SwapMs = frame.SwapMs,
					GcPauseMs = frame.GcPauseMs,
					Collected = frame.Collected,
					JitMs = frame.JitMs,
					JitMethods = frame.JitMethods
				});
			}

			recent[recentCount % recent.Length] = frame.FrameMs;
			recentCount++;
		}

		// ---------------------------------------------------------------- events of the engine and the runtime

		private void OnEntry(ConsoleEntry entry)
		{
			if (current == null)
			{
				return;
			}

			// Warnings, errors and exceptions with their whole call stack, plain messages with where they were logged.
			bool whole = entry.Type != LogType.Log;
			string stack = entry.StackTrace ?? (entry.File != null ? "   at " + entry.File + ":line " + entry.Line : null);
			if (!whole && stack != null)
			{
				int newline = stack.IndexOf('\n');
				stack = (newline >= 0 ? stack.Substring(0, newline) : stack).Trim();
			}

			Add(new SessionLogEvent { Id = entry.Id, Type = entry.Type, Source = entry.Source, Text = entry.Text, Stack = stack, FirstLineOnly = !whole });
		}

		private void OnHitchReport(string report)
		{
			PlaySessionWriter writer = current;
			if (writer == null)
			{
				return;
			}

			// The profiler reports a frame when it ends, after the frame's row was queued: that row.
			writer.Add(new SessionTextEvent { Seconds = Seconds(), Row = Math.Max(0, Interlocked.Read(ref rows) - 1), Frame = Time.frameCount, What = "hitchReport", Text = report });
		}

		private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
		{
			Add(new SessionSceneEvent { Action = "loaded", Name = scene?.Name, Path = scene?.Path, Mode = mode.ToString() });
		}

		private void OnSceneUnloaded(Scene scene)
		{
			Add(new SessionSceneEvent { Action = "unloaded", Name = scene?.Name, Path = scene?.Path });
		}

		private void OnActiveSceneChanged(Scene before, Scene now)
		{
			Add(new SessionSceneEvent { Action = "active", Name = now?.Name, Path = now?.Path });
		}

		private void OnControllerConnected(Controller controller)
		{
			Add(new SessionControllerEvent { Connected = true, Name = controller.Name, Type = controller.Type.ToString() });
		}

		private void OnControllerDisconnected(Controller controller)
		{
			Add(new SessionControllerEvent { Connected = false, Name = controller.Name, Type = controller.Type.ToString() });
		}

		/// <summary>An exception nobody caught ends the editor: it goes into the session, which is ended and written now.</summary>
		private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
		{
			PlaySessionWriter writer = current;
			if (writer == null)
			{
				return;
			}

			try
			{
				Add(new SessionTextEvent { What = "crash", Text = e.ExceptionObject?.ToString() ?? "(no exception object)" });
				writer.FlushNow();
				End("crashed: " + (e.ExceptionObject?.GetType().Name ?? "an exception nobody caught"));
				writer.Join(3000);
			}
			catch (Exception)
			{
				// The process is ending: nothing more to do.
			}
		}

		private void OnProcessExit(object sender, EventArgs e)
		{
			try
			{
				Shutdown(2000);
			}
			catch (Exception)
			{
			}
		}

		#endregion
	}
}
