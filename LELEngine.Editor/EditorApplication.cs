using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Hexa.NET.ImGui;
using LELEngine.Rendering;
using LELEngine.Serialization;
using LELEngine.Mathematics;
using LELEngine.Windowing;
using NVector2 = System.Numerics.Vector2;

namespace LELEngine.Editor
{
	internal enum PlayState
	{
		Edit,
		Playing,
		Paused
	}

	/// <summary>
	///     The editor: the open project and scene, selection, undo, play mode, the main menu and the docked panels.
	///     Everything runs on the main (GL) thread; script builds run in the background (see
	///     <see cref="ScriptDomain" />).
	/// </summary>
	internal sealed partial class EditorApplication : IDisposable
	{
		#region PublicFields

		public static EditorApplication Instance { get; private set; }

		public MainWindow Window { get; }
		public ProjectInfo Project { get; private set; }
		public Scene Scene => SceneManager.ActiveScene;
		/// <summary>
		///     The selected GameObject; null once it is destroyed (Unity's Selection does the same). The editor is not
		///     null-check woven: before, a selected object a game script destroyed in play mode stayed selected, and the
		///     scene view's gizmos asked it for components (an exception that took a screenshot's capture down).
		///     With several objects selected (<see cref="SelectedObjects" />) it is the active one: the object the inspector
		///     shows and the gizmo sits on. Setting it selects that object alone.
		/// </summary>
		public GameObject Selected
		{
			get
			{
				if (selected != null && selected.dead)
				{
					PruneSelection();
				}

				return selected;
			}
			private set => SetSelection(value);
		}

		private GameObject selected;

		/// <summary>
		///     Asset path of the project file shown in the inspector (when no GameObject is selected); with several files
		///     selected (<see cref="SelectedAssets" />) the active one. Setting it selects that file alone.
		/// </summary>
		public string SelectedAsset
		{
			get => selectedAsset;
			private set
			{
				selectedAsset = value;
				selectedAssets.Clear();
				if (value != null)
				{
					selectedAssets.Add(value);
				}
			}
		}

		private string selectedAsset;

		/// <summary>The GameObject the inspector shows: the selection, or the object the inspector is locked on.</summary>
		public GameObject InspectedObject => inspector.Shown ?? Selected;

		/// <summary>The component's header is unfolded in the inspector (the scene view draws its gizmos then).</summary>
		public bool IsExpandedInInspector(Behaviour component)
		{
			return inspector.IsExpanded(component);
		}
		public bool SceneDirty { get; private set; }
		public PlayState PlayState { get; private set; } = PlayState.Edit;
		public bool IsPlaying => PlayState != PlayState.Edit;

		/// <summary>Play was asked for and starts when the scripts being compiled have built without errors.</summary>
		public bool IsWaitingToPlay => playAfterCompile;

		public UndoStack Undo { get; } = new UndoStack();
		public EditTracker Edits { get; }
		public ConsoleLog Log { get; }

		/// <summary>Records play mode's sessions into the project's Library/PlaySessions (Preferences > Play Sessions).</summary>
		public PlaySessionRecorder Sessions { get; }

		/// <summary>An automated run (<see cref="IsAutomatedRun" />, or batch mode).</summary>
		public bool Automated => automated;

		/// <summary>Edit > Reload Scripts On Play, for the open project.</summary>
		public bool ReloadScriptsOnPlay => reloadScriptsOnPlay;

		public ScriptDomain Scripts { get; private set; }

		/// <summary>Custom inspectors, windows and menu items of the project's editor scripts.</summary>
		public EditorExtensions Extensions { get; }

		/// <summary>The project's unit tests (Tests folders): discovered tests, results, the run in progress.</summary>
		public EditorTests Tests { get; }

		/// <summary>Window > Test Runner.</summary>
		public TestRunnerWindow TestRunner => testRunnerWindow;

		public SceneViewPanel SceneView { get; }
		public GameViewPanel GameView { get; }

		/// <summary>Objects hidden in the scene view (the hierarchy's eye): the user's view, not the scene's data.</summary>
		internal SceneVisibility Visibility { get; }

		/// <summary>The game's keyboard and mouse inside the editor (automation holds keys for the game through it).</summary>
		internal GameInputHost GameInput => gameInput;

		/// <summary>Bumped when asset files were added, removed or renamed (panels re-list).</summary>
		public int AssetsVersion { get; private set; }

		/// <summary>
		///     Bumped on every change of what the views show (edits, undo, scene loads, reloads, assets): views render
		///     on demand (<see cref="ViewRefresh" />).
		/// </summary>
		public int SceneVersion { get; private set; }

		public static string TemplateAssetsPath => Path.Combine(AppContext.BaseDirectory, "Templates", "NewProject", "Assets");

		/// <summary>Why the last project could not be opened (the project chooser shows it), or null.</summary>
		public string OpenError { get; private set; }

		/// <summary>The editor's command line (a new editor process for another project gets it too).</summary>
		private readonly string[] commandLine;

		/// <summary>
		///     The project the editor opens again in a new process once this one has closed (<see cref="RestartEditor" />, or
		///     a project chosen after Close Project that runs on another graphics API than this process's device); null: none.
		/// </summary>
		public static string RestartProject { get; private set; }

		/// <summary>
		///     Closes the editor and starts it again on the open project: a change of the project's graphics API takes
		///     effect (the device is made once per process). Nothing unsaved may be left: what is throws
		///     <see cref="InvalidOperationException" /> with the reason, and the editor stays.
		/// </summary>
		public void RestartEditor()
		{
			if (Project == null || projectLoad != null)
			{
				throw new InvalidOperationException("No project is open.");
			}

			PrepareClose(UnsavedChanges.Refuse);
			RestartProject = Project.RootPath;
			Window.Close();
		}

		/// <summary>A run driven by a script (<see cref="IsAutomatedRun" />): windows open as by default, nothing about them is saved.</summary>
		public bool IsAutomated => automated;

		#endregion

		#region PrivateFields

		private readonly HierarchyPanel hierarchy;
		private readonly InspectorPanel inspector;
		private readonly ProjectPanel projectPanel;
		private readonly ConsolePanel consolePanel;
		private readonly LightingPanel lightingPanel;
		private readonly NavigationPanel navigationPanel;
		private readonly ProjectSettingsWindow projectSettingsWindow;
		private readonly PreferencesWindow preferencesWindow = new PreferencesWindow();
		private readonly VFX.VfxGraphWindow vfxGraphWindow;
		private readonly Animation.AnimatorWindow animatorWindow;
		private readonly Animation.AnimationWindow animationWindow;
		private readonly Animation.TimelineWindow timelineWindow;

		/// <summary>The console's error count Error Pause last saw.</summary>
		private int errorsSeen;
		private readonly InputManagerWindow inputManagerWindow;
		private readonly TestRunnerWindow testRunnerWindow;
		private readonly MeshBakerWindow meshBakerWindow;
		private readonly GameInputHost gameInput;
		private readonly TestHooks testHooks;
		/// <summary>The project's docking layout was there when it was read (else the default docking is built on the first frame).</summary>
		private bool layoutFileExisted;

		private bool layoutBuilt;
		private string lastTitle;

		// Play mode: the edit scene as it was when play started.
		private byte[] playSnapshot;
		private string playScenePath;
		private bool playSceneDirty;

		// Modal dialogs.
		private Action pendingAfterSave;
		private bool openUnsavedPopup;
		private bool openUnsavedToolsPopup;
		private bool toolChangesAnswered;
		private Action pendingAfterTools;
		private bool keepChangesNotSaved;
		private bool openSaveAsPopup;
		private string saveAsPath = "Scenes/NewScene.scene";
		private bool closeConfirmed;

		private FileSystemWatcher assetWatcher;
		private volatile bool assetsChanged;
		private bool uiReloadPending;
		private double assetsChangedAt;

		// Which files the watcher saw written since the last import: the import looks at those, not at the whole project.
		private readonly ChangedAssets changedAssets = new ChangedAssets();

		// Changes made outside the editor (git, Explorer, a text editor): the ProjectSettings folder is watched too, and
		// the stamps of the files the editor read or wrote last tell its own writes from someone else's.
		private FileSystemWatcher settingsWatcher;
		private volatile bool settingsChanged;
		private double settingsChangedAt;
		private FileStamp projectSettingsStamp;
		private FileStamp sceneStamp;

		/// <summary>
		///     The editor is not the application in front (<see cref="EditorFocus" />) and nobody asked for an import
		///     (<see cref="ImportPendingChanges" />, <see cref="ImportChangesNow" />): changes on disk wait (the watchers only note
		///     them) and import together when it comes back, as Unity's Auto Refresh does. Automated and batch runs wait too (never
		///     in front, they import when a command comes): an agent's edits one file after another each started a build there
		///     (the user's correction, 2026-11-19).
		/// </summary>
		public bool ImportsPaused { get; private set; }

		/// <summary>
		///     An import was asked for (a command of the automation, Refresh, a test hook): the editor imports as in front until
		///     nothing of it is left (<see cref="ImportWorkLeft" />: the build and the scene's reload included).
		/// </summary>
		private bool importingOnRequest;

		/// <summary>A test hook wrote a file: the next frame imports it (<see cref="RequestImport" />).</summary>
		private bool importRequested;

		/// <summary>
		///     The open scene's file changed on disk: reloaded when the scene has no unsaved changes, merged otherwise (after
		///     play mode; EditorApplication.SceneMerge.cs).
		/// </summary>
		private bool sceneChangedOnDisk;
		private bool openSceneChangedPopup;

		/// <summary>
		///     An automated run (<see cref="IsAutomatedRun" />): nobody is there to choose a project when it has none, and
		///     the windows open as by default (their saved state is neither read nor written).
		/// </summary>
		private readonly bool automated;

		/// <summary>The project just opened: its windows reopen on the next frame (the UI Builder needs a frame loop).</summary>
		private bool restoreWindowsPending;

		/// <summary>Window > Reset Layout: the default docking is built on the next frame.</summary>
		private bool resetLayoutRequested;

		/// <summary>A window automation brought to the front (<see cref="RequestWindowFocus" />), focused by the next frame.</summary>
		private string pendingFocus;

		// The windows automation addresses beside the panels (see GetPanels).
		private readonly IEditorPanel mainPanel;
		private readonly IEditorPanel uiBuilderPanel;
		private readonly IEditorPanel audioStudioPanel;

		private const double EditorStateCheckInterval = 0.5;

		/// <summary>
		///     The file of the windows' states: the project's UserSettings/Windows.json (null: no project); an automated run
		///     writes only one of its own (windowsfile=path).
		/// </summary>
		private string WindowStatesFile => namedWindowStatesFile ?? (Project != null ? UserSettings.PathOf(Project.RootPath, UserSettings.Windows) : null);

		private bool WindowStatesWritable => !automated || namedWindowStatesFile != null;

		/// <summary>
		///     The scene view's camera and the scripted windows' states are written: the user's own runs, or an automated run
		///     given a state file of its own (editorstatefile=). Before 2026-11-08 automated runs wrote them when closing, and
		///     test runs that placed the camera moved the user's.
		/// </summary>
		private bool EditorStateWritable => !automated || SceneViewPanel.StateFileOverride != null;

		private readonly string namedWindowStatesFile;
		private string savedWindowStates;

		/// <summary>The project's window states as read when it opened or written last (null: none).</summary>
		private WindowStates savedStates;
		private double nextStateCheck;

		/// <summary>The scene open last (saved with the window states, read when the project opens again).</summary>
		private string lastScene;

		/// <summary>Play mode starts with a full reload of the game scripts (clean statics).</summary>
		private bool reloadScriptsOnPlay = true;

		/// <summary>Play was asked for while the scripts compiled: it starts when they have, unless they have errors.</summary>
		private bool playAfterCompile;

		/// <summary>The project that opens, step by step between frames (see <see cref="OpenProject" />); null when none does.</summary>
		private IEnumerator<string> projectLoad;

		/// <summary>
		///     The open project finished loading. Until then nothing of the editor's own state is written (scene camera, open
		///     windows, layout): it is not read yet, and a load that fails or is closed must not replace the user's.
		/// </summary>
		private bool projectReady;

		// What the load does now (shown in its windows and the menu bar), since when, and the time of every step.
		private string loadingStatus;
		private long loadingStatusSince;
		private long projectLoadStart;
		private readonly List<(string Step, double Ms)> projectLoadTimes = new List<(string, double)>();

		// The scripted windows of the last session while the project loads (their types are not loaded yet): empty windows
		// under their own ImGui names and titles, so they stand where the layout docks them until the real ones take over.
		private readonly List<(string Name, string Title)> loadingWindows = new List<(string, string)>();
		private int loadingFramesDrawn;

		// The load's progress bar (Progress): one part per step of OpenProjectSteps (the first step and its seven yields).
		private Progress.Scope loadProgress;
		private int loadStep;
		private const int LoadStepCount = 8;
		private int loadingUpdatesWithoutFrame;

		// The wait for the first frames is timed as a step of its own (it was counted in the assets' step, which runs after it).
		private bool firstFramesTimed;

		// The asset index read on a worker thread while the first frames draw (OpenProjectSteps), and how long it took there.
		private System.Threading.Tasks.Task assetIndexRead;
		private double assetIndexReadMs = -1;

		// The scripts' domain while its start (the build, when the scripts changed) runs on a worker thread from the load's
		// first step; handed over to Scripts at the scripts' step. The build's own time, for the load's summary.
		private ScriptDomain startupScripts;

		// Texture assets load from the bakes builds ship (Library/TextureCache), made by the assets' full import (AssetPreimport).
		private EditorTextureBakes textureBakes;

		// The meshes' distance fields in the Library (DistanceFieldAtlas.Store), made by the assets' full import too.
		private DistanceFieldBaker.Store distanceFields;
		private System.Threading.Tasks.Task<bool> startupScriptsStart;
		private double startupBuildMs = -1;

		/// <summary>
		///     Frames drawn before the load's first step: ImGui docks windows from the layout in the next frame's NewFrame, so
		///     the first frame shows the menu bar and the empty dock space only, the second the windows (measured: frame 1 without
		///     them, frame 2 with them; one more to spare).
		/// </summary>
		private const int LoadingFramesFirst = 3;

		/// <summary>The next update runs the load's next step: the frame just drawn is what shows while it runs (tests).</summary>
		public bool LoadingStepNext => projectLoad != null && loadingFramesDrawn >= LoadingFramesFirst;

		#endregion

		#region Constructors

		/// <summary>
		///     The shader variants a build of the open project would list (<see cref="LELEngine.Shaders.ShaderVariantList" />,
		///     its start scene and build scenes), for <see cref="LELEngine.Shaders.ShaderCompilation" /> in play mode: made on
		///     its first request, again in the next play session.
		/// </summary>
		private LELEngine.Shaders.ShaderVariantSet CollectBuildShaderVariants()
		{
			if (Project == null)
			{
				return null;
			}

			var watch = System.Diagnostics.Stopwatch.StartNew();
			var scenes = new List<string>(Project.BuildScenes);
			if (!string.IsNullOrEmpty(Project.StartScene) && !scenes.Contains(Project.StartScene))
			{
				scenes.Insert(0, Project.StartScene);
			}

			LELEngine.Shaders.ShaderVariantSet set = BuildDependencies.Collect(Project, scenes).CollectShaderVariants();
			Console.WriteLine($"[Editor] The build's shader variants listed for play mode: {set.Variants.Count} in {watch.ElapsedMilliseconds} ms");
			return set;
		}

		/// <param name="hasUI">False in batch mode: the editor runs without drawing (see <see cref="HasUI" />).</param>
		public EditorApplication(MainWindow window, string layoutFile, string[] args, bool hasUI = true)
		{
			Instance = this;
			Window = window;
			HasUI = hasUI;
			commandLine = args;
			// Play mode's ShaderCompilation compiles the variants a build of the project would list.
			LELEngine.Shaders.ShaderCompilation.EditorVariants = CollectBuildShaderVariants;
			mainPanel = new Automation.MainWindowPanel(this);
			uiBuilderPanel = new Automation.UIBuilderPanel(this);
			audioStudioPanel = new Automation.AudioStudioPanel(this);
			// Batch mode is automated too: the user's window states and recent projects stay as they are.
			automated = !hasUI || IsAutomatedRun(args);
			namedWindowStatesFile = GetValue(args, "windowsfile");
			SceneViewPanel.StateFileOverride = GetValue(args, "editorstatefile");
			Edits = new EditTracker(this);
			Extensions = new EditorExtensions(this);
			Tests = new EditorTests(this);
			Log = ConsoleLog.Install();
			// The shader import's errors are sticky errors of the Console (those its project's preimport found before the
			// Console existed too), until their shaders import clean.
			ShaderImport.ErrorsChanged += ShowShaderImportErrors;
			ShowShaderImportErrors();
			Sessions = new PlaySessionRecorder(this);
			// The audio device opens on its own thread; the project's audio and its banks follow when a project opens.
			LELEngine.Audio.AudioSystem.Initialize(new LELEngine.Audio.AudioSettings());
			layoutFileExisted = File.Exists(layoutFile);

			Visibility = new SceneVisibility(this);
			hierarchy = new HierarchyPanel(this);
			inspector = new InspectorPanel(this);
			SceneView = new SceneViewPanel(this);
			GameView = new GameViewPanel(this);
			projectPanel = new ProjectPanel(this);
			consolePanel = new ConsolePanel(this);
			lightingPanel = new LightingPanel(this);
			navigationPanel = new NavigationPanel(this);
			projectSettingsWindow = new ProjectSettingsWindow(this);
			vfxGraphWindow = new VFX.VfxGraphWindow(this);
			animatorWindow = new Animation.AnimatorWindow(this);
			animationWindow = new Animation.AnimationWindow(this);
			timelineWindow = new Animation.TimelineWindow(this);
			inputManagerWindow = new InputManagerWindow(this);
			testRunnerWindow = new TestRunnerWindow(this);
			meshBakerWindow = new MeshBakerWindow(this);

			gameInput = new GameInputHost(GameWindowOfSystem, () => PlayState == PlayState.Playing && GameView.HasInputFocus, GameImageOrigin);
			Input.Host = gameInput;
			if (window.Controller != null)
			{
				window.Controller.KeyPressFilter = UIReceivesKeyPress;
				window.Controller.TextInputFilter = () => !GameHasKeyboard;
			}

			Navigation.NavMesh.NavMeshChanged += NotifySceneChanged;
			TextureAssets.TextureReplaced += OnTextureReplaced;

			// The editor keeps its assets loaded across scenes (views, inspectors and thumbnails use them); scripts
			// loading scenes in play mode change the active scene.
			SceneManager.Lifecycle = SceneLifecycle.Edit;
			SceneManager.ReleaseUnusedAssets = false;
			SceneManager.ActiveSceneChanged += OnActiveSceneChanged;
			// The game's input from every window of the editor's UI: the main one and those of windows taken out of it (the
			// Game window may be one of them).
			SubscribeGameInput(window);
			if (window.Controller != null)
			{
				window.Controller.WindowAttached += SubscribeGameInput;
				window.Controller.WindowDetached += UnsubscribeGameInput;
			}

			UIElements.UIRuntime.GetClipboard = () => window.ClipboardString;
			UIElements.UIRuntime.SetClipboard = text => window.ClipboardString = text;

			// The window always edits a project: project=folder (the project chooser passes it) opens it;
			// newproject=parent;name creates it first when missing (automated runs). Without one the chooser comes back.
			try
			{
				string newProject = GetValue(args, "newproject");
				if (newProject != null)
				{
					string[] parts = newProject.Split(';');
					string root = Path.Combine(parts[0], parts.Length > 1 ? parts[1] : "NewProject");
					if (!ProjectInfo.IsProjectFolder(root))
					{
						Directory.CreateDirectory(parts[0]);
						ProjectInfo.Create(parts[0], Path.GetFileName(root), TemplateAssetsPath);
					}

					OpenProject(root);
				}

				string projectArgument = ProjectArgument(args);
				if (Project == null && projectArgument != null)
				{
					if (ProjectInfo.IsProjectFolder(projectArgument))
					{
						OpenProject(projectArgument);
					}
					else
					{
						OpenError = "Not a LELEngine project folder (no ProjectSettings/Project.json): " + projectArgument;
					}
				}
			}
			catch (Exception e)
			{
				Debug.LogException(e);
				OpenError = "Cannot open the project: " + e.Message;
				if (Project != null)
				{
					CloseProject();
				}
			}

			testHooks = new TestHooks(this, args);
		}

		#endregion

		#region PublicMethods

		// ---------------------------------------------------------------- frame

		public void Update(float deltaTime)
		{
			EditorPreferences.Update();
			if (projectLoad != null)
			{
				// One step of the project's load per frame; the frame it ends in goes on as any other, so the windows it restores
				// draw at once in the places of their stand-ins.
				UpdateProjectLoad();
				if (projectLoad != null || Project == null)
				{
					return;
				}
			}

			if (Project == null)
			{
				ChooseProject();
				return;
			}

			// Error Pause: an error or exception since the last frame pauses the game before its next frame.
			if (Log.ErrorsLogged != errorsSeen)
			{
				errorsSeen = Log.ErrorsLogged;
				if (PlayState == PlayState.Playing && EditorPreferences.Current.Console.ErrorPause)
				{
					TogglePause();
					Debug.Log("[Editor] Paused on an error (Console > Error Pause)");
				}
			}

			if (restoreWindowsPending)
			{
				restoreWindowsPending = false;
				RestoreWindowStates();
			}

			// The GI method changes in edit mode only (Project Settings, undo, a reload from disk); play mode keeps the
			// method it started with.
			Lighting.AllowGIMethodChange = PlayState == PlayState.Edit;

			// Changes on disk (assets, settings, the scene, scripts) import only while the editor is in front: reverting files one
			// by one in git or an IDE imported every step (builds, scene reloads, merges of half the change).
			if (importRequested)
			{
				importRequested = false;
				ImportChangesNow();
			}

			UpdateImportsPaused();
			// Textures whose bake the background finished load from it now.
			textureBakes?.Update();
			// Force Reserialize All Assets writes files over frames: what it writes is read once it is done.
			UpdateReserialize();
			if (!ImportsPaused && reserializer == null)
			{
				RefreshAssetsIfChanged();
				RefreshSettingsIfChanged();
				ReloadSceneIfChangedOnDisk();
			}

			Scripts?.Update(!ImportsPaused);
			// A tests-only build leaves the current UI alive. A game build consumes the
			// pending UI changes during the domain swap, before the scene is restored.
			if (!ImportsPaused && UIReloadReady)
			{
				ReloadUI();
				NotifySceneChanged();
			}
			if (playAfterCompile && (Scripts == null || !Scripts.IsCompiling))
			{
				playAfterCompile = false;
				EnterPlayMode();
			}

			testHooks.Update();
			UpdatePrefabStage();
			Edits.UpdateSaves();
			UpdateEditorState();
			if (PlayState == PlayState.Edit)
			{
				// Resources.LoadAsync requests and code awaiting on the main thread advance in edit mode too (editor
				// scripts, [ExecuteAlways] components); play mode advances them with the scenes.
				SceneManager.UpdateResourceLoads();
			}

			// The project's unit tests run a little per frame (edit mode only; play mode aborts a run).
			Tests.Update();
			// The edit scene back once a run that left it has ended (EditorApplication.Tests.cs).
			UpdateSceneLeftForTests();

			Scene scene = Scene;
			if (scene == null || PlayState == PlayState.Paused)
			{
				return;
			}

			// The game's frame on the CPU and what it allocated, for the Game view's debug overlay.
			GameView.Stats.BeginUpdate();
			if (PlayState == PlayState.Playing)
			{
				// Background scene loads advance, then every loaded scene runs (scripts may load more). What the frame
				// logs is the game's (the console tells it from the editor's).
				ConsoleLog.BeginGame();
				try
				{
					Input.BeginFrame();
					SceneManager.Update();
					// The game's time step (paced and scaled, Window.NextDeltaTime), as the player runs it: the same step
					// the scripts read from Time.deltaTime.
					SceneManager.UpdateScenes(Time.deltaTime);
					// The frame's keys and actions for the play session's record, before the input forgets them.
					Sessions.SampleInput();
					Input.EndFrame();
				}
				finally
				{
					ConsoleLog.EndGame();
				}
			}
			else
			{
				// Edit mode: only [ExecuteAlways] components run.
				scene.Update(deltaTime);
			}

			GameView.Stats.EndUpdate();
		}

		public void DrawUI()
		{
			DrawUI(false);
			if (Window.Controller?.TakeDroppedFiles() != null && Project != null)
			{
				// No window of the UI took them.
				Debug.LogWarning("[Editor] Files are imported by dropping them on the Project window (on a folder there, or on its file list for the folder shown).");
			}
		}

		/// <summary>
		///     The editor's UI into the current ImGui context. <paramref name="capture" />: a capture of the whole main window
		///     (<see cref="Automation.WindowCapture" />) draws the menu bar, the dock space and every open window, and nothing
		///     with an effect beyond the image (title, audio, shortcuts, script windows' Update, edits, deferred actions,
		///     focus requests, modal dialogs); a capture context without a saved layout gets the default one.
		/// </summary>
		internal void DrawUI(bool capture)
		{
			if (!capture)
			{
				UpdateTitle();
				UpdateAudio();
			}

			if (Project == null)
			{
				// Hidden while the project chooser is up (see ChooseProject).
				return;
			}

			// The project loads over frames (see OpenProject): the windows draw as they are, without what is not loaded yet.
			bool loading = projectLoad != null;
			if (!capture && !loading)
			{
				HandleShortcuts();
			}

			DrawMainMenu();

			uint dockspace = ImGui.DockSpaceOverViewport();
			if (capture)
			{
				if (Automation.WindowCapture.LayoutMissing)
				{
					BuildDefaultLayout(dockspace);
				}
			}
			else if (!layoutBuilt || resetLayoutRequested)
			{
				layoutBuilt = true;
				if (!layoutFileExisted || resetLayoutRequested)
				{
					BuildDefaultLayout(dockspace);
				}

				resetLayoutRequested = false;
			}

			if (!capture && !loading && testHooks.PendingDock is (string window, string target))
			{
				testHooks.PendingDock = null;
				DockInto(window, target);
			}

			// While the project loads every window but the console takes no input (all it would act on is still loading).
			if (loading)
			{
				BeginLoadingInputLock();
			}

			// A maximized window alone over the dock space (the Scene window's Maximize, the Game window's Maximize On Play);
			// the others are not drawn (script windows keep their Update), their docked places stay as they are. Play gives a
			// maximized Scene window back to the layout (EnterPlayMode); maximized during play, it covers the Game window.
			bool sceneMaximized = !capture && !loading && SceneView.Open && SceneView.Maximized;
			bool gameMaximized = !capture && !loading && !sceneMaximized && GameView.Maximized;
			string maximized = sceneMaximized ? "Scene" : gameMaximized ? "Game" : null;
			if (!capture && maximized != maximizedWindow)
			{
				// Back from a maximized window: every window appears again and ImGui gives each the focus in drawing order, so
				// the last one of a dock (Console) would bring its tab over the one in front before; dropped as at start. The
				// restored Scene window then takes the focus (its tab to the front, keys to the view), or the Game window when
				// Play restored it.
				if (maximizedWindow != null && maximized == null)
				{
					startupFocusFrames = Math.Max(startupFocusFrames, 2);
					focusAfterRestore = maximizedWindow == "Scene" ? restoreFocusTo ?? "Scene" : null;
				}

				restoreFocusTo = null;
				maximizedWindow = maximized;
			}

			if (sceneMaximized)
			{
				GameView.Hide();
				SceneView.Draw();
			}
			else if (gameMaximized)
			{
				SceneView.Hide();
				GameView.Draw();
			}

			if (maximized != null)
			{
				Extensions.UpdateWindows(false);
				Extensions.EndFrame();
				Edits.Flush();
				RunDeferred();
				DrawModals();
				return;
			}

			hierarchy.Draw();
			SceneView.Draw();
			GameView.Draw();
			inspector.Draw();
			lightingPanel.Draw();
			navigationPanel.Draw();
			projectPanel.Draw();
			if (loading)
			{
				EndLoadingInputLock();
			}

			consolePanel.Draw();
			if (loading)
			{
				BeginLoadingInputLock();
			}

			projectSettingsWindow.Draw();
			preferencesWindow.Draw();
			vfxGraphWindow.Draw();
			animatorWindow.Draw();
			animationWindow.Draw();
			timelineWindow.Draw();
			inputManagerWindow.Draw();
			testRunnerWindow.Draw();
			meshBakerWindow.Draw();
			if (loading)
			{
				DrawLoadingScriptWindows();
				EndLoadingInputLock();
				EndLoadingFrame(capture);
				return;
			}

			if (capture)
			{
				Extensions.DrawWindowsForCapture();
				ObjectPicker.Draw(this);
				return;
			}

			Extensions.DrawWindows();
			ObjectPicker.Draw(this);
			Extensions.EndFrame();
			Edits.Flush();
			RunDeferred();

			// ImGui focuses every window when it appears, so at the start each one took the focus in drawing order, and the last
			// one docked with others (Console) brought its tab to the front over the one the layout saved (the user's report,
			// 2026-11-08: Project behind Console after every start). The windows the start opens keep no focus; requests below
			// (automation, the windows' own) still apply.
			if (startupFocusFrames > 0)
			{
				DropAppearingFocus();
			}

			// After the last dropped frame: a focus given earlier would be dropped again by the next one.
			if (focusAfterRestore != null && startupFocusFrames == 0)
			{
				ImGui.SetWindowFocus(focusAfterRestore);
				focusAfterRestore = null;
			}

			if (testHooks.PendingFocus != null)
			{
				ImGui.SetWindowFocus(testHooks.PendingFocus);
				testHooks.PendingFocus = null;
			}

			if (pendingFocus != null)
			{
				ImGui.SetWindowFocus(pendingFocus);
				pendingFocus = null;
			}

			DrawModals();
			TrackFrontTabs();
		}

		/// <summary>The windows in front in their docks (or floating and open) at the last frame, '|'-separated (tests).</summary>
		public string FrontTabs => frontTabs;

		/// <summary>Every docked window of the main context: submitted this frame, its dock, front or not, the dock's selected tab (tests).</summary>
		public string DescribeDocks()
		{
			var text = new System.Text.StringBuilder();
			foreach (IEditorPanel panel in GetPanels())
			{
				if (panel.IsWholeContext || string.IsNullOrEmpty(panel.ImGuiName) || panel.Owner != Window?.Controller)
				{
					continue;
				}

				ImGuiWindowPtr window = ImGuiP.FindWindowByName(panel.ImGuiName);
				if (window.IsNull)
				{
					text.Append(panel.ImGuiName).Append(": none; ");
					continue;
				}

				ImGuiDockNodePtr node = window.DockNode;
				text.Append(panel.ImGuiName).Append(window.Active ? " active" : " inactive")
					.Append($" dock {(node.IsNull ? 0u : node.ID):X} tab {window.TabId:X}")
					.Append(window.DockTabIsVisible ? " front" : "")
					.Append(node.IsNull ? "" : $" node-selected {node.SelectedTabId:X}")
					.Append(node.IsNull || node.TabBar.IsNull ? "" : $" bar-selected {node.TabBar.SelectedTabId:X} next {node.TabBar.NextSelectedTabId:X}")
					.Append("; ");
			}

			return text.ToString();
		}

		// The docked windows whose tab is in front, last frame; when they changed and when the change is written.
		private string frontTabs;
		private double frontTabsChangedAt = -1.0;

		// UI frames left in which the focus windows took by appearing is dropped (set when a project opens).
		private int startupFocusFrames;

		// The window maximized last frame ("Scene", "Game" or null), the one to focus once the windows are back, and the
		// one the next restore of the Scene window focuses instead of it (Play: the Game window).
		private string maximizedWindow;
		private string focusAfterRestore;
		private string restoreFocusTo;

		/// <summary>
		///     The end of a frame in which windows appeared that nobody opened (a project's start, the windows back from a
		///     maximized one): the focus each took by appearing goes, and what it left behind. Dear ImGui remembers in which
		///     order windows had the focus and gives it to the last one whenever what has it goes away (a menu, a popup or a
		///     window closed, the editor in front again), bringing that window's tab to the front; after a start the last was
		///     the window drawn last, a tab nobody had chosen (the user's report, 2026-12-20: the Test Runner coming to the
		///     front at random). The tabs in front rank above the hidden ones now, and a hidden one does not count as the
		///     dock's last shown either (what Dear ImGui puts in front when the front one is taken out).
		/// </summary>
		private unsafe void DropAppearingFocus()
		{
			startupFocusFrames--;
			ImGui.SetWindowFocus((string)null);

			ref ImVector<ImGuiWindowPtr> order = ref ImGui.GetCurrentContext().WindowsFocusOrder;
			var front = new List<ImGuiWindowPtr>();
			for (int i = 0; i < order.Size; i++)
			{
				ImGuiWindowPtr window = order.Data[i];
				if (!window.Active || !window.DockIsActive)
				{
					continue;
				}

				if (window.DockTabIsVisible)
				{
					front.Add(window);
					continue;
				}

				ImGuiDockNodePtr node = window.DockNode;
				if (node.IsNull || node.TabBar.IsNull)
				{
					continue;
				}

				ref ImVector<ImGuiTabItem> tabs = ref node.TabBar.Tabs;
				for (int t = 0; t < tabs.Size; t++)
				{
					if (tabs.Data[t].ID == window.TabId)
					{
						tabs.Data[t].LastFrameSelected = -1;
					}
				}
			}

			// In the order they had among themselves.
			foreach (ImGuiWindowPtr window in front)
			{
				ImGuiP.BringWindowToFocusFront(window);
			}
		}

		/// <summary>
		///     The layout records each dock's front tab (Console or Inspector where both share a place), but ImGui writes the
		///     layout on its own only when a window moves or resizes, so a tab brought to the front was lost at the next start
		///     (the user's report, 2026-11-08). When the set of front windows changes, the layout is written half a second
		///     later, once no button is held.
		/// </summary>
		private void TrackFrontTabs()
		{
			var front = new System.Text.StringBuilder();
			foreach (IEditorPanel panel in GetPanels())
			{
				// Windows of this ImGui context only (OS windows of their own and the main window as a whole have no name here).
				if (panel.IsWholeContext || string.IsNullOrEmpty(panel.ImGuiName) || panel.Owner != Window?.Controller)
				{
					continue;
				}

				ImGuiWindowPtr window = ImGuiP.FindWindowByName(panel.ImGuiName);
				if (!window.IsNull && window.Active && (window.DockIsActive ? window.DockTabIsVisible : !window.Collapsed))
				{
					front.Append(panel.ImGuiName).Append('|');
				}
			}

			string now = front.ToString();
			double time = ImGui.GetTime();
			if (frontTabs == null)
			{
				frontTabs = now;
			}
			else if (now != frontTabs)
			{
				frontTabs = now;
				frontTabsChangedAt = time;
			}

			if (frontTabsChangedAt >= 0.0 && time - frontTabsChangedAt > 0.5 && !ImGui.IsAnyMouseDown())
			{
				frontTabsChangedAt = -1.0;
				Window?.Controller?.SaveLayout();
			}
		}

		/// <summary>
		///     Batch mode: what a UI frame does besides drawing (audio callbacks, the script windows' Update and the menu items
		///     they queued, the end of edits, deferred actions). Called once per tick after <see cref="Update" />.
		/// </summary>
		public void FrameWithoutUI()
		{
			if (Project == null)
			{
				return;
			}

			UpdateAudio();
			Extensions.UpdateWindows(false);
			Extensions.EndFrame();
			Edits.Flush();
			RunDeferred();
			// The Game view's debug overlay samples every frame without UI too (captures of the window show it).
			if (projectLoad == null)
			{
				GameView.Stats.EndFrame(GameView.ViewRenderer?.Renderer);
				Sessions.EndFrame(GameView.Stats, GameView.ViewRenderer?.Renderer, SceneView.ViewRenderer?.Renderer);
			}
		}

		/// <summary>
		///     The editor has work in flight: a script build (or one waiting), changed assets or settings not refreshed yet, a
		///     scene or resource loading in the background. Automation waits for this to end (<see cref="EditorAutomation.WaitForIdle" />).
		/// </summary>
		/// <remarks>Changes on disk waiting for the editor to come to the front (<see cref="ImportsPaused" />) are not work in flight.</remarks>
		public bool IsBusy => Project != null && (projectLoad != null || reserializer != null || Scripts != null && (Scripts.HasWorkInFlight || !ImportsPaused && Scripts.WaitsForBuild)
			|| !ImportsPaused && (assetsChanged || settingsChanged || SceneReloadWaiting || UIReloadReady) || restoreWindowsPending || SceneManager.PendingLoads.Count > 0 || Tests.IsRunning);

		/// <summary>A project is opening: its windows stand empty until the load's steps are done (see <see cref="OpenProject" />).</summary>
		public bool IsLoadingProject => projectLoad != null;

		/// <summary>What the project's load does now ("Compiling scripts"); null when no project loads.</summary>
		public string LoadingStatus => loadingStatus;

		/// <summary>
		///     The open project's assets are read (<see cref="AssetDatabase" /> holds this project's, not the one before): windows
		///     listing or resolving assets draw their content from here on while the project loads.
		/// </summary>
		public bool AssetsReady { get; private set; }

		/// <summary>The window comes to the front on the next frame (its ImGui name).</summary>
		public void RequestWindowFocus(string imguiName)
		{
			pendingFocus = imguiName;
		}

		/// <summary>
		///     Every window automation knows (<see cref="IEditorPanel" />): the main window as a whole ("Editor"), the docked
		///     panels, the editor scripts' open windows and the windows with an OS window of their own.
		/// </summary>
		public IReadOnlyList<IEditorPanel> GetPanels()
		{
			var panels = new List<IEditorPanel>
			{
				mainPanel, hierarchy, SceneView, GameView, inspector, projectPanel, consolePanel, lightingPanel, navigationPanel,
				projectSettingsWindow, preferencesWindow, vfxGraphWindow, animatorWindow, animationWindow, timelineWindow, inputManagerWindow, testRunnerWindow, meshBakerWindow, uiBuilderPanel, audioStudioPanel
			};
			panels.AddRange(Extensions.OpenWindowPanels());
			return panels;
		}

		/// <summary>
		///     The editor draws its UI every frame (a window on screen). False in batch mode: nothing is drawn but the windows
		///     captured on request (<see cref="Automation.WindowCapture" />).
		/// </summary>
		public bool HasUI { get; }

		/// <summary>
		///     Renders the visible views that need it (after the UI was built, before it is drawn): every frame while the
		///     game plays and with "Always Refresh"; otherwise on changes (<see cref="ViewRefresh" />), while a cloud is
		///     still being made or settling, and in the frames a script asked for (<see cref="Application.RequestRepaint" />).
		///     Nothing else keeps an idle editor rendering: what only moves by itself (effects, animated materials, UI
		///     transitions, [ExecuteAlways] scripts) moves on screen with Always Refresh, or asks.
		/// </summary>
		public void RenderViews()
		{
			// Taken every frame, also while nothing can render: a request is for the frames after it, not for later.
			bool asked = Application.TakeRepaintRequest();
			if (Project == null || projectLoad != null)
			{
				return;
			}

			bool continuous = PlayState == PlayState.Playing || SceneView.AlwaysRefresh || asked || LELEngine.Volumetrics.VolumetricRuntime.NeedsRefresh;
			SceneView.Render(continuous);
			GameView.Render(continuous);
			DebugDraw.Clear();
			GameView.Stats.EndFrame(GameView.ViewRenderer?.Renderer);
			// The frame's row of the play session (the overlay's sample just taken, the views' statistics).
			Sessions.EndFrame(GameView.Stats, GameView.ViewRenderer?.Renderer, SceneView.ViewRenderer?.Renderer);
		}

		/// <summary>A view must render on its next frame(s) whatever changed.</summary>
		public void NotifySceneChanged()
		{
			SceneVersion++;
		}

		/// <summary>The next close does not ask about unsaved changes (automated runs).</summary>
		public void DiscardChangesOnClose()
		{
			closeConfirmed = true;
		}

		/// <summary>Window close request: false while unsaved changes wait for an answer.</summary>
		public bool RequestClose()
		{
			// The tools with a Save of their own first: their changes go with the editor, whatever the scene's answer.
			bool answered = toolChangesAnswered;
			toolChangesAnswered = false;
			if (!closeConfirmed && !answered && UnsavedToolFiles().Count > 0)
			{
				ConfirmToolChanges(() =>
				{
					toolChangesAnswered = true;
					Window.Close();
				});
				return false;
			}

			if (!closeConfirmed && Stage != null && !IsPlaying)
			{
				if (SceneDirty && !Stage.AutoSave)
				{
					ConfirmLeaveStage(() =>
					{
						LeaveAllStages(null);
						Window.Close();
					});
					return false;
				}

				// Saved (automatically) and back to the scene, whose own changes are asked about below.
				LeaveAllStages(null);
			}

			if (closeConfirmed || Project == null || !SceneDirty || IsPlaying)
			{
				SaveEditorState();
				return true;
			}

			ConfirmDiscard(() =>
			{
				closeConfirmed = true;
				Window.Close();
			});
			return false;
		}

		// ---------------------------------------------------------------- projects

		/// <summary>
		///     No project (File > Close Project, or it could not be opened): the editor's window hides and the project
		///     chooser shows in its own window until a project opens; then the editor's window comes back with it. Its
		///     GL context stays, so the engine's caches (shaders, geometry) stay valid. Closing the chooser quits.
		/// </summary>
		private void ChooseProject()
		{
			if (automated)
			{
				Debug.LogError("[Editor] No project to open: " + (OpenError ?? "none given"));
				closeConfirmed = true;
				Window.Close();
				return;
			}

			// The windows taken out of the editor's go with it (they come back with their windows' next draw).
			Window.Controller?.Viewports?.CloseWindows();
			Window.IsVisible = false;
			while (Project == null)
			{
				string chosen = LauncherWindow.Choose(OpenError);
				// The chooser had its own GL and ImGui contexts current.
				Window.MakeEditorCurrent();
				if (chosen == null)
				{
					closeConfirmed = true;
					Window.Close();
					return;
				}

				OpenError = null;
				if (ProjectGraphicsApi.NeedsNewProcess(ProjectGraphicsApi.Of(chosen), commandLine))
				{
					// Its graphics API is not this process's device's: the project opens in a new editor once this one closed.
					RestartProject = chosen;
					closeConfirmed = true;
					Window.Close();
					return;
				}

				try
				{
					// The project's full import while the editor's window is still hidden, its bar a small window of its own shown
					// at once (as at the editor's start, MainWindow.Create), with its own preferences (its cache server).
					OpenProjectPreferences(chosen);
					AssetPreimport.BeforeOpen(chosen);
					OpenProject(chosen);
				}
				catch (Exception e)
				{
					Debug.LogException(e);
					OpenError = "Cannot open the project: " + e.Message;
					if (Project != null)
					{
						CloseProject();
					}
				}
			}

			Window.IsVisible = true;
			Window.Focus();
		}

		/// <summary>
		///     Opens a project. With a UI the editor's windows show at once and the project loads in steps between frames
		///     (<see cref="OpenProjectSteps" />): until it is there they stand empty where the layout docks them, with the step
		///     in their middle (<see cref="DrawLoadingUI" />), the console shows the load's messages, and automation waits. The
		///     user's ask (2026-11-09): the editor's windows first, the heavy loading (assets, scripts, the scene) after; before,
		///     the window stayed blank until the scene was open. Batch mode loads it at once. The project's files are read and
		///     its first step runs here, so their errors are the caller's; a later step's error closes the project and logs it.
		/// </summary>
		public void OpenProject(string root)
		{
			ProjectInfo project = ProjectInfo.Load(root);
			CloseProject();

			projectLoad = OpenProjectSteps(project);
			// The progress bar over the window while the steps run (one part of the bar each).
			loadProgress?.Dispose();
			loadProgress = Progress.Begin("Opening " + project.Name);
			loadStep = 0;
			projectLoadStart = System.Diagnostics.Stopwatch.GetTimestamp();
			projectLoadTimes.Clear();
			loadingFramesDrawn = 0;
			loadingUpdatesWithoutFrame = 0;
			firstFramesTimed = false;
			assetIndexReadMs = -1;
			startupBuildMs = -1;
			loadingStatus = null;
			SetLoadingStatus("Opening the project");
			AdvanceProjectLoad(!HasUI);
		}

		/// <summary>
		///     The project's docking layout in the window (its UserSettings/Layout.ini): the one the window was made with for
		///     the project it opened first, another project's in its place after File > Close Project (the default docking
		///     where the project has none). layoutfile= keeps the run's own for every project.
		/// </summary>
		private void UseProjectLayout(ProjectInfo project)
		{
			ImGuiController controller = Window?.Controller;
			if (controller == null || ImGuiController.LayoutFileOverride != null)
			{
				return;
			}

			string layout = UserSettings.PathOf(project.RootPath, UserSettings.Layout);
			if (string.Equals(Path.GetFullPath(layout), Path.GetFullPath(controller.LayoutFile), StringComparison.OrdinalIgnoreCase))
			{
				return;
			}

			layoutFileExisted = controller.UseLayout(layout);
			layoutBuilt = false;
		}

		/// <summary>
		///     A project's user settings (made from the old shared files when it has none: <see cref="UserSettings.Seed" />) and
		///     preferences, before anything of it asks them (its import asks the library cache server).
		/// </summary>
		private void OpenProjectPreferences(string root)
		{
			UserSettings.Seed(root, automated);
			EditorPreferences.OpenProject(root);
		}

		/// <summary>The windows' toggles of the project's preferences, into the windows that exist for every project.</summary>
		private void ReadWindowToggles()
		{
			animationWindow.ReadToggles();
			animatorWindow.ReadToggles();
			timelineWindow.ReadToggles();
			meshBakerWindow.ReadToggles();
		}

		/// <summary>The steps of <see cref="OpenProject" />: each yields what the next one does (shown while it runs).</summary>
		private IEnumerator<string> OpenProjectSteps(ProjectInfo project)
		{
			Project = project;
			// The user's own state of the project, in its UserSettings (never committed): a project without one starts from what
			// the editor kept for every project before. Its preferences (play sessions, the cache server, the windows'
			// toggles) and docking layout first: what follows reads them.
			OpenProjectPreferences(project.RootPath);
			ReadWindowToggles();
			UseProjectLayout(project);
			// The project's shader binaries: its Library's (ShaderImport compiles them as the assets import), before anything
			// of the project builds a program. Batch editors keep none.
			if (HasUI)
			{
				ShaderImport.UseProjectCache(project);
			}

			// Its recorded play sessions: the old ones go, the ones an editor never ended are marked (a worker thread).
			Sessions.ProjectOpened(project);
			// Edit > Reload Scripts On Play, the scene open last (the user's, with the windows open: UserSettings/Windows.json).
			WindowStates states = WindowStates.Load(WindowStatesFile);
			savedStates = states;
			lastScene = states?.LastScene;
			reloadScriptsOnPlay = states == null || states.ReloadScriptsOnPlay;
			// Physics and lighting quality of the project; projects from before the file get it with the defaults.
			project.LoadProjectSettings();
			projectSettingsStamp = FileStamp.Of(project.ProjectSettingsFile);
			// The scripted windows open last time (they come back once their scripts load) and the windows that stand in for
			// all of them meanwhile; the windows the start opens keep no focus (see DrawUI).
			Extensions.LoadOpenWindows(project);
			PrepareLoadingWindows(states);
			startupFocusFrames = 4;
			// The asset index (every meta file, missing ones made) is read on a worker thread while the first frames draw: it
			// needs no GL, and nothing reads the database before AssetsReady (a call that does waits on its lock).
			string assetsPath = project.AssetsPath;
			assetIndexRead = System.Threading.Tasks.Task.Run(() =>
			{
				long start = System.Diagnostics.Stopwatch.GetTimestamp();
				AssetDatabase.Initialize(assetsPath, true);
				assetIndexReadMs = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
			});
			// The scripts' build (when they changed since the last one) starts now too, on a worker thread: it reads only the
			// project's files, and its process compiles while the first frames, the assets, the models and the views load
			// (before, it started after them). The domain is handed over at the scripts' step; nothing reads it before.
			var scripts = new ScriptDomain(this, project);
			startupScripts = scripts;
			startupScriptsStart = System.Threading.Tasks.Task.Run(() => scripts.StartStartupBuild());
			yield return "Reading the assets";

			WaitForAssetIndex(true);
			AssetsReady = true;
			ModelAssets.CacheFolder = project.ModelCachePath;
			// The static batches' meshes (play mode's, a build's) are files of the Library, read by their asset paths.
			AssetDatabase.StaticBatchFolder = StaticBatchCache.FolderOf(project);
			AssetThumbnails.CacheFolder = project.ThumbnailCachePath;
			// Textures as a build bakes them (BC7, their levels made; Library/TextureCache): the memory and the texels of the game.
			textureBakes = new EditorTextureBakes(project);
			TextureAssets.BakeSource = textureBakes;
			// Made clouds (Library/VolumeCache): read instead of made again, written after the editor made one. Before the scene
			// is read: its volumetric objects start reading their files as they are read.
			LELEngine.Volumetrics.VolumeCache.Writable = true;
			LELEngine.Volumetrics.VolumeCache.Folder = project.VolumeCachePath;
			// The GI's mesh distance fields (Library/DistanceFieldCache, the cache builds bake into): read instead of built
			// by brute force in every session, written when a view builds one.
			distanceFields = new DistanceFieldBaker.Store(project);
			LELEngine.Rendering.DistanceField.DistanceFieldAtlas.Store = distanceFields;
			yield return "Importing assets";

			// The preimport (the user's ask, 2026-11-25): every asset's full import (models, images baked as builds ship them,
			// the meshes' distance fields) is in the Library before the project loads on. Made before the editor's window showed
			// (AssetPreimport.BeforeOpen, its bar a small window of its own); here for the runs that skip that (hidden ones,
			// batch editors: models only), with the Library complete only a look. While it works here the progress bar is its
			// own ("Importing assets", not a part of the load's), the windows drawing under it.
			var preimport = CreatePreimport(null, false, true);
			if (!AssetPreimport.TakeImported(project.RootPath))
			{
				preimport.FindWork();
			}

			if (preimport.HasWork)
			{
				loadProgress?.Dispose();
				loadProgress = null;
				foreach (bool _ in preimport.Run("Importing assets", HasUI))
				{
					yield return "Importing assets";
				}

				loadProgress = Progress.Begin("Opening " + project.Name);
				loadProgress.Report(loadStep - 1, LoadStepCount, loadingStatus);
			}

			// What play mode keeps between runs (PlayerPrefs, remapped controls) is the project's, in its PersistentData
			// folder, not the built game's (the user's local app data).
			LELEngine.Application.persistentDataPath = project.PersistentDataPath;
			yield return "Loading the audio";

			OpenProjectAudio(project);
			if (!automated)
			{
				// Test projects stay out of the user's list.
				RecentProjects.Add(project.RootPath);
			}

			Debug.Log($"[Editor] Opened project {project.Name} ({project.RootPath})");
			yield return "Preparing the views";

			GameView.EnsureRenderer();
			SceneView.EnsureRenderer();
			Game.Renderer = GameView.ViewRenderer.Renderer;
			SceneView.LoadState(project);

			assetWatcher = new FileSystemWatcher(project.AssetsPath) { IncludeSubdirectories = true };
			// Files made, deleted or moved (and events lost: too many at once) are not followed one by one: the import
			// looks at the whole project. A file written is noted by its path: the import looks at what its kind asks for.
			assetWatcher.Created += (s, e) => OnAssetsChanged(null);
			assetWatcher.Deleted += (s, e) => OnAssetsChanged(null);
			assetWatcher.Renamed += (s, e) => OnAssetsChanged(null);
			assetWatcher.Error += (s, e) => OnAssetsChanged(null);
			assetWatcher.Changed += (s, e) => OnAssetsChanged(e.FullPath);
			assetWatcher.EnableRaisingEvents = true;

			// Project.json and ProjectSettings.asset (git checkouts, edits in a text editor).
			Directory.CreateDirectory(project.SettingsPath);
			settingsWatcher = new FileSystemWatcher(project.SettingsPath);
			settingsWatcher.Created += (s, e) => OnSettingsChanged();
			settingsWatcher.Renamed += (s, e) => OnSettingsChanged();
			settingsWatcher.Changed += (s, e) => OnSettingsChanged();
			settingsWatcher.Deleted += (s, e) => OnSettingsChanged();
			settingsWatcher.EnableRaisingEvents = true;
			yield return "Loading the scripts";

			// The domain whose start (and build) began in the first step.
			Scripts = startupScripts;
			startupScripts = null;
			if (WaitForScriptsStart(true))
			{
				// The scripts compile in a process of their own; the window keeps drawing meanwhile (batch mode waits), and the
				// scene opens with their types.
				while (Scripts.StartupBuildRunning)
				{
					if (!HasUI)
					{
						Scripts.WaitForStartupBuild();
						continue;
					}

					yield return "Compiling scripts";
				}

				startupBuildMs = Scripts.LastBuildMilliseconds;
				Scripts.FinishStartup();
			}
			else
			{
				Scripts.LoadCurrentAssemblies();
			}

			// The windows as they were (not in automated runs: they get the default ones, unless given a windows file of their
			// own, windowsfile=, which then starts like the user's editor).
			restoreWindowsPending = WindowStatesWritable;
			// The docks keep the front tabs the layout saved (see DrawUI).
			startupFocusFrames = 4;

			string scenePath = lastScene ?? project.StartScene;
			bool sceneExists = scenePath != null && File.Exists(AssetDatabase.ToAbsolute(scenePath));
			yield return sceneExists ? "Opening " + scenePath : "Creating a scene";

			if (sceneExists)
			{
				OpenSceneNow(scenePath);
			}
			else
			{
				NewSceneNow();
				if (AssetDatabase.GetAllAssetPaths(SceneSerializer.Extension).Count == 0)
				{
					SaveSceneTo(project.StartScene);
				}
			}
		}

		// Every frame while a project loads: its next step, once the windows have been drawn (the first step, the assets, would
		// otherwise run before the first frame; a minimized window draws none, so not for long). An error ends the load: the
		// project closes, and the next frame shows the project chooser with it (an automated run ends), as when the project's
		// files cannot be read.
		private void UpdateProjectLoad()
		{
			if (loadingFramesDrawn < LoadingFramesFirst && ++loadingUpdatesWithoutFrame < 10)
			{
				return;
			}

			if (!firstFramesTimed)
			{
				// The window's first frames (ImGui's start, the windows drawn the first time) as a step of their own in the
				// summary, so the next step's time is that step's alone.
				firstFramesTimed = true;
				long now = System.Diagnostics.Stopwatch.GetTimestamp();
				projectLoadTimes.Add(("First frames", System.Diagnostics.Stopwatch.GetElapsedTime(loadingStatusSince, now).TotalMilliseconds));
				loadingStatusSince = now;
			}

			try
			{
				AdvanceProjectLoad(false);
			}
			catch (Exception e)
			{
				Debug.LogException(e);
				OpenError = "Cannot open the project: " + e.Message;
				if (Project != null)
				{
					CloseProject();
				}
			}
		}

		// Runs the load's next step (all of them with allSteps); the last one finishes the load. An exception ends the load
		// and goes to the caller.
		private void AdvanceProjectLoad(bool allSteps)
		{
			try
			{
				do
				{
					if (!projectLoad.MoveNext())
					{
						EndProjectLoad(true);
						return;
					}

					SetLoadingStatus(projectLoad.Current);
				}
				while (allSteps);
			}
			catch
			{
				EndProjectLoad(false);
				throw;
			}
		}

		// The step the load is at; the time of the one before it is recorded (the frames drawn meanwhile included).
		private void SetLoadingStatus(string status)
		{
			if (status == loadingStatus)
			{
				return;
			}

			long now = System.Diagnostics.Stopwatch.GetTimestamp();
			if (loadingStatus != null)
			{
				projectLoadTimes.Add((loadingStatus, System.Diagnostics.Stopwatch.GetElapsedTime(loadingStatusSince, now).TotalMilliseconds));
			}

			loadingStatus = status;
			loadingStatusSince = now;
			if (status != null && loadProgress != null)
			{
				loadProgress.Report(Math.Min(loadStep++, LoadStepCount - 1), LoadStepCount, status);
			}
		}

		// Waits for the asset index read on a worker thread (OpenProjectSteps). With rethrow its error is the load's step's;
		// without (a load that ends early), the read only has to be over before anything else initializes the database.
		private void WaitForAssetIndex(bool rethrow)
		{
			System.Threading.Tasks.Task read = assetIndexRead;
			assetIndexRead = null;
			if (read == null)
			{
				return;
			}

			if (rethrow)
			{
				read.GetAwaiter().GetResult();
				return;
			}

			try
			{
				read.Wait();
			}
			catch (AggregateException)
			{
				// The load ended anyway; its error does not matter any more.
			}
		}

		// Waits for the scripts' start begun in the load's first step: true when it started their build. With rethrow its error
		// is the scripts' step's; without (a load that ends early) only its end matters (the domain is dropped after).
		private bool WaitForScriptsStart(bool rethrow)
		{
			System.Threading.Tasks.Task<bool> start = startupScriptsStart;
			startupScriptsStart = null;
			if (start == null)
			{
				return false;
			}

			if (rethrow)
			{
				return start.GetAwaiter().GetResult();
			}

			try
			{
				start.Wait();
			}
			catch (AggregateException)
			{
				// The load ended anyway.
			}

			return false;
		}

		private void EndProjectLoad(bool completed)
		{
			IEnumerator<string> load = projectLoad;
			projectLoad = null;
			loadProgress?.Dispose();
			loadProgress = null;
			WaitForAssetIndex(false);
			// A load that ended before its scripts' step: the domain started in its first step loaded nothing (its watcher stops).
			WaitForScriptsStart(false);
			startupScripts?.DropUnloaded();
			startupScripts = null;
			if (completed)
			{
				SetLoadingStatus(null);
				projectReady = true;
				var steps = new System.Text.StringBuilder();
				foreach ((string step, double ms) in projectLoadTimes)
				{
					steps.Append(steps.Length > 0 ? ", " : "").Append(step).Append(' ').Append(ms.ToString("F0")).Append(" ms");
				}

				// The asset index's own time on its worker thread (the step's time is only the wait for what was left of it).
				string assetIndex = assetIndexReadMs >= 0 ? $"; asset index read in {assetIndexReadMs:F0} ms on a worker thread" : "";
				// The same for the scripts' build, started in the first step ("Compiling scripts" is what was left of it).
				string scriptsBuild = startupBuildMs >= 0 ? $"; scripts compiled in {startupBuildMs:F0} ms beside the load" : "";
				Debug.Log($"[Editor] Project {Project?.Name} loaded in {System.Diagnostics.Stopwatch.GetElapsedTime(projectLoadStart).TotalMilliseconds:F0} ms{(HasUI ? ", its windows up meanwhile" : "")} ({steps}{assetIndex}{scriptsBuild})");
			}

			loadingStatus = null;
			loadingWindows.Clear();
			load?.Dispose();
		}

		/// <summary>
		///     The windows that show while the project loads: the built-in ones open as the user left them (Windows.json; the
		///     same flags <see cref="RestoreWindowStates" /> sets, which also gives the document windows their documents once the
		///     project is there; without it or in automated runs they stay as they start), and stand-ins for the scripted windows
		///     of the last session, whose types load with the scripts.
		/// </summary>
		private void PrepareLoadingWindows(WindowStates states)
		{
			loadingWindows.Clear();
			loadingWindows.AddRange(Extensions.SavedWindowNames());
			if (!WindowStatesWritable || states == null)
			{
				return;
			}

			bool Saved(string name, bool fallback) => states.Open.TryGetValue(name, out bool open) ? open : fallback;
			SceneView.Open = Saved("Scene", true);
			GameView.Open = Saved("Game", true);
			hierarchy.Open = Saved("Hierarchy", true);
			inspector.Open = Saved("Inspector", true);
			projectPanel.Open = Saved("Project", true);
			consolePanel.Open = Saved("Console", true);
			lightingPanel.Open = Saved("Lighting", true);
			navigationPanel.Open = Saved("Navigation", false);
			inputManagerWindow.Open = Saved("Input Manager", false);
			testRunnerWindow.Open = Saved("Test Runner", false);
			meshBakerWindow.Open = Saved("Mesh Baker", false);
			vfxGraphWindow.Open = Saved("VFX Graph", false);
			animatorWindow.Open = Saved("Animator", false);
			animationWindow.Open = Saved("Animation", false);
			timelineWindow.Open = Saved("Timeline", false);
			if (Saved("Project Settings", false))
			{
				projectSettingsWindow.Restore(Enum.TryParse(states.ProjectSettingsTab, out ProjectSettingsWindow.Tab tab) ? tab : ProjectSettingsWindow.Tab.Lighting);
			}
		}

		/// <summary>
		///     While the project loads every window but the console draws without taking input: what it would act on is still
		///     loading. ImGui's disabled state (windows begun inside it are disabled too) at full strength, so the windows look as
		///     they will; the menus are dimmed (see <see cref="DrawMainMenu" />).
		/// </summary>
		private static void BeginLoadingInputLock()
		{
			ImGui.PushStyleVar(ImGuiStyleVar.DisabledAlpha, 1f);
			ImGui.BeginDisabled();
		}

		private static void EndLoadingInputLock()
		{
			ImGui.EndDisabled();
			ImGui.PopStyleVar();
		}

		/// <summary>The status while the project loads: "Project: step... (N s)".</summary>
		private string LoadingText()
		{
			double seconds = System.Diagnostics.Stopwatch.GetElapsedTime(loadingStatusSince).TotalSeconds;
			return $"{Project?.Name}: {loadingStatus ?? "Loading"}" + new string('.', 1 + (int)(ImGui.GetTime() * 3.0) % 3).PadRight(3) + (seconds >= 2.0 ? $" ({seconds:F0} s)" : "");
		}

		/// <summary>The scripted windows while their scripts load: empty, under their own ImGui names and titles.</summary>
		private void DrawLoadingScriptWindows()
		{
			foreach ((string name, string title) in loadingWindows)
			{
				ImGui.SetNextWindowSize(new NVector2(420f, 320f), ImGuiCond.FirstUseEver);
				ImGui.Begin(title + name);
				ImGui.End();
			}
		}

		// The end of a UI frame while the project loads: the frames the load waits for before its first step, and the focus
		// the windows took by appearing dropped (see startupFocusFrames).
		private void EndLoadingFrame(bool capture)
		{
			if (capture)
			{
				return;
			}

			loadingFramesDrawn++;
			if (startupFocusFrames > 0)
			{
				DropAppearingFocus();
			}
		}

		public void CloseProject()
		{
			if (Project == null)
			{
				return;
			}

			SaveEditorState();
			// A load in progress ends here (the window closed, or another project opens); nothing of it is saved.
			EndProjectLoad(false);
			projectReady = false;
			AssetsReady = false;
			if (IsPlaying)
			{
				Sessions.EndReason ??= "the project closed";
				ExitPlayMode();
			}

			Sessions.ProjectClosed();

			// Edit mode scripts and editor tools write PlayerPrefs too.
			PlayerPrefs.Save();
			stageFrames.Clear();
			SceneManager.UnloadAll(true);
			PrefabCache.Clear();
			Scripts?.Dispose();
			Scripts = null;
			playAfterCompile = false;
			Extensions.Reset();
			assetWatcher?.Dispose();
			assetWatcher = null;
			assetsChanged = false;
			uiReloadPending = false;
			changedAssets.Clear();
			settingsWatcher?.Dispose();
			settingsWatcher = null;
			settingsChanged = false;
			sceneChangedOnDisk = false;
			sceneFileBase = null;
			pendingMerge = null;
			Selected = null;
			SelectedAsset = null;
			AssetInspectors.Deselected();
			ObjectPicker.Reset();
			DragAndDrop.Clear();
			CollectionDrawers.Reset();
			AssetThumbnails.Clear();
			Automation.WindowCapture.ReleaseViews();
			vfxGraphWindow.Reset();
			animatorWindow.Reset();
			animationWindow.Reset();
			timelineWindow.Reset();
			Tests.Reset();
			testRunnerWindow.Reset();
			meshBakerWindow.Reset();
			Undo.Clear();
			Edits.Cancel();
			ScriptableObjectAssets.UnloadAll();
			InternalStorage.Clear();
			ModelAssets.CacheFolder = null;
			AssetDatabase.StaticBatchFolder = null;
			AssetThumbnails.CacheFolder = null;
			textureBakes?.Close();
			textureBakes = null;
			TextureAssets.BakeSource = null;
			LELEngine.Volumetrics.VolumeCache.Folder = null;
			LELEngine.Volumetrics.VolumeCache.Clear();
			LELEngine.Rendering.DistanceField.DistanceFieldAtlas.Store = null;
			distanceFields = null;
			// Audio: the studio closes with the project, every bank and clip goes.
			audioStudio?.Dispose();
			audioStudio = null;
			LELEngine.Audio.AudioSystem.StopAll();
			foreach (LELEngine.Audio.LoadedBank bank in new List<LELEngine.Audio.LoadedBank>(LELEngine.Audio.AudioSystem.LoadedBanks))
			{
				LELEngine.Audio.AudioSystem.UnloadBank(bank.Name);
			}

			LELEngine.Audio.AudioSystem.UseProject(null);
			LELEngine.Audio.AudioProject.Close();
			LELEngine.Audio.AudioClip.ClearCache();
			ProjectSettings.Use(null);
			// The project's preferences (saved) go: the next project's servers and toggles are its own.
			EditorPreferences.CloseProject();
			savedStates = null;
			savedWindowStates = null;
			Project = null;
		}

		/// <summary>
		///     The project's audio, part of every project (ProjectSettings/Audio.lelaudio; the defaults until the Audio
		///     Studio saves it), opens with the project. A project from before that kept an audio project in Assets: the
		///     .lelaudio file moves to its place first.
		/// </summary>
		private void OpenProjectAudio(ProjectInfo project)
		{
			string file = Path.Combine(project.SettingsPath, LELEngine.Audio.AudioProject.FileName);
			MoveAudioProjectOutOfAssets(file);
			LELEngine.Audio.AudioProject.Open(file);
			OpenAudioProjectForEditor();
		}

		/// <summary>
		///     A project made before audio was part of every project kept it as a .lelaudio asset (chosen in Project
		///     Settings > Audio, or the only one): with no audio document of its own yet, the first one moves to
		///     <paramref name="file" /> (its meta file goes; nothing referenced the asset itself, emitters store event ids).
		/// </summary>
		private static void MoveAudioProjectOutOfAssets(string file)
		{
			if (File.Exists(file))
			{
				return;
			}

			List<string> found = AssetDatabase.GetAllAssetPaths(LELEngine.Audio.AudioProject.Extension);
			if (found.Count == 0)
			{
				return;
			}

			string from = found[0];
			try
			{
				Directory.CreateDirectory(Path.GetDirectoryName(file));
				File.Move(AssetDatabase.ToAbsolute(from), file);
				string meta = AssetDatabase.ToAbsolute(from) + ".meta";
				if (File.Exists(meta))
				{
					File.Delete(meta);
				}

				AssetDatabase.Refresh(true);
				Debug.Log($"[Audio] The audio is part of the project now: {from} moved to ProjectSettings/{LELEngine.Audio.AudioProject.FileName}");
				if (found.Count > 1)
				{
					Debug.LogWarning("[Audio] Other audio projects stay in Assets, unused: " + string.Join(", ", found.GetRange(1, found.Count - 1)));
				}
			}
			catch (Exception e)
			{
				Debug.LogError($"[Audio] Cannot move {from} to ProjectSettings/{LELEngine.Audio.AudioProject.FileName}: {e.Message}");
			}
		}

		/// <summary>
		///     Makes the project's audio (<see cref="LELEngine.Audio.AudioProject.Current" />) the audio system's source and
		///     loads every bank of it, so events play in the editor (play mode, inspector previews, the studio).
		/// </summary>
		private void OpenAudioProjectForEditor()
		{
			LELEngine.Audio.AudioProject project = LELEngine.Audio.AudioProject.Current;
			if (LELEngine.Audio.AudioSystem.SourceProject != project)
			{
				foreach (LELEngine.Audio.LoadedBank bank in new List<LELEngine.Audio.LoadedBank>(LELEngine.Audio.AudioSystem.LoadedBanks))
				{
					LELEngine.Audio.AudioSystem.UnloadBank(bank.Name);
				}

				LELEngine.Audio.AudioSystem.UseProject(project);
				if (project != null)
				{
					foreach (LELEngine.Audio.AudioBank bank in project.Banks)
					{
						LELEngine.Audio.AudioSystem.LoadBank(bank.Name);
					}
				}
			}

			LELEngine.Audio.AudioSystem.ApplySettings(ProjectSettings.Current.Audio);
		}

		/// <summary>Per frame: the listener (the scene camera outside play mode) and the audio system's callbacks.</summary>
		private void UpdateAudio()
		{
			if (!LELEngine.Audio.AudioSystem.IsInitialized)
			{
				return;
			}

			if (Project != null && PlayState != PlayState.Playing)
			{
				LELEngine.Audio.AudioSystem.SetListener(SceneView.CameraPosition, SceneView.CameraForward, Vector3.UnitY, Vector3.Zero);
			}

			LELEngine.Audio.AudioSystem.Update();
		}

		/// <summary>
		///     A script loaded or unloaded scenes in play mode (the editor's own scene changes come through
		///     <see cref="ReplaceScene" />): the views drop their GI caches and a selected object that is gone is deselected.
		/// </summary>
		private void OnActiveSceneChanged(Scene previous, Scene next)
		{
			if (!IsPlaying)
			{
				return;
			}

			SceneView.InvalidateCaches();
			GameView.InvalidateCaches();
			// Objects the game destroyed or unloaded with their scene are not selected any more.
			PruneSelection(true);

			NotifySceneChanged();
		}

		/// <summary>A reimport replaced a texture object (its shape changed): materials holding the old one take the new one.</summary>
		private static void OnTextureReplaced(string path, Texture old, Texture replacement)
		{
			bool skyCached;
			Shaders.Material sky = Lighting.Environment?.Skybox;
			lock (InternalStorage.Sync)
			{
				foreach (Shaders.Material material in InternalStorage.Materials.Values)
				{
					foreach (Shaders.MaterialProperty property in material.Properties)
					{
						if (property is Shaders.TextureProperty texture && ReferenceEquals(texture.value, old))
						{
							texture.value = replacement;
						}
					}
				}

				skyCached = sky != null && InternalStorage.Materials.ContainsValue(sky);
			}

			if (sky != null && !skyCached)
			{
				foreach (Shaders.MaterialProperty property in sky.Properties)
				{
					if (property is Shaders.TextureProperty texture && ReferenceEquals(texture.value, old))
					{
						texture.value = replacement;
					}
				}
			}
		}

		// ---------------------------------------------------------------- scenes

		public void NewScene()
		{
			LeaveAllStages(() => ConfirmDiscard(NewSceneNow));
		}

		public void OpenScene(string assetPath)
		{
			LeaveAllStages(() => ConfirmDiscard(() => OpenSceneNow(assetPath)));
		}

		public void SaveScene()
		{
			if (IsPlaying)
			{
				Debug.LogWarning("[Editor] Exit play mode to save the scene.");
				return;
			}

			if (Stage != null)
			{
				// Prefab mode: Ctrl+S saves the prefab.
				SavePrefabStage();
				return;
			}

			if (string.IsNullOrEmpty(Scene?.Path))
			{
				openSaveAsPopup = true;
				return;
			}

			SaveSceneTo(Scene.Path);
		}

		public void SaveSceneAs()
		{
			if (Scene != null && Stage == null)
			{
				saveAsPath = Scene.Path ?? "Scenes/" + Scene.Name + SceneSerializer.Extension;
				openSaveAsPopup = true;
			}
		}

		/// <summary>Replaces the active scene (unloading the old one) and starts its lifecycle.</summary>
		public void ReplaceScene(Scene scene, bool playing)
		{
			ulong[] selected = CaptureSelection();
			Edits.Cancel();
			// Drags and open collection rows may point into the old scene.
			DragAndDrop.Clear();
			CollectionDrawers.Reset();
			// Every scene goes: play mode may have loaded more (additively, DontDestroyOnLoad, in the background).
			SceneManager.UnloadAll(true);
			// The prefab stage's light went with its scene: a reference kept to it held that scene, and with it the old
			// scripts through every reload (AimStageLight makes it again in a stage).
			stageLight = null;
			SceneManager.SetActiveScene(scene);
			scene?.StartLifecycle(playing);
			SceneView.InvalidateCaches();
			GameView.InvalidateCaches();
			NotifySceneChanged();
			RestoreSelection(scene, selected);
		}

		/// <summary>Reloads the scene from a snapshot (undo of structural changes), keeping its path.</summary>
		public void RestoreSnapshot(byte[] snapshot, ulong[] selection)
		{
			string path = Scene?.Path;
			Scene scene = SceneSerializer.LoadFromBytes(snapshot);
			scene.Path = path;
			ReplaceScene(scene, IsPlaying);
			RestoreSelection(scene, selection);
			MarkDirty();
		}

		// ---------------------------------------------------------------- editing

		public void Select(GameObject go)
		{
			if (Selected != go)
			{
				Edits.Commit();
			}

			Selected = go;
			if (go != null && SelectedAsset != null)
			{
				SelectedAsset = null;
				AssetInspectors.Deselected();
			}
		}

		/// <summary>Nothing selected: the inspector clears (a click on an empty area of the hierarchy or the project panel).</summary>
		public void ClearSelection()
		{
			SelectAsset(null);
		}

		/// <summary>
		///     Deletes asset files and folders (<see cref="AssetDatabase.DeleteAsset" />: with their meta files, to the Recycle
		///     Bin on Windows). Not in play mode, not the open scene or a prefab open for editing (nor a folder holding them).
		///     The selection and the project's settings that named them (start scene, build scenes, input configuration)
		///     let go of them. Returns the errors, one per asset not deleted (empty when all were).
		/// </summary>
		public List<string> DeleteAssets(IEnumerable<string> assetPaths)
		{
			var errors = new List<string>();
			if (IsPlaying)
			{
				errors.Add("Stop play mode to delete assets.");
				return errors;
			}

			Edits.Commit();
			// Inside: the path itself, or anything in it when it is a folder.
			static bool Inside(string path, string deleted) => path != null && AssetDatabase.MovedPath(path, deleted, deleted) != null;
			var deletedPaths = new List<string>();
			foreach (string assetPath in assetPaths)
			{
				if (Scene?.Path != null && Inside(Scene.Path, assetPath))
				{
					errors.Add(assetPath + ": the open scene " + Scene.Path + " cannot be deleted; open another scene first.");
					continue;
				}

				StageFrame open = stageFrames.Find(frame => Inside(frame.Stage?.AssetPath, assetPath) || Inside(frame.Path, assetPath));
				if (open != null)
				{
					errors.Add(assetPath + ": the prefab " + (open.Stage?.AssetPath ?? open.Path) + " is open for editing; close it first.");
					continue;
				}

				string error = AssetDatabase.DeleteAsset(assetPath);
				if (error != null)
				{
					errors.Add(assetPath + ": " + error);
					continue;
				}

				deletedPaths.Add(assetPath);
				AssetThumbnails.Invalidate(assetPath);
			}

			if (deletedPaths.Count == 0)
			{
				return errors;
			}

			bool Deleted(string path) => deletedPaths.Exists(deleted => Inside(path, deleted));
			if (selectedAssets.Exists(Deleted))
			{
				ClearSelection();
			}

			if (Deleted(lastScene))
			{
				lastScene = null;
			}

			// The project's scene lists name scenes by path.
			List<string> buildScenes = Project.BuildScenes.FindAll(scene => !Deleted(scene));
			string startScene = Deleted(Project.StartScene) ? buildScenes.Count > 0 ? buildScenes[0] : null : Project.StartScene;
			if (startScene != Project.StartScene || buildScenes.Count != Project.BuildScenes.Count)
			{
				Project.StartScene = startScene;
				Project.BuildScenes = buildScenes;
				Project.Save();
			}

			// Project settings that name assets by path: the input configuration.
			ProjectSettings settings = ProjectSettings.Current;
			string inputConfiguration = Deleted(settings.Input.Configuration) ? "" : settings.Input.Configuration;
			if (inputConfiguration != settings.Input.Configuration)
			{
				settings.Input.Configuration = inputConfiguration;
				settings.Save(Project.ProjectSettingsFile);
				projectSettingsStamp = FileStamp.Of(Project.ProjectSettingsFile);
			}

			NotifyAssetsChanged();
			Debug.Log("[Editor] Deleted " + string.Join(", ", deletedPaths) + (AssetDatabase.DeletesToRecycleBin ? " (to the Recycle Bin)" : ""));
			return errors;
		}

		/// <summary>
		///     Renames or moves an asset file or folder (<see cref="AssetDatabase.MoveAsset" />): loaded assets keep their
		///     identity, and the open scene, prefab stages, the selection and the project's scene lists follow. A scene takes
		///     its own folder along (<see cref="SceneDataFolder" />: "Mine.scene" its "Mine/", the navmesh in it). Not in play
		///     mode. Returns an error message, or null when it moved.
		/// </summary>
		public string MoveAsset(string fromPath, string toPath)
		{
			if (IsPlaying)
			{
				return "Stop play mode to rename or move assets.";
			}

			Edits.Commit();
			string error = AssetDatabase.MoveAsset(fromPath, toPath);
			if (error != null)
			{
				return error;
			}

			var moves = new List<(string From, string To)> { (fromPath, toPath) };
			// A scene's own folder (its navmesh: SceneDataFolder) goes with it, unless the new name's is taken.
			string dataFrom = SceneDataFolder(fromPath);
			string dataTo = SceneDataFolder(toPath);
			if (dataFrom != null && dataTo != null && !string.Equals(dataFrom, dataTo, StringComparison.OrdinalIgnoreCase)
				&& Directory.Exists(AssetDatabase.ToAbsolute(dataFrom)))
			{
				string dataError = Directory.Exists(AssetDatabase.ToAbsolute(dataTo)) || File.Exists(AssetDatabase.ToAbsolute(dataTo))
					? dataTo + " is there already"
					: AssetDatabase.MoveAsset(dataFrom, dataTo);
				if (dataError == null)
				{
					moves.Add((dataFrom, dataTo));
				}
				else
				{
					Debug.LogWarning($"[Editor] The scene's folder {dataFrom} stays where it is: {dataError}");
				}
			}

			string Moved(string path)
			{
				foreach ((string from, string to) in moves)
				{
					string moved = AssetDatabase.MovedPath(path, from, to);
					if (moved != null)
					{
						return moved;
					}
				}

				return path;
			}

			if (Scene != null && Scene.Path != null)
			{
				Scene.Path = Moved(Scene.Path);
			}

			foreach (StageFrame frame in stageFrames)
			{
				frame.Path = frame.Path != null ? Moved(frame.Path) : null;
				if (frame.Stage != null)
				{
					frame.Stage.AssetPath = Moved(frame.Stage.AssetPath);
				}
			}

			if (SelectedAsset != null)
			{
				MoveSelectedAssets(Moved);
			}

			foreach ((string from, string to) in moves)
			{
				inspector.AssetMoved(from, to);
				inputManagerWindow.AssetMoved(from, to);
				AssetThumbnails.Invalidate(from);
			}

			// The project's scene lists name scenes by path.
			string startScene = Moved(Project.StartScene);
			List<string> buildScenes = Project.BuildScenes.ConvertAll(Moved);
			bool buildScenesMoved = false;
			for (int i = 0; i < buildScenes.Count; i++)
			{
				buildScenesMoved |= buildScenes[i] != Project.BuildScenes[i];
			}

			if (startScene != Project.StartScene || buildScenesMoved)
			{
				Project.StartScene = startScene;
				Project.BuildScenes = buildScenes;
				Project.Save();
			}

			if (lastScene != null)
			{
				lastScene = Moved(lastScene);
			}

			// Project settings that name assets by path: the input configuration.
			ProjectSettings settings = ProjectSettings.Current;
			string inputConfiguration = settings.Input.Configuration != "" ? Moved(settings.Input.Configuration) : "";
			if (inputConfiguration != settings.Input.Configuration)
			{
				settings.Input.Configuration = inputConfiguration;
				settings.Save(Project.ProjectSettingsFile);
				projectSettingsStamp = FileStamp.Of(Project.ProjectSettingsFile);
			}

			NotifyAssetsChanged();
			Debug.Log($"[Editor] Moved {fromPath} to {toPath}" + (moves.Count > 1 ? $" (its folder {dataFrom} to {dataTo})" : ""));
			return null;
		}

		/// <summary>Shows a project file in the inspector (clears the GameObject selection, as in Unity).</summary>
		public void SelectAsset(string assetPath)
		{
			if (!string.Equals(SelectedAsset, assetPath, StringComparison.OrdinalIgnoreCase) || selectedAssets.Count > 1)
			{
				Edits.Commit();
				AssetInspectors.Deselected();
			}

			Selected = null;
			SelectedAsset = assetPath;
		}

		/// <summary>
		///     Selects several project files (the project panel's Ctrl / Shift clicks): the inspector edits them together
		///     when they are of one kind. The active one is <paramref name="active" /> when it is among them, else the last.
		///     Clears the GameObject selection.
		/// </summary>
		public void SelectAssets(IEnumerable<string> assetPaths, string active = null)
		{
			var chosen = new List<string>();
			foreach (string path in assetPaths ?? Array.Empty<string>())
			{
				if (path != null && !chosen.Exists(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)))
				{
					chosen.Add(path);
				}
			}

			string newActive = chosen.Count == 0 ? null : active != null && chosen.Exists(p => string.Equals(p, active, StringComparison.OrdinalIgnoreCase)) ? active : chosen[chosen.Count - 1];
			bool same = string.Equals(newActive, SelectedAsset, StringComparison.OrdinalIgnoreCase) && chosen.Count == selectedAssets.Count
				&& chosen.TrueForAll(p => selectedAssets.Exists(s => string.Equals(s, p, StringComparison.OrdinalIgnoreCase)));
			if (same)
			{
				return;
			}

			Edits.Commit();
			AssetInspectors.Deselected();
			Selected = null;
			SelectedAsset = newActive;
			selectedAssets.Clear();
			selectedAssets.AddRange(chosen);
		}

		/// <summary>
		///     Selects what an object field references: a GameObject (a component's GameObject) in the hierarchy, an
		///     asset file in the project panel and the inspector.
		/// </summary>
		public void SelectObject(object target)
		{
			switch (target)
			{
				case GameObject go when go.scene == Scene:
					Select(go);
					hierarchy.Ping(go);
					break;
				case Behaviour component when component.gameObject?.scene == Scene:
					Select(component.gameObject);
					hierarchy.Ping(component.gameObject);
					break;
				case IAsset asset when asset.AssetPath != null && !AssetDatabase.IsEngineResource(asset.AssetPath):
					SelectAsset(asset.AssetPath);
					projectPanel.Ping(asset.AssetPath);
					break;
			}
		}

		/// <summary>Shows where an object field's reference is without selecting it: the hierarchy row or the project file flashes.</summary>
		public void Ping(object target)
		{
			switch (target)
			{
				case GameObject go when go.scene == Scene:
					hierarchy.Ping(go);
					break;
				case Behaviour component when component.gameObject?.scene == Scene:
					hierarchy.Ping(component.gameObject);
					break;
				case IAsset asset when asset.AssetPath != null && !AssetDatabase.IsEngineResource(asset.AssetPath):
					projectPanel.Ping(asset.AssetPath);
					break;
				case string assetPath:
					projectPanel.Ping(assetPath);
					break;
			}
		}

		public void MarkDirty()
		{
			NotifySceneChanged();
			MarkEdited();
		}

		/// <summary>An edit no view shows (scene view gizmos draw over the image), e.g. while a handle is dragged: dirty, nothing renders for it.</summary>
		public void MarkEdited()
		{
			lastEditTime = Time.timeD;
			if (!IsPlaying)
			{
				SceneDirty = true;
			}
		}

		/// <summary>An object was modified: the scene is dirty, and static GI caches rebuild if it is static.</summary>
		public void NotifyChanged(GameObject go)
		{
			MarkDirty();
			if (go != null && HasStaticRenderer(go))
			{
				Lighting.GI.InvalidateStatic();
			}
		}

		/// <summary>Runs a structural change (create, delete, re-parent, add / remove component) as one undo step.</summary>
		public void RecordStructural(string name, Action change)
		{
			if (Scene == null)
			{
				return;
			}

			Edits.Commit();
			byte[] before = SceneSerializer.SaveToBytes(Scene);
			ulong[] selectionBefore = CaptureSelection();
			change();
			byte[] after = SceneSerializer.SaveToBytes(Scene);
			Undo.Push(new SceneSnapshotRecord { Name = name, Before = before, After = after, SelectionBefore = selectionBefore, SelectionAfter = CaptureSelection() });
			MarkDirty();
			Lighting.GI.InvalidateStatic();
		}

		/// <summary>Deletes the selected objects (those none of whose parents is selected: the rest goes with them) as one undo step.</summary>
		public void DeleteSelected()
		{
			List<GameObject> targets = SelectedRoots();
			targets.RemoveAll(target =>
			{
				if (Stage != null && target == StageRoot)
				{
					Debug.LogWarning("[Editor] The root of the edited prefab cannot be deleted.");
					return true;
				}

				if (TempObjects.IsReadOnly(target))
				{
					Debug.LogWarning($"[Editor] '{target.Name}' is not editable: a script keeps it.");
					return true;
				}

				return false;
			});
			if (targets.Count == 0)
			{
				return;
			}

			RecordStructural(targets.Count == 1 ? "Delete " + targets[0].Name : "Delete " + targets.Count + " objects", () =>
			{
				Selected = null;
				foreach (GameObject target in targets)
				{
					GameObject.DestroyImmediate(target);
				}
			});
		}

		/// <summary>Duplicates the selected objects, each next to its original, as one undo step; the copies are selected.</summary>
		public void DuplicateSelected()
		{
			// Files selected in the Project panel (a GameObject selection is cleared then): the files.
			if (Selected == null && SelectedAssets.Count > 0)
			{
				DuplicateSelectedAssets();
				return;
			}

			if (Scene == null)
			{
				return;
			}

			List<GameObject> targets = SelectedRoots();
			targets.RemoveAll(target =>
			{
				if (TempObjects.IsReadOnly(target))
				{
					Debug.LogWarning($"[Editor] '{target.Name}' is not editable: a script keeps it.");
					return true;
				}

				return false;
			});
			if (targets.Count == 0)
			{
				return;
			}

			GameObject active = Selected;
			RecordStructural(targets.Count == 1 ? "Duplicate " + targets[0].Name : "Duplicate " + targets.Count + " objects", () =>
			{
				var copies = new List<GameObject>();
				GameObject activeCopy = null;
				foreach (GameObject target in targets)
				{
					// Right after the original, as in Unity (after the copies made before it of its siblings).
					Transform parent = target.transform.parent;
					Transform next = NextSibling(target.transform);
					Transform place = next != null ? ResolvePlace(parent, next, new List<GameObject>(), reason => Debug.LogWarning("[Editor] " + reason)) : null;
					// In the original's scene (play mode shows every loaded scene: the DontDestroyOnLoad one too).
					Scene own = target.scene ?? Scene;
					byte[] data = SceneSerializer.SerializeObjects(own, new[] { target });
					List<GameObject> made = SceneSerializer.InstantiateObjects(data, own, parent);
					if (made.Count > 0)
					{
						made[0].Name = CopyName(parent, target.Name);
						if (place != null)
						{
							PlaceBefore(made[0].transform, place);
						}

						copies.Add(made[0]);
						if (target == active)
						{
							activeCopy = made[0];
						}
					}
				}

				if (copies.Count > 0)
				{
					SelectObjects(copies, activeCopy);
				}
			});
		}

		/// <summary>
		///     A copy's name, as Unity gives it: "Name (1)", the first number free among the siblings under
		///     <paramref name="parent" /> ("Name (2)" for a copy of "Name (1)").
		/// </summary>
		private string CopyName(Transform parent, string name)
		{
			System.Text.RegularExpressions.Match numbered = System.Text.RegularExpressions.Regex.Match(name ?? "", @"^(.*) \((\d+)\)$");
			string stem = numbered.Success ? numbered.Groups[1].Value : name;
			var taken = new HashSet<string>(StringComparer.Ordinal);
			foreach (Transform sibling in Siblings(parent))
			{
				taken.Add(sibling.gameObject.Name);
			}

			int n = numbered.Success && int.TryParse(numbered.Groups[2].Value, out int last) ? last + 1 : 1;
			while (taken.Contains($"{stem} ({n})"))
			{
				n++;
			}

			return $"{stem} ({n})";
		}

		/// <summary>
		///     Rebuilds the scene from its saved state around <paramref name="change" /> (assets were reimported:
		///     components load their references again). The dirty state and the selection are kept.
		/// </summary>
		public void ReloadScene(Action change)
		{
			Scene scene = Scene;
			if (scene == null)
			{
				change();
				return;
			}

			Edits.Commit();
			using Progress.Scope progress = Progress.Begin("Reloading the scene");
			byte[] snapshot = SceneSerializer.SaveToBytes(scene);
			string path = scene.Path;
			change();
			Scene reloaded = SceneSerializer.LoadFromBytes(snapshot);
			reloaded.Path = path;
			// The selection comes back with it (ReplaceScene finds it again by id).
			ReplaceScene(reloaded, IsPlaying);
		}

		/// <summary>
		///     Builds a model file's hierarchy in the scene as one undo step and selects its root (a root at
		///     <paramref name="position" />, else at the scene view's spawn point).
		/// </summary>
		public GameObject InstantiateModel(string assetPath, Transform parent = null, Transform before = null, Vector3? position = null)
		{
			Model model;
			try
			{
				model = ModelAssets.Load(assetPath);
			}
			catch (Exception e)
			{
				Debug.LogError($"[Editor] Cannot import {assetPath}: {e.Message}");
				return null;
			}

			GameObject root = null;
			parent ??= StageRoot?.transform;
			Transform place = before != null ? ResolvePlace(parent, before, new List<GameObject>(), reason => Debug.LogWarning("[Editor] " + reason)) : null;
			RecordStructural("Instantiate " + model.name, () =>
			{
				root = model.Instantiate(Scene, parent);
				if (root != null && parent == null)
				{
					root.transform.position = position ?? SceneView.DefaultSpawnPoint();
				}
				else if (root != null && position.HasValue)
				{
					root.transform.position = position.Value;
				}

				if (root != null && place != null)
				{
					PlaceBefore(root.transform, place);
				}

				Selected = root;
			});
			return root;
		}

		public GameObject CreateObject(string name, Action<GameObject> setup = null, Transform parent = null)
		{
			return CreateModelObject(name, null, setup, parent);
		}

		/// <summary>
		///     Creates an instance of a project model (<paramref name="modelPath" />, null: an empty GameObject) as one undo
		///     step, at the scene view's spawn point or under <paramref name="parent" />, and selects it.
		/// </summary>
		public GameObject CreateModelObject(string name, string modelPath, Action<GameObject> setup = null, Transform parent = null)
		{
			GameObject created = null;
			// Prefab mode: everything goes under the prefab's root (a prefab has one).
			parent ??= StageRoot?.transform;
			RecordStructural("Create " + name, () =>
			{
				created = modelPath != null ? DefaultScene.Instantiate(Scene, modelPath, name, parent) : Scene.CreateGameObject(name);
				if (parent != null)
				{
					created.transform.SetParent(parent, false);
				}
				else
				{
					created.transform.position = SceneView.DefaultSpawnPoint();
				}

				setup?.Invoke(created);
				Selected = created;
			});
			return created;
		}

		public void UndoLast()
		{
			Edits.Commit();
			Undo.Undo(this);
		}

		public void RedoLast()
		{
			Edits.Commit();
			Undo.Redo(this);
		}

		// ---------------------------------------------------------------- play mode

		public void TogglePlay()
		{
			if (IsPlaying)
			{
				ExitPlayMode();
			}
			else if (playAfterCompile)
			{
				// Pressed again while waiting for the scripts: no play after all.
				playAfterCompile = false;
			}
			else
			{
				EnterPlayMode();
			}
		}

		public void TogglePause()
		{
			if (PlayState == PlayState.Playing)
			{
				PlayState = PlayState.Paused;
			}
			else if (PlayState == PlayState.Paused)
			{
				PlayState = PlayState.Playing;
			}

			LELEngine.Audio.AudioSystem.PauseAll(PlayState == PlayState.Paused);
			if (IsPlaying)
			{
				Sessions.Paused(PlayState == PlayState.Paused);
			}
		}

		/// <summary>One frame of game logic while paused.</summary>
		public void Step()
		{
			if (PlayState == PlayState.Paused && Scene != null)
			{
				Sessions.Stepped();
				ConsoleLog.BeginGame();
				try
				{
					Input.BeginFrame();
					Scene.Update(1f / 60f);
					Sessions.SampleInput();
					Input.EndFrame();
				}
				finally
				{
					ConsoleLog.EndGame();
				}

				NotifySceneChanged();
			}
		}

		public void EnterPlayMode()
		{
			// Nothing of the Timeline window's preview goes into the game's copy of the scene.
			timelineWindow.EndPreview();
			// In steps of their own (not inlined): this method's frame then holds nothing of the edit scene while the game's
			// copy loads, which can take seconds, long enough for the script reload's leak check to look and find the old
			// scene (and the old scripts with it) on this thread's stack.
			if (!CanEnterPlayMode())
			{
				return;
			}

			ulong[] selected = LeaveEditScene();
			StartPlayScene(selected);
		}

		/// <summary>Play may start now (else it waits for the scripts' build, or says why not).</summary>
		[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
		private bool CanEnterPlayMode()
		{
			if (IsPlaying || Scene == null)
			{
				return false;
			}

			if (Tests.IsRunning)
			{
				// The scene open now is the run's empty one: play would play it, and the edit scene would come back into play.
				Debug.LogWarning("[Editor] Play waits: unit tests are running (stop them in the Test Runner)");
				return false;
			}

			if (reserializer != null)
			{
				Debug.LogWarning("[Editor] Play waits: Force Reserialize All Assets is running");
				return false;
			}

			// Scripts being compiled may not compile: play waits for their build and starts only from a good one
			// (Update calls this again).
			if (Scripts != null && Scripts.IsCompiling)
			{
				playAfterCompile = true;
				return false;
			}

			playAfterCompile = false;
			if (Scripts != null && Scripts.HasErrors)
			{
				Debug.LogError("[Editor] Fix the script compile errors before entering play mode.");
				return false;
			}

			if (Stage != null)
			{
				// Play mode plays the scene: prefab mode closes first.
				LeaveAllStages(EnterPlayMode);
				return false;
			}

			return true;
		}

		/// <summary>The edit scene is kept as bytes and unloaded, the scripts reload; returns the selection (object ids).</summary>
		[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
		private ulong[] LeaveEditScene()
		{
			// The session's record starts here: the scripts' reload and the scene's load and start are in its first row.
			Sessions.Begin(Scene?.Path);
			Edits.Commit();
			if (EditorPreferences.Current.Console.ClearOnPlay)
			{
				Log.Clear();
			}

			// Previews of the studio and the inspectors stop; the game starts with silence.
			LELEngine.Audio.AudioSystem.StopAll();
			playSnapshot = SceneSerializer.SaveToBytes(Scene);
			playScenePath = Scene.Path;
			playSceneDirty = SceneDirty;

			// Full reload of the game scripts: the play session starts from clean statics.
			ulong[] selected = CaptureSelection();
			Scripts?.TrackComponents(Scene);
			if (reloadScriptsOnPlay && Scripts != null)
			{
				// Editor windows keep their references to scene objects across the reload.
				Extensions.CaptureWindowStates();
			}

			Selected = null;
			SceneManager.UnloadAll(true);
			// The views' caches of the scene's objects go now (the GI's, the clouds' targets per camera): the next frame
			// would drop them, but the game's scene loads before a frame is drawn.
			SceneView.InvalidateCaches();
			GameView.InvalidateCaches();
			if (reloadScriptsOnPlay && Scripts != null)
			{
				Scripts.ReloadNow();
			}

			return selected;
		}

		/// <summary>The game's copy of the scene is loaded, prepared and started.</summary>
		[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
		private void StartPlayScene(ulong[] selected)
		{
			// Loaded as the game loads a scene itself: the prefabs its objects reference are read through and what they will
			// instantiate (bullets, effects, wrecks: their textures, meshes, programs) is prepared now, on worker threads
			// where it can be, instead of in the frame of a play session's first shot or kill.
			using Progress.Scope progress = Progress.Begin("Entering play mode");
			Scene play;
			var playAssets = new List<object>();
			long playLoad = System.Diagnostics.Stopwatch.GetTimestamp();
			string playSummary;
			using (AssetLoadScope scope = AssetLoadScope.Begin(false, true))
			{
				play = SceneSerializer.LoadFromBytes(playSnapshot);
				// Static batching as a build of the scene has it (Project Settings > Graphics): the batches' objects join
				// the game's copy before it starts, their meshes are prepared with the scene's assets.
				BatchPlayScene(play, playSnapshot, playScenePath);
				playAssets.AddRange(scope.Assets);
				playSummary = scope.Summary();
			}

			long playPrepare = System.Diagnostics.Stopwatch.GetTimestamp();
			int compiledBefore = LELEngine.Shaders.ProgramBinaryCache.Saved;
			SceneManager.PrepareAssets(playAssets, LELEngine.Rendering.GpuScene.IsSupported);
			int compiled = LELEngine.Shaders.ProgramBinaryCache.Saved - compiledBefore;
			Debug.Log($"[Editor] Play: the scene read in {System.Diagnostics.Stopwatch.GetElapsedTime(playLoad, playPrepare).TotalMilliseconds:F0} ms ({playSummary}), "
				+ $"its {playAssets.Count} assets prepared in {System.Diagnostics.Stopwatch.GetElapsedTime(playPrepare).TotalMilliseconds:F0} ms"
				+ (compiled > 0 ? $" ({compiled} shader programs compiled for the first time on this GPU driver: kept, the next play loads them)" : ""));
			play.Path = playScenePath;
			Time.ResetTime();
			PlayState = PlayState.Playing;
			SceneManager.Lifecycle = SceneLifecycle.Play;
			ConsoleLog.BeginGame();
			try
			{
				// The game's start (Awake, OnEnable, Start).
				ReplaceScene(play, true);
			}
			finally
			{
				ConsoleLog.EndGame();
			}
			RestoreSelection(play, selected);
			// Play shows the game (the user's ask, 2026-11-18): a maximized Scene window goes back to the layout and the Game
			// window takes the focus once the windows are back (after the restore's dropped focus frames).
			if (SceneView.Maximized)
			{
				SceneView.Maximized = false;
				restoreFocusTo = "Game";
			}

			GameView.Focus();
			Undo.Clear();
		}

		public void ExitPlayMode()
		{
			if (!IsPlaying)
			{
				return;
			}

			using Progress.Scope progress = Progress.Begin("Leaving play mode");
			Sessions.End(Sessions.EndReason ?? "stopped");
			Input.SetCursorLocked(false);
			// The next play starts the input system again (with the configuration as edited meanwhile).
			LELEngine.InputSystem.InputManager.Shutdown();
			// What the game set and did not save itself (a built game saves when it quits).
			PlayerPrefs.Save();
			PlayState = PlayState.Edit;
			SceneManager.Lifecycle = SceneLifecycle.Edit;
			LELEngine.Audio.AudioSystem.StopAll();
			LELEngine.Audio.AudioSystem.PauseAll(false);
			Scene edit = SceneSerializer.LoadFromBytes(playSnapshot);
			edit.Path = playScenePath;
			ReplaceScene(edit, false);
			// The game's scenes are gone: so are their static batches' meshes.
			EndPlayBatching();
			SceneDirty = playSceneDirty;
			playSnapshot = null;
			Undo.Clear();
		}

		/// <summary>
		///     Saves the current scene to memory, unloads it, runs <paramref name="reload" /> (the script domain swap)
		///     and loads the scene back: every component is re-created from its serialized state. An edit scene with a file
		///     comes back from the file with its unsaved changes on top (<see cref="RebuildFromFile" />): what the old
		///     scripts could not read of the file (a field the new ones renamed or added) is read now.
		/// </summary>
		public void ReloadSceneAround(Action reload)
		{
			Scene scene = Scene;
			if (scene == null)
			{
				reload();
				if (uiReloadPending) ReloadUI();
				return;
			}

			Edits.Commit();
			byte[] snapshot = SceneSerializer.SaveToBytes(scene);
			string path = scene.Path;
			ulong[] selected = CaptureSelection();
			bool playing = IsPlaying;
			if (playing)
			{
				Sessions.Note("scripts reloaded");
			}
			bool fromFile = !playing && Stage == null && pendingMerge == null && sceneFileBase != null && !string.IsNullOrEmpty(path) && File.Exists(AssetDatabase.ToAbsolute(path));
			byte[] mineBase = null;
			if (fromFile && SceneDirty)
			{
				// The unsaved changes are measured with the old scripts, from the file as they write it.
				try
				{
					mineBase = NormalizedScene(sceneFileBase);
				}
				catch (Exception e)
				{
					Debug.LogWarning($"[Editor] Cannot read {path} as the scripts wrote it ({e.Message}); the scene comes back as it was.");
					fromFile = false;
				}
			}

			Scripts?.TrackComponents(scene);
			Extensions.CaptureWindowStates();
			SceneManager.UnloadAll(true);
			Selected = null;

			reload();

			// A build may finish before the asset watcher's debounce. Read the cached
			// templates before any new component runs its constructor or OnEnable.
			if (uiReloadPending || !ImportsPaused && assetsChanged) ReloadUI();
			Scene reloaded = fromFile ? RebuildFromFile(path, snapshot, mineBase) : null;
			reloaded ??= SceneSerializer.LoadFromBytes(snapshot);
			reloaded.Path = path;
			ReplaceScene(reloaded, playing);
			RestoreSelection(reloaded, selected);
		}

		public void ShowBuildWindow()
		{
			projectSettingsWindow.Show(ProjectSettingsWindow.Tab.Build);
		}

		/// <summary>Opens the Project Settings window (on the given tab, or the last one shown).</summary>
		public void ShowProjectSettings(ProjectSettingsWindow.Tab? tab = null)
		{
			projectSettingsWindow.Show(tab);
		}

		/// <summary>Edit > Preferences... on a section (null: the one it was on).</summary>
		public void ShowPreferences(PreferencesWindow.Section? section = null)
		{
			preferencesWindow.Show(section);
		}

		/// <summary>Selects the first console message containing the text (test runs).</summary>
		public bool SelectConsoleMessage(string text)
		{
			consolePanel.Open = true;
			return consolePanel.SelectFirst(text);
		}

		/// <summary>Opens Window > Input Manager on an input configuration (null: the project's).</summary>
		public void OpenInputManager(string assetPath, string page = null)
		{
			inputManagerWindow.Show(assetPath);
			if (page != null)
			{
				inputManagerWindow.ShowPage(page);
			}
		}

		/// <summary>Writes the live project settings to ProjectSettings/ProjectSettings.asset.</summary>
		public void SaveProjectSettings()
		{
			if (Project == null)
			{
				return;
			}

			try
			{
				ProjectSettings.Current.Save(Project.ProjectSettingsFile);
				// The editor's own write: the settings watcher must not reload it.
				projectSettingsStamp = FileStamp.Of(Project.ProjectSettingsFile);
			}
			catch (Exception e)
			{
				Debug.LogError("[Editor] Cannot save the project settings: " + e.Message);
			}
		}

		// ---------------------------------------------------------------- UI Builder and Audio Studio (own windows)

		private UIBuilder.BuilderWindow uiBuilder;
		private Audio.AudioStudioWindow audioStudio;

		/// <summary>The UI Builder window when open (test hooks).</summary>
		public UIBuilder.BuilderWindow UIBuilderWindow => uiBuilder != null && uiBuilder.IsOpen ? uiBuilder : null;

		/// <summary>The Audio Studio window when open (test hooks).</summary>
		public Audio.AudioStudioWindow AudioStudioWindow => audioStudio != null && audioStudio.IsOpen ? audioStudio : null;

		/// <summary>
		///     Opens the Audio Studio window (creating it on first use) on the project's audio and shows an event of it
		///     when given.
		/// </summary>
		public void OpenAudioStudio(string eventId = null)
		{
			if (Project == null)
			{
				return;
			}

			if (audioStudio == null || !audioStudio.IsOpen)
			{
				audioStudio?.Dispose();
				audioStudio = new Audio.AudioStudioWindow(this, Window);
			}

			if (audioStudio.Studio.Project != LELEngine.Audio.AudioProject.Current)
			{
				audioStudio.Studio.Open(LELEngine.Audio.AudioProject.Current);
			}

			if (eventId != null)
			{
				audioStudio.Studio.ShowEvent(eventId);
			}

			audioStudio.Focus();
		}

		/// <summary>The VFX Graph window (dockable; open or not).</summary>
		public VFX.VfxGraphWindow VfxGraphWindow => vfxGraphWindow;

		/// <summary>Opens the VFX Graph window on a .vfx asset (null: the graph it last showed).</summary>
		public void OpenVfxGraph(string assetPath)
		{
			if (Project == null)
			{
				return;
			}

			vfxGraphWindow.Show(assetPath);
		}

		/// <summary>The Animator window (dockable; open or not).</summary>
		public Animation.AnimatorWindow AnimatorWindow => animatorWindow;

		/// <summary>The Animation (clip editor) window (dockable; open or not).</summary>
		public Animation.AnimationWindow AnimationWindow => animationWindow;

		/// <summary>The Timeline window (dockable; open or not).</summary>
		public Animation.TimelineWindow TimelineWindow => timelineWindow;

		/// <summary>Opens the Animator window on a .animator asset (null: the controller it last showed).</summary>
		public void OpenAnimator(string assetPath)
		{
			if (Project == null)
			{
				return;
			}

			animatorWindow.Show(assetPath);
		}

		/// <summary>Opens the Animator window on a loaded controller.</summary>
		public void OpenAnimator(LELEngine.Animation.AnimatorController controller)
		{
			if (Project == null)
			{
				return;
			}

			animatorWindow.Show(controller);
		}

		/// <summary>Opens the Animation window on a .anim asset (null: the clip it last showed).</summary>
		public void OpenAnimationWindow(string assetPath)
		{
			if (Project == null)
			{
				return;
			}

			animationWindow.Show(assetPath);
		}

		/// <summary>Opens the Timeline window on a .timeline asset (null: what it last showed).</summary>
		public void OpenTimeline(string assetPath)
		{
			if (Project != null)
			{
				timelineWindow.Show(assetPath);
			}
		}

		/// <summary>Opens the Timeline window on a Timeline component.</summary>
		public void OpenTimeline(LELEngine.Animation.Timeline timeline)
		{
			if (Project != null)
			{
				timelineWindow.Show(timeline);
			}
		}

		/// <summary>Opens the UI Builder window (creating it on first use) and loads the asset when given.</summary>
		public void OpenUIBuilder(string assetPath)
		{
			if (Project == null)
			{
				return;
			}

			if (uiBuilder == null || !uiBuilder.IsOpen)
			{
				uiBuilder?.Dispose();
				uiBuilder = new UIBuilder.BuilderWindow(this, Window);
			}

			if (assetPath != null)
			{
				if (assetPath.EndsWith(".uss", StringComparison.OrdinalIgnoreCase)) uiBuilder.Builder.OpenStyleSheet(assetPath);
				else uiBuilder.Builder.Open(assetPath);
			}

			uiBuilder.Focus();
		}

		/// <summary>Runs the frames of the editor's other windows (after the main window's UI was drawn).</summary>
		public void RenderExtraWindows(float deltaTime)
		{
			if (uiBuilder != null)
			{
				if (!uiBuilder.IsOpen)
				{
					uiBuilder.Dispose();
					uiBuilder = null;
				}
				else
				{
					uiBuilder.Frame(deltaTime);
				}
			}

			if (audioStudio != null)
			{
				if (!audioStudio.IsOpen)
				{
					audioStudio.Dispose();
					audioStudio = null;
				}
				else
				{
					audioStudio.Frame(deltaTime);
				}
			}
		}

		public void NotifyAssetsChanged()
		{
			AssetsVersion++;
			NotifySceneChanged();
		}

		/// <summary>Drops every editor-side cache that holds script types or scene objects (before a domain unload).</summary>
		public void ClearTypeCaches()
		{
			Extensions.OnDomainUnloading();
			stageLight = null;
			// Controllers and clips may hold script types (behaviours, custom parameter values, event payloads).
			animatorWindow.OnDomainUnloading();
			animationWindow.OnDomainUnloading();
			timelineWindow.OnDomainUnloading();
			inputManagerWindow.OnDomainUnloading();
			inspector.ClearTypeCaches();
			HierarchyPanel.ResetDrag();
			hierarchy.ForgetObjects();
			DragAndDrop.Clear();
			CollectionDrawers.Reset();
			TypeSelector.ClearCache();
			ObjectPicker.Reset();
			Edits.Cancel();
			InlineEditors.Clear();
			// The renderers of window captures (a view captured at another size) keep what their GI caches saw of the scene
			// (LumenScene.lastMaterials): the old scripts stayed referenced through them after a reload (2026-11-09). They are
			// made again by the next capture.
			Automation.WindowCapture.ReleaseViews();
		}

		public void Dispose()
		{
			EditorPreferences.Flush();
			TextureAssets.TextureReplaced -= OnTextureReplaced;
			SceneManager.ActiveSceneChanged -= OnActiveSceneChanged;
			uiBuilder?.Dispose();
			uiBuilder = null;
			audioStudio?.Dispose();
			audioStudio = null;
			Sessions.EndReason = "the editor closed";
			CloseProject();
			// The last session's thread writes its summary and closes its files before the process ends.
			Sessions.Shutdown(3000);
			Automation.WindowCapture.ReleaseViews();
			LELEngine.Audio.AudioSystem.Shutdown();
			SceneView.Dispose();
			GameView.Dispose();
			UnsubscribeWindow();
		}

		#endregion

		#region PrivateMethods

		private void UnsubscribeWindow()
		{
			if (Window.Controller != null)
			{
				Window.Controller.WindowAttached -= SubscribeGameInput;
				Window.Controller.WindowDetached -= UnsubscribeGameInput;
			}

			foreach (NativeWindow source in new List<NativeWindow>(gameInputWindows.Keys))
			{
				UnsubscribeGameInput(source);
			}
		}

		// The windows whose events reach the game, each with what takes them off again.
		private readonly Dictionary<NativeWindow, Action> gameInputWindows = new Dictionary<NativeWindow, Action>();

		private void SubscribeGameInput(NativeWindow source)
		{
			if (gameInputWindows.ContainsKey(source))
			{
				return;
			}

			Action<MouseMoveEventArgs> move = e => OnWindowMouseMove(source, e);
			source.KeyDown += OnWindowKeyDown;
			source.KeyUp += OnWindowKeyUp;
			source.MouseMove += move;
			source.MouseDown += OnWindowMouseDown;
			source.MouseUp += OnWindowMouseUp;
			source.MouseWheel += OnWindowMouseWheel;
			source.TextInput += OnWindowTextInput;
			gameInputWindows[source] = () =>
			{
				source.KeyDown -= OnWindowKeyDown;
				source.KeyUp -= OnWindowKeyUp;
				source.MouseMove -= move;
				source.MouseDown -= OnWindowMouseDown;
				source.MouseUp -= OnWindowMouseUp;
				source.MouseWheel -= OnWindowMouseWheel;
				source.TextInput -= OnWindowTextInput;
			};
		}

		private void UnsubscribeGameInput(NativeWindow source)
		{
			if (gameInputWindows.Remove(source, out Action unsubscribe))
			{
				unsubscribe();
			}
		}

		/// <summary>The window of the system the Game window is shown in (the main window, or one of its own once taken out).</summary>
		private NativeWindow GameWindowOfSystem()
		{
			return Window.Controller?.WindowOfViewport(GameView.ViewportId) ?? Window;
		}

		/// <summary>Where the game's image starts in the content of the window of the system it is shown in.</summary>
		private Vector2 GameImageOrigin()
		{
			Vector2 origin = new Vector2(GameView.ImageOrigin.X, GameView.ImageOrigin.Y);
			if (Window.Controller?.Viewports != null)
			{
				// The UI's positions are the desktop's with viewports.
				Vector2i client = GameWindowOfSystem().ClientLocation;
				origin -= new Vector2(client.X, client.Y);
			}

			return origin;
		}

		private void NewSceneNow()
		{
			if (IsPlaying)
			{
				ExitPlayMode();
			}

			// Sounds the old scene's objects started in edit mode (inspector previews) end with it.
			LELEngine.Audio.AudioSystem.StopAll();
			Scene scene = DefaultScene.Create(Project);
			ReplaceScene(scene, false);
			Selected = null;
			SceneDirty = false;
			sceneStamp = default;
			sceneChangedOnDisk = false;
			sceneFileBase = null;
			pendingMerge = null;
			Undo.Clear();
		}

		/// <summary>The file is a scene's (its extension): only those open as the scene.</summary>
		private static bool IsSceneFile(string assetPath)
		{
			return !string.IsNullOrEmpty(assetPath) && assetPath.EndsWith(SceneSerializer.Extension, StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>
		///     A scene can be saved to the path (a missing extension is added): not a prefab's, nor another existing file's
		///     (it would become "Name.prefab.scene" next to it).
		/// </summary>
		private static bool CanSaveSceneTo(string assetPath)
		{
			if (string.IsNullOrWhiteSpace(assetPath))
			{
				return false;
			}

			assetPath = assetPath.Replace('\\', '/').TrimStart('/');
			return IsSceneFile(assetPath)
			       || (!assetPath.EndsWith(Prefab.Extension, StringComparison.OrdinalIgnoreCase) && !File.Exists(AssetDatabase.ToAbsolute(assetPath)));
		}

		private void OpenSceneNow(string assetPath)
		{
			if (!IsSceneFile(assetPath))
			{
				// A prefab's document reads as a scene, but the scene would keep its path and be saved next to it.
				Debug.LogError($"[Editor] Cannot open {assetPath} as the scene: it is no scene's file" +
				               (assetPath != null && assetPath.EndsWith(Prefab.Extension, StringComparison.OrdinalIgnoreCase) ? " (a prefab opens in prefab mode)." : "."));
				return;
			}

			if (IsPlaying)
			{
				ExitPlayMode();
			}

			using Progress.Scope progress = Progress.Begin("Opening " + assetPath);
			try
			{
				string file = AssetDatabase.ToAbsolute(assetPath);
				FileStamp stamp = FileStamp.Of(file);
				long start = System.Diagnostics.Stopwatch.GetTimestamp();
				// Kept: the base the file's own changes are measured from when it changes on disk.
				byte[] data = File.ReadAllBytes(file);
				Scene scene;
				string summary;
				using (AssetLoadScope scope = AssetLoadScope.Begin())
				{
					scene = SceneSerializer.LoadFromBytes(data, Path.GetFileNameWithoutExtension(file));
					summary = scope.Summary();
				}

				// The programs the scene's materials started compiling (together, on the driver's threads): their errors now.
				long shaders = System.Diagnostics.Stopwatch.GetTimestamp();
				LELEngine.Shaders.ShaderProgram.FinishStartedBuilds();
				Debug.Log($"[Editor] Opened {assetPath} in {System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms ({summary}; "
					+ $"waiting for shaders {System.Diagnostics.Stopwatch.GetElapsedTime(shaders).TotalMilliseconds:F0} ms, "
					+ $"{LELEngine.Shaders.ProgramBinaryCache.Loaded} from the binary cache so far); textures upload on the first frame");
				scene.Path = assetPath;
				LELEngine.Audio.AudioSystem.StopAll();
				ReplaceScene(scene, false);
				Selected = null;
				SceneDirty = false;
				sceneStamp = stamp;
				sceneChangedOnDisk = false;
				sceneFileBase = data;
				pendingMerge = null;
				Undo.Clear();
				// Saved with the editor state (on close), read when the project opens again.
				lastScene = assetPath;
			}
			catch (Exception e)
			{
				Debug.LogError($"[Editor] Cannot open scene {assetPath}: {e.Message}");
			}
		}

		private void SaveSceneTo(string assetPath)
		{
			if (!CanSaveSceneTo(assetPath))
			{
				Debug.LogError($"[Editor] The scene is not saved to {assetPath}: give a .scene path (a prefab is saved in prefab mode).");
				pendingAfterSave = null;
				return;
			}

			assetPath = assetPath.Replace('\\', '/').TrimStart('/');
			if (!assetPath.EndsWith(SceneSerializer.Extension, StringComparison.OrdinalIgnoreCase))
			{
				assetPath += SceneSerializer.Extension;
			}

			// Named by its file from now on (Scene.Name).
			Scene.Path = assetPath;
			timelineWindow.BeforeSceneWrite();
			SceneSerializer.Save(Scene, AssetDatabase.ToAbsolute(assetPath));
			timelineWindow.AfterSceneWrite();
			AssetDatabase.EnsureMeta(assetPath);
			SceneDirty = false;
			// The editor's own write: the asset watcher must not reload it.
			sceneStamp = FileStamp.Of(AssetDatabase.ToAbsolute(assetPath));
			sceneChangedOnDisk = false;
			sceneFileBase = File.ReadAllBytes(AssetDatabase.ToAbsolute(assetPath));
			pendingMerge = null;
			lastScene = assetPath;
			// The build's scenes are not touched (the user, 2026-12-21: every saved scene joined the build again, the ones
			// taken out of it too): only the Build settings' list changes them, as Unity's Build Settings; the start scene
			// is built whatever the list says (GameBuilder).
			Debug.Log("[Editor] Saved " + assetPath);
			// The editor scripts' hooks (what they make of the scene's contents).
			SceneSavedHooks.Run(Scripts?.EditorAssembly, Scene, assetPath);

			Action after = pendingAfterSave;
			pendingAfterSave = null;
			after?.Invoke();
		}

		/// <summary>Runs <paramref name="continuation" />, which reads the scene's file (a build), now or after the user saved the scene or chose to go on with the file as it is: the changes stay either way.</summary>
		public void AskToSaveScene(Action continuation)
		{
			if (!SceneDirty || IsPlaying || Stage != null)
			{
				continuation();
				return;
			}

			keepChangesNotSaved = true;
			pendingAfterSave = continuation;
			openUnsavedPopup = true;
		}

		/// <summary>Runs <paramref name="continuation" /> now, or after the user saved / discarded the unsaved scene.</summary>
		private void ConfirmDiscard(Action continuation)
		{
			if (!SceneDirty || IsPlaying)
			{
				continuation();
				return;
			}

			keepChangesNotSaved = false;
			pendingAfterSave = continuation;
			openUnsavedPopup = true;
		}

		/// <summary>What the tools with a Save of their own (VFX Graph, Audio Studio, UI Builder) hold unsaved, as lines of a question.</summary>
		private List<string> UnsavedToolFiles()
		{
			var files = new List<string>();
			VFX.VfxGraphDocument graph = vfxGraphWindow.Document;
			if (graph != null && graph.Dirty)
			{
				files.Add("VFX Graph: " + graph.AssetPath);
			}

			if (audioStudio != null && audioStudio.IsOpen && audioStudio.Studio.Dirty)
			{
				files.Add("Audio Studio: the project's audio");
			}

			if (uiBuilder != null && uiBuilder.IsOpen)
			{
				foreach (string file in uiBuilder.Builder.UnsavedFiles())
				{
					files.Add("UI Builder: " + file);
				}
			}

			return files;
		}

		/// <summary>Runs <paramref name="continuation" /> now, or after the user saved / discarded what the tools hold unsaved.</summary>
		private void ConfirmToolChanges(Action continuation)
		{
			if (UnsavedToolFiles().Count == 0)
			{
				continuation();
				return;
			}

			pendingAfterTools = continuation;
			openUnsavedToolsPopup = true;
		}

		/// <summary>Saves what the tools hold unsaved; false when something was not written (a new UI document asks for its path in its window).</summary>
		private bool SaveToolFiles()
		{
			bool saved = true;
			VFX.VfxGraphDocument graph = vfxGraphWindow.Document;
			if (graph != null && graph.Dirty)
			{
				try
				{
					graph.Save();
				}
				catch (Exception e)
				{
					Debug.LogError("[VFX] Cannot save " + graph.AssetPath + ": " + e.Message);
					saved = false;
				}
			}

			if (audioStudio != null && audioStudio.IsOpen && audioStudio.Studio.Dirty)
			{
				saved &= audioStudio.Studio.Save();
			}

			if (uiBuilder != null && uiBuilder.IsOpen && !uiBuilder.Builder.SaveChanges())
			{
				uiBuilder.Focus();
				saved = false;
			}

			return saved;
		}

		/// <summary>Drops what the tools hold unsaved: their files are the truth again.</summary>
		private void DiscardToolFiles()
		{
			VFX.VfxGraphDocument graph = vfxGraphWindow.Document;
			if (graph != null && graph.Dirty)
			{
				graph.Revert();
			}

			if (audioStudio != null && audioStudio.IsOpen && audioStudio.Studio.Dirty)
			{
				audioStudio.Studio.Revert();
			}

			if (uiBuilder != null && uiBuilder.IsOpen)
			{
				uiBuilder.Builder.DiscardChanges();
			}
		}

		private void DrawUnsavedToolsModal()
		{
			if (openUnsavedToolsPopup)
			{
				ImGui.OpenPopup("Unsaved assets");
				openUnsavedToolsPopup = false;
			}

			ImGui.SetNextWindowPos(EditorGui.ViewportCenter(), ImGuiCond.Appearing, new NVector2(0.5f, 0.5f));
			if (!ImGui.BeginPopupModal("Unsaved assets", ImGuiWindowFlags.AlwaysAutoResize))
			{
				return;
			}

			ImGui.TextUnformatted("These have unsaved changes:");
			foreach (string file in UnsavedToolFiles())
			{
				ImGui.TextUnformatted("  " + file);
			}

			ImGui.Spacing();
			if (EditorGui.Button("Save All", new NVector2(110, 0)))
			{
				ImGui.CloseCurrentPopup();
				Action continuation = pendingAfterTools;
				pendingAfterTools = null;
				// Something not written: nothing closes, nothing is lost.
				if (SaveToolFiles())
				{
					continuation?.Invoke();
				}
			}

			ImGui.SameLine();
			if (EditorGui.Button("Don't save", new NVector2(110, 0)))
			{
				ImGui.CloseCurrentPopup();
				Action continuation = pendingAfterTools;
				pendingAfterTools = null;
				DiscardToolFiles();
				continuation?.Invoke();
			}

			ImGui.SameLine();
			if (EditorGui.Button("Cancel", new NVector2(110, 0)))
			{
				ImGui.CloseCurrentPopup();
				pendingAfterTools = null;
			}

			ImGui.EndPopup();
		}

		private void DrawModals()
		{
			DrawPrefabModals();
			DrawUnsavedToolsModal();
			DrawReserializeModal();
			DrawObjectFlagModal();
			if (openUnsavedPopup)
			{
				ImGui.OpenPopup("Unsaved changes");
				openUnsavedPopup = false;
			}

			if (openSaveAsPopup)
			{
				ImGui.OpenPopup("Save scene as");
				openSaveAsPopup = false;
			}

			DrawSceneMergeModal();

			ImGui.SetNextWindowPos(EditorGui.ViewportCenter(), ImGuiCond.Appearing, new NVector2(0.5f, 0.5f));
			if (ImGui.BeginPopupModal("Unsaved changes", ImGuiWindowFlags.AlwaysAutoResize))
			{
				ImGui.Text($"The scene '{Scene?.Name}' has unsaved changes.");
				ImGui.Spacing();
				if (EditorGui.Button("Save", new NVector2(110, 0)))
				{
					ImGui.CloseCurrentPopup();
					Action continuation = pendingAfterSave;
					if (string.IsNullOrEmpty(Scene?.Path))
					{
						openSaveAsPopup = true;
					}
					else
					{
						pendingAfterSave = null;
						SaveSceneTo(Scene.Path);
						continuation?.Invoke();
					}
				}

				ImGui.SameLine();
				if (EditorGui.Button("Don't save", new NVector2(110, 0)))
				{
					ImGui.CloseCurrentPopup();
					Action continuation = pendingAfterSave;
					pendingAfterSave = null;
					SceneDirty = keepChangesNotSaved && SceneDirty;
					keepChangesNotSaved = false;
					continuation?.Invoke();
				}

				ImGui.SameLine();
				if (EditorGui.Button("Cancel", new NVector2(110, 0)))
				{
					ImGui.CloseCurrentPopup();
					pendingAfterSave = null;
				}

				ImGui.EndPopup();
			}

			ImGui.SetNextWindowPos(EditorGui.ViewportCenter(), ImGuiCond.Appearing, new NVector2(0.5f, 0.5f));
			if (ImGui.BeginPopupModal("Save scene as", ImGuiWindowFlags.AlwaysAutoResize))
			{
				ImGui.Text("Asset path (inside the project's Assets folder):");
				ImGui.SetNextItemWidth(420);
				EditorGui.InputText("##path", ref saveAsPath, 260);
				if (EditorGui.Button("Save", new NVector2(110, 0)) && !string.IsNullOrWhiteSpace(saveAsPath))
				{
					ImGui.CloseCurrentPopup();
					SaveSceneTo(saveAsPath);
				}

				ImGui.SameLine();
				if (EditorGui.Button("Cancel", new NVector2(110, 0)))
				{
					ImGui.CloseCurrentPopup();
					pendingAfterSave = null;
				}

				ImGui.EndPopup();
			}
		}

		private void DrawMainMenu()
		{
			if (!ImGui.BeginMainMenuBar())
			{
				return;
			}

			// While the project loads the menus and the play controls are disabled; the status says what loads.
			bool loading = projectLoad != null;
			if (loading)
			{
				ImGui.BeginDisabled();
			}

			DrawMenus();
			DrawPlayControls();
			if (loading)
			{
				ImGui.EndDisabled();
			}

			DrawStatus();
			ImGui.EndMainMenuBar();
		}

		/// <summary>The menus of the main menu bar: the editor's actions (<see cref="Actions" />) and the editor scripts' items.</summary>
		private void DrawMenus()
		{
			// The built-in actions (EditorApplication.Actions.cs), then the editor scripts' items of each menu.
			foreach (string menu in new[] { "File", "Edit", "Assets", "GameObject", "Window" })
			{
				if (EditorMenu.Begin(menu))
				{
					Actions.DrawMenu(menu);
					Extensions.DrawMenuItems(menu);
					EditorMenu.End();
				}
			}

			// Menus of the project's editor scripts ([MenuItem("Tools/...")]).
			Extensions.DrawExtraMenus();
		}

		/// <summary>GameObject > ... entries under <paramref name="parent" /> (the hierarchy's context menu; null: the scene's root).</summary>
		public void DrawCreateMenu(Transform parent)
		{
			Actions.DrawMenu("GameObject", action =>
			{
				createParent = parent;
				try
				{
					EditorActions.InvokeFromMenu(action);
				}
				finally
				{
					createParent = null;
				}
			});
		}

		/// <summary>A vector of the 2D physics plane (x and y in the plane, depth along its normal): XY → (x, y, depth), XZ → (x, depth, y).</summary>
		private static Vector3 Planar(float x, float y, float depth)
		{
			return ProjectSettings.Current.Physics2D.SimulationPlane == SimulationPlane2D.XZ ? new Vector3(x, depth, y) : new Vector3(x, y, depth);
		}

		private void DrawPlayControls()
		{
			float button = ImGui.GetFrameHeight() * 1.5f;
			float width = button * 3f + ImGui.GetStyle().ItemSpacing.X * 2f;
			ImGui.SetCursorPosX((ImGui.GetWindowWidth() - width) * 0.5f);
			bool playing = IsPlaying;
			string playTip = playing ? "Stop (Ctrl+P)" : playAfterCompile ? "Plays when the scripts have compiled without errors (Ctrl+P cancels)" : "Play (Ctrl+P)";
			if (EditorGui.IconButton("play", playing ? Icon.Stop : Icon.Play, playing || playAfterCompile, playTip)) TogglePlay();
			ImGui.BeginDisabled(!playing);
			bool paused = PlayState == PlayState.Paused;
			if (EditorGui.IconButton("pause", Icon.Pause, paused, paused ? "Resume (Ctrl+Shift+P)" : "Pause (Ctrl+Shift+P)")) TogglePause();
			if (EditorGui.IconButton("step", Icon.Step, false, "Step one frame")) Step();
			ImGui.EndDisabled();
		}

		private void DrawStatus()
		{
			string status = projectLoad != null ? LoadingText() : reserializer?.Status ?? Scripts?.StatusText;
			if (string.IsNullOrEmpty(status))
			{
				return;
			}

			// Loading the project and reserializing are work going on; the scripts say their own state. The icon (spinning
			// while it works, a check in green, a cross in red) stands at the bar's right end, where it stays whatever the
			// text's length, and the text ends before it, in the same green or red.
			ActivityState state = projectLoad != null || reserializer?.Status != null ? ActivityState.Working : Scripts?.StatusState ?? ActivityState.None;
			const float margin = 8f;
			float icon = ImGui.GetTextLineHeight();
			float gap = ImGui.GetStyle().ItemSpacing.X;
			ImGui.SetCursorPosX(ImGui.GetWindowWidth() - margin - icon - gap - ImGui.CalcTextSize(status).X);
			switch (state)
			{
				case ActivityState.Succeeded:
					ImGui.TextColored(EditorStyle.Added, status);
					break;
				case ActivityState.Failed:
					ImGui.TextColored(EditorStyle.Error, status);
					break;
				default:
					ImGui.TextDisabled(status);
					break;
			}

			if (state != ActivityState.None)
			{
				// Centred on the text as it was drawn (the bar puts its text below the cursor by its own offset).
				NVector2 min = ImGui.GetItemRectMin();
				NVector2 max = ImGui.GetItemRectMax();
				var center = new NVector2(ImGui.GetWindowPos().X + ImGui.GetWindowWidth() - margin - icon * 0.5f, (min.Y + max.Y) * 0.5f);
				EditorGui.ActivityIcon(ImGui.GetWindowDrawList(), center, icon * 0.42f, state);
			}
		}

		private void HandleShortcuts()
		{
			ImGuiIOPtr io = ImGui.GetIO();
			if (io.WantTextInput)
			{
				return;
			}

			bool ctrl = io.KeyCtrl;
			bool shift = io.KeyShift;
			if (vfxGraphWindow.IsFocused || animatorWindow.IsFocused || animationWindow.IsFocused || timelineWindow.IsFocused)
			{
				// The graph windows handle duplicate and delete themselves, the VFX Graph window also its own save; saving the
				// scene, undo and redo stay global.
				if (ctrl && !vfxGraphWindow.IsFocused && ImGui.IsKeyPressed(ImGuiKey.S, false))
				{
					if (shift) SaveSceneAs();
					else SaveScene();
				}
				else if (ctrl && ImGui.IsKeyPressed(ImGuiKey.Z, false))
				{
					if (shift) RedoLast();
					else UndoLast();
				}
				else if (ctrl && ImGui.IsKeyPressed(ImGuiKey.Y, false)) RedoLast();
				else if (ctrl && ImGui.IsKeyPressed(ImGuiKey.P, false)) TogglePlay();

				return;
			}

			if (ctrl && ImGui.IsKeyPressed(ImGuiKey.S, false))
			{
				if (shift) SaveSceneAs();
				else SaveScene();
			}
			else if (ctrl && ImGui.IsKeyPressed(ImGuiKey.N, false)) NewScene();
			else if (ctrl && ImGui.IsKeyPressed(ImGuiKey.Z, false))
			{
				if (shift) RedoLast();
				else UndoLast();
			}
			else if (ctrl && ImGui.IsKeyPressed(ImGuiKey.Y, false)) RedoLast();
			else if (ctrl && ImGui.IsKeyPressed(ImGuiKey.P, false))
			{
				if (shift) TogglePause();
				else TogglePlay();
			}
			else if (ctrl && shift && ImGui.IsKeyPressed(ImGuiKey.B, false)) ShowBuildWindow();
			// Duplicate, copy, paste and delete act on what the inspector shows (the selected objects, else the selected
			// files), wherever the focus is (the user's rule, 2026-12-18); not while a popup or a menu is open (its own keys:
			// the delete dialog's Delete confirms). A folder picked in the Project panel is the panel's own (nothing shown).
			else if (!ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel))
			{
				if (ctrl && ImGui.IsKeyPressed(ImGuiKey.D, false)) DuplicateSelected();
				else if (ctrl && ImGui.IsKeyPressed(ImGuiKey.C, false)) CopySelected();
				else if (ctrl && ImGui.IsKeyPressed(ImGuiKey.V, false)) Paste();
				else if (!ctrl && ImGui.IsKeyPressed(ImGuiKey.Delete, false)) DeleteInspected();
			}
		}

		/// <summary>Docks <paramref name="window" /> where <paramref name="target" /> is docked (test runs: dockwindow=).</summary>
		private static unsafe void DockInto(string window, string target)
		{
			ImGuiWindowPtr targetWindow = ImGuiP.FindWindowByName(target);
			if (targetWindow.Handle == null || targetWindow.DockId == 0)
			{
				Debug.LogWarning("[Test] Cannot dock " + window + ": " + target + " is no docked window");
				return;
			}

			ImGuiP.DockBuilderDockWindow(window, targetWindow.DockId);
			Debug.Log("[Test] Docked " + window + " with " + target);
		}

		private unsafe void BuildDefaultLayout(uint dockspace)
		{
			ImGuiP.DockBuilderRemoveNode(dockspace);
			ImGuiP.DockBuilderAddNode(dockspace, (ImGuiDockNodeFlags)(1 << 10));
			ImGuiP.DockBuilderSetNodeSize(dockspace, ImGui.GetMainViewport().Size);

			uint center = dockspace;
			uint right = ImGuiP.DockBuilderSplitNode(center, ImGuiDir.Right, 0.25f, null, &center);
			uint left = ImGuiP.DockBuilderSplitNode(center, ImGuiDir.Left, 0.22f, null, &center);
			uint bottom = ImGuiP.DockBuilderSplitNode(center, ImGuiDir.Down, 0.28f, null, &center);

			ImGuiP.DockBuilderDockWindow("Hierarchy", left);
			ImGuiP.DockBuilderDockWindow("Inspector", right);
			ImGuiP.DockBuilderDockWindow("Lighting", right);
			ImGuiP.DockBuilderDockWindow("Project", bottom);
			ImGuiP.DockBuilderDockWindow("Console", bottom);
			ImGuiP.DockBuilderDockWindow("Scene", center);
			ImGuiP.DockBuilderDockWindow("Game", center);
			ImGuiP.DockBuilderFinish(dockspace);
		}

		private void UpdateTitle()
		{
			string title = Project == null
				? "LELEngine Editor"
				: projectLoad != null
					? $"LELEngine Editor - {Project.Name} - loading"
				: Stage != null
					? $"LELEngine Editor - {Project.Name} - Prefab: {Stage.Name}{(SceneDirty ? " *" : "")}"
					: $"LELEngine Editor - {Project.Name} - {Scene?.Name ?? "no scene"}{(SceneDirty ? " *" : "")}{(IsPlaying ? " [Playing]" : "")}";
			if (title != lastTitle)
			{
				lastTitle = title;
				Window.Title = title;
			}
		}

		/// <summary>
		///     The asset watcher's word (its thread): <paramref name="written" /> is the file whose contents changed, null for
		///     anything else (made, deleted, moved, events lost). Noted before the flag: the import clears the flag, then takes
		///     the notes, so a change is never left behind.
		/// </summary>
		private void OnAssetsChanged(string written)
		{
			if (written != null)
			{
				changedAssets.Written(written);
			}
			else
			{
				changedAssets.Everything();
			}

			assetsChangedAt = Time.timeD;
			assetsChanged = true;
		}

		/// <summary>
		///     Asked once a frame: is the editor in front, or is an import asked for still going (<see cref="ImportsPaused" />)?
		///     Back in front with changes waiting, one console line says they import now.
		/// </summary>
		private void UpdateImportsPaused()
		{
			if (importingOnRequest && !ImportWorkLeft)
			{
				importingOnRequest = false;
			}

			bool paused = !importingOnRequest && !EditorFocus.IsInFront(Window);
			if (paused == ImportsPaused)
			{
				return;
			}

			ImportsPaused = paused;
			if (!paused && ChangesWaiting)
			{
				Debug.Log("[Editor] Back in front: importing the files changed meanwhile");
			}
		}

		/// <summary>Files changed on disk the editor has noted and not imported yet.</summary>
		private bool ChangesWaiting => assetsChanged || settingsChanged || sceneChangedOnDisk || Scripts != null && Scripts.WaitsForBuild || UIReloadReady;

		/// <summary>
		///     UI files changed while a script build ran, failed or waited, and that build is now done: their reload is due. It
		///     is import work like the rest, so an editor that is not in front (an automated one) runs it at the next command.
		/// </summary>
		private bool UIReloadReady => uiReloadPending && Scripts is { IsIdle: true, HasErrors: false };

		/// <summary>The open scene's file changed on disk and its reload waits only for its moment (not for play or prefab mode, or a merge).</summary>
		private bool SceneReloadWaiting => sceneChangedOnDisk && !IsPlaying && Stage == null && pendingMerge == null;

		/// <summary>An import has work left: changes noted, a build running or waiting, the scene's reload.</summary>
		private bool ImportWorkLeft => assetsChanged || settingsChanged || Scripts != null && Scripts.IsCompiling || SceneReloadWaiting || UIReloadReady;

		/// <summary>
		///     A command of the automation comes (CLI, <c>-script</c>): it is the automation coming back to the editor, as the user
		///     comes back to an editor in front, so what changed on disk meanwhile imports now, before the command runs, and the
		///     editor imports as in front until it is done (the build and the scene's reload included). An automated run is never
		///     in front: its changes wait for this. In front the editor imports by itself.
		/// </summary>
		public void ImportPendingChanges()
		{
			if (!ImportsPaused || !ChangesWaiting || Project == null || projectLoad != null || reserializer != null)
			{
				return;
			}

			Debug.Log("[Editor] A command came: importing the files changed meanwhile");
			ImportNow(false);
		}

		/// <summary>
		///     Imports what changed on disk now, in front or not, without the watchers' moment to settle (Assets > Refresh, the
		///     automation's refresh): assets (the files compared with what is loaded), project settings, the open scene, a build
		///     of changed scripts (also when the watcher has not told yet).
		/// </summary>
		public void ImportChangesNow()
		{
			if (Project == null || projectLoad != null || reserializer != null)
			{
				return;
			}

			// Asked for: the whole project is looked at, whatever the watcher told.
			changedAssets.Everything();
			assetsChanged = true;
			ImportNow(true);
		}

		/// <summary>A test hook wrote a file outside the editor's own saving: the next frame imports it (<see cref="ImportChangesNow" />).</summary>
		public void RequestImport()
		{
			importRequested = true;
		}

		private void ImportNow(bool checkScripts)
		{
			importingOnRequest = true;
			ImportsPaused = false;
			if (assetsChanged)
			{
				assetsChangedAt = double.MinValue;
				RefreshAssetsIfChanged();
			}

			if (settingsChanged)
			{
				settingsChangedAt = double.MinValue;
				RefreshSettingsIfChanged();
			}

			Scripts?.BuildChangedNow(checkScripts);
			ReloadSceneIfChangedOnDisk();
		}

		/// <summary>
		///     The Console's sticky shader errors follow the shader import's (<see cref="ShaderImport.Errors" />): those gone
		///     go, the new ones are added (and written to the log once).
		/// </summary>
		private void ShowShaderImportErrors()
		{
			if (Log == null)
			{
				return;
			}

			List<ShaderImport.Error> current = ShaderImport.Errors();
			var keys = new HashSet<string>(current.Select(error => error.Text + "\n" + error.File), StringComparer.Ordinal);
			Log.RemoveSticky(ShaderImport.ConsoleOwner, entry => !keys.Contains(entry.Text + "\n" + entry.File));
			var shown = new HashSet<string>(Log.StickyOf(ShaderImport.ConsoleOwner).Select(entry => entry.Text + "\n" + entry.File), StringComparer.Ordinal);
			foreach (ShaderImport.Error error in current)
			{
				if (shown.Add(error.Text + "\n" + error.File))
				{
					Log.Add(error.Text, LogType.Error, error.File, error.Line, true, ShaderImport.ConsoleOwner);
				}
			}
		}

		// The store of the meshes' fields for an import that makes them: none without UI, nor for a GI that never reads them
		// (a field something asks for after all is built then and kept, DistanceFieldAtlas.Store).
		private DistanceFieldBaker.Store ImportedFields => HasUI && ProjectSettings.Current.GI.UsesDistanceFields ? distanceFields : null;

		/// <summary>
		///     The assets' full import (<see cref="AssetPreimport" />) of those of <paramref name="assetPaths" /> (null: every
		///     asset of the project) whose caches are missing or outdated (<paramref name="force" />: all of them). Batch
		///     editors (no UI: tests, the automation, builds) import only models: a build bakes what it ships, and a fresh
		///     Library (a CI's) would bake every image and field of the project first, the fields on a software renderer.
		/// </summary>
		private AssetPreimport CreatePreimport(IEnumerable<string> assetPaths, bool force, bool verifyMaterials)
		{
			return new AssetPreimport(HasUI ? textureBakes : null, ImportedFields, assetPaths, force, verifyMaterials,
				HasUI && ShaderImport.Enabled ? new ShaderImport(Project, assetPaths, force) : null);
		}

		/// <summary>
		///     The full import of these assets now (<see cref="AssetPreimport" />: a model imported, an image baked as builds
		///     ship it, the meshes' distance fields), as when they are added: Apply of import settings, Reimport
		///     (<paramref name="force" />: made again even when current). The caller reloads what holds them. Main thread.
		/// </summary>
		public void ImportAssetsNow(IEnumerable<string> assetPaths, bool force)
		{
			if (Project == null || !AssetsReady)
			{
				return;
			}

			AssetPreimport preimport = CreatePreimport(assetPaths, force, false);
			preimport.FindWork();
			preimport.RunNow("Importing assets");
		}

		/// <summary>
		///     Assets new or changed on disk get their full import now (<see cref="AssetPreimport" />: models with their
		///     materials extracted when their settings ask, images baked, the meshes' distance fields), not when something
		///     first uses them; a loaded model is replaced by its new import (the scene reloads, not in play mode).
		/// </summary>
		/// <param name="changes">
		///     What the watcher saw written: the look goes over those models, the images of those folders and, when a shader,
		///     a material or a graph is among them, the shaders; over every asset when it is not known file by file.
		/// </param>
		private void ImportChangedAssets(ChangedAssets.Set changes)
		{
			var loaded = new List<string>();
			if (changes.AnyImport)
			{
				AssetPreimport preimport = changes.Everything
					? CreatePreimport(null, false, false)
					: new AssetPreimport(HasUI ? textureBakes : null, ImportedFields, changes.ImportScope(), false, false,
						changes.Shaders && HasUI && ShaderImport.Enabled ? new ShaderImport(Project, null, false) : null);
				preimport.FindWork();
				preimport.RunNow("Importing assets");
				loaded = preimport.ImportedModels.FindAll(ModelAssets.IsLoaded);
			}

			if (!IsPlaying)
			{
				// Mesh assets (.mesh) are not imported: the loaded ones whose file changed (a checkout, another program)
				// are read again the same way.
				List<string> meshes = ModelAssets.TakeChangedMeshFiles();
				if (meshes.Count > 0)
				{
					loaded.AddRange(meshes);
					Debug.Log("[Editor] Reloaded (changed on disk): " + string.Join(", ", meshes));
				}
			}

			if (loaded.Count > 0 && !IsPlaying)
			{
				ReloadScene(() => loaded.ForEach(ModelAssets.Unload));
				Lighting.GI.InvalidateStatic();
			}
		}

		private void RefreshAssetsIfChanged()
		{
			// Debounced: copying a folder raises many events.
			if (!assetsChanged || Time.timeD - assetsChangedAt < 0.5)
			{
				return;
			}

			assetsChanged = false;
			ChangedAssets.Set changes = changedAssets.Take();
			// A quiet task: looking at what changed shows no bar (the editor's own saves come here too, with nothing to
			// import). The bar shows once something is imported (the assets' full import, models and images imported again,
			// the scene's reload: each begins its task inside this one, which the import fills).
			using Progress.Scope progress = Progress.BeginQuiet("Importing changed files");
			if (changes.Index)
			{
				AssetDatabase.Refresh(true);
			}

			progress.Report(0, 1);
			ImportChangedAssets(changes);
			progress.Report(-1f);
			AssetsVersion++;
			// Never bind a new layout to old handlers while a matching game build
			// is in flight, failed, or waiting for the end of play mode.
			if (Scripts == null || Scripts.IsIdle && !Scripts.HasErrors) ReloadUI();
			else uiReloadPending = true;
			// ScriptableObject assets changed outside the editor: the loaded instances read their files again.
			ScriptableObjectAssets.ReloadChanged();
			// Shaders (their includes too), materials, images, physics materials, VFX graphs, clips and controllers changed
			// outside: the loaded objects read their files again in place, so scenes and windows holding them follow.
			ReloadChangedAssets();
			// Prefab files changed outside the editor: the scene's instances of them are rebuilt.
			RefreshPrefabsIfChanged();
			// Audio files changed outside: clips re-read on use, the banks rebuilt (the audio's own document is in
			// ProjectSettings: RefreshSettingsIfChanged).
			List<string> changedClips = LELEngine.Audio.AudioClip.ReloadChanged();
			if (changedClips.Count > 0)
			{
				LELEngine.Audio.AudioSystem.ReloadFromProject();
			}

			NotifySceneChanged();
			CheckSceneOnDisk();
		}

		private void ReloadUI()
		{
			uiReloadPending = false;
			UIElements.UIAssets.ReloadChanged();
		}

		/// <summary>
		///     The loaded assets whose files changed on disk read them again into the same objects (shaders first: the
		///     materials read after them add the properties a shader gained); one console line lists them.
		/// </summary>
		private void ReloadChangedAssets()
		{
			var reloaded = new List<string>();
			List<LELEngine.Shaders.ShaderProgram> shaders = InternalStorage.ReloadChangedShaders();
			if (shaders.Count > 0)
			{
				LELEngine.Shaders.ShaderProgram.FinishStartedBuilds();
				foreach (LELEngine.Shaders.ShaderProgram shader in shaders)
				{
					reloaded.Add(shader.AssetPath);
					if (!shader.IsLinked)
					{
						Debug.LogError($"[Editor] {shader.AssetPath} changed on disk and does not build:\n{shader.BuildLog}");
					}
				}
			}

			foreach (LELEngine.Shaders.Material material in InternalStorage.ReloadChangedMaterials())
			{
				reloaded.Add(material.AssetPath);
			}

			reloaded.AddRange(TextureAssets.ReloadChanged());
			foreach (PhysicsMaterial2D material in PhysicsMaterial2D.ReloadChanged())
			{
				reloaded.Add(material.AssetPath);
			}

			foreach (LELEngine.VFX.VfxGraph graph in LELEngine.VFX.VfxGraph.ReloadChanged())
			{
				reloaded.Add(graph.AssetPath);
			}

			foreach (LELEngine.Animation.AnimationClip clip in LELEngine.Animation.AnimationClip.ReloadChanged())
			{
				reloaded.Add(clip.AssetPath);
			}

			foreach (LELEngine.Animation.AnimatorController controller in LELEngine.Animation.AnimatorController.ReloadChanged())
			{
				reloaded.Add(controller.AssetPath);
			}

			foreach (LELEngine.Animation.TimelineAsset timeline in LELEngine.Animation.TimelineAsset.ReloadChanged())
			{
				reloaded.Add(timeline.AssetPath);
			}

			if (reloaded.Count == 0)
			{
				return;
			}

			// An image may be both a texture and a UI image.
			reloaded = reloaded.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
			foreach (string path in reloaded)
			{
				AssetThumbnails.Invalidate(path);
			}

			Lighting.GI.InvalidateStatic();
			Debug.Log("[Editor] Reloaded (changed on disk): " + string.Join(", ", reloaded));
		}

		private void OnSettingsChanged()
		{
			settingsChangedAt = Time.timeD;
			settingsChanged = true;
		}

		/// <summary>
		///     The project's audio document changed outside (git, a text editor): read again in place, so the studio, the
		///     inspectors and the banks follow; not while the Audio Studio holds unsaved edits (its Save writes them over).
		/// </summary>
		private void RefreshAudioIfChanged()
		{
			LELEngine.Audio.AudioProject audio = LELEngine.Audio.AudioProject.Current;
			if (audio == null || !audio.ChangedOnDisk || (audioStudio != null && audioStudio.IsOpen && audioStudio.Studio.Dirty))
			{
				return;
			}

			if (!audio.ReloadIfChanged())
			{
				if (audio.ChangedOnDisk)
				{
					// Still being written (a checkout): try again shortly.
					OnSettingsChanged();
				}

				return;
			}

			if (audioStudio != null && audioStudio.IsOpen)
			{
				audioStudio.Studio.OnProjectReloaded();
			}

			if (LELEngine.Audio.AudioSystem.SourceProject != audio)
			{
				OpenAudioProjectForEditor();
			}
			else
			{
				LELEngine.Audio.AudioSystem.ReloadFromProject();
			}

			Debug.Log("[Editor] Reloaded the audio (changed on disk)");
		}

		/// <summary>Project.json, ProjectSettings.asset and the audio (Audio.lelaudio) changed outside the editor: read them again (debounced).</summary>
		private void RefreshSettingsIfChanged()
		{
			if (!settingsChanged || Time.timeD - settingsChangedAt < 0.5)
			{
				return;
			}

			settingsChanged = false;
			// Reading it again is harmless when the editor wrote it itself.
			if (File.Exists(Project.SettingsFile))
			{
				Project.ReloadSettingsFile();
			}

			RefreshAudioIfChanged();
			string file = Project.ProjectSettingsFile;
			FileStamp stamp = FileStamp.Of(file);
			if (stamp == projectSettingsStamp || !File.Exists(file))
			{
				return;
			}

			ProjectSettings settings;
			try
			{
				settings = Documents.ReadObject(File.ReadAllBytes(file), typeof(ProjectSettings), new ProjectSettings()) as ProjectSettings;
			}
			catch (IOException)
			{
				// Still being written (a checkout): try again shortly.
				OnSettingsChanged();
				return;
			}
			catch (Exception e)
			{
				projectSettingsStamp = stamp;
				Debug.LogError("[Editor] ProjectSettings.asset changed on disk but cannot be read (" + e.Message + "); keeping the current settings");
				return;
			}

			projectSettingsStamp = stamp;
			if (settings == null)
			{
				return;
			}

			// An edit in progress belongs to the settings being replaced.
			Edits.Cancel();
			ProjectSettings.Use(settings);
			OpenAudioProjectForEditor();
			NotifySceneChanged();
			Debug.Log("[Editor] Reloaded the project settings (changed on disk)");
		}

		private void SaveEditorState()
		{
			// Not before the project finished loading: its state is not read yet (see projectReady).
			if (Project != null && projectReady)
			{
				Edits.SaveWaiting();
				if (EditorStateWritable)
				{
					SceneView.SaveState(Project);
				}

				if (!automated)
				{
					Extensions.SaveOpenWindows(Project);
				}

				SaveWindowStates();
				hierarchy.SaveState();
				// The docking layout with the front tab of every dock (ImGui saves it on its own only when a window moves).
				Window?.Controller?.SaveLayout();
			}
		}

		/// <summary>
		///     Every frame: the editor's own state follows its changes, like its preferences. Checked a few times a second, and
		///     written once nothing is held down (a camera or a panel being moved writes when it stops).
		/// </summary>
		private void UpdateEditorState()
		{
			double now = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
			if (!HasUI || !WindowStatesWritable || Project == null || restoreWindowsPending || now < nextStateCheck)
			{
				return;
			}

			nextStateCheck = now + EditorStateCheckInterval;
			if (ImGui.IsAnyMouseDown() || ImGui.IsAnyItemActive())
			{
				return;
			}

			if (EditorStateWritable)
			{
				SceneView.SaveStateIfChanged(Project);
			}

			if (!IsPlaying && !automated)
			{
				Extensions.SaveOpenWindowsIfChanged(Project);
			}

			SaveWindowStatesIfChanged();
		}

		// ---------------------------------------------------------------- window states

		/// <summary>
		///     Writes which built-in windows are open (closed ones too) next to the docking layout (Layout.ini keeps where
		///     each one is, also while closed): the panels, Project Settings and its tab, VFX Graph and the graph it shows,
		///     the UI Builder; into the project's UserSettings/Windows.json, with the scene open last. The project's scripted
		///     windows are saved by <see cref="EditorExtensions" />.
		/// </summary>
		private void SaveWindowStates()
		{
			if (!WindowStatesWritable || Project == null)
			{
				return;
			}

			var states = new WindowStates();
			FillWindowStates(states);
			states.Save(WindowStatesFile);
			savedStates = states;
			savedWindowStates = CurrentWindowStates();
		}

		/// <summary>Writes the states when they differ from what was written last.</summary>
		private void SaveWindowStatesIfChanged()
		{
			if (CurrentWindowStates() != savedWindowStates)
			{
				SaveWindowStates();
			}
		}

		/// <summary>The states as they are now, as text to compare.</summary>
		private string CurrentWindowStates()
		{
			var states = new WindowStates();
			FillWindowStates(states);
			return System.Text.Json.JsonSerializer.Serialize(states);
		}

		private void FillWindowStates(WindowStates states)
		{
			states.Open["Scene"] = SceneView.Open;
			states.Maximized = SceneView.Maximized ? "Scene" : null;
			states.Open["Game"] = GameView.Open;
			states.Open["Hierarchy"] = hierarchy.Open;
			states.Open["Inspector"] = inspector.Open;
			states.Open["Project"] = projectPanel.Open;
			states.Open["Console"] = consolePanel.Open;
			states.Open["Lighting"] = lightingPanel.Open;
			states.Open["Navigation"] = navigationPanel.Open;
			states.Open["Project Settings"] = projectSettingsWindow.Open;
			states.ProjectSettingsTab = projectSettingsWindow.CurrentTab.ToString();
			states.Open["VFX Graph"] = vfxGraphWindow.Open;
			states.Open["Animator"] = animatorWindow.Open;
			states.Open["Animation"] = animationWindow.Open;
			states.Open["Timeline"] = timelineWindow.Open;
			states.Open["Input Manager"] = inputManagerWindow.Open;
			states.Open["Test Runner"] = testRunnerWindow.Open;
			states.Open["Mesh Baker"] = meshBakerWindow.Open;
			// What a window showed stays while it shows nothing (the file is written whole now: keep the last one's).
			WindowStates saved = savedStates;
			states.VfxGraph = vfxGraphWindow.Document?.AssetPath ?? saved?.VfxGraph;
			states.Animator = animatorWindow.Document?.AssetPath ?? saved?.Animator;
			states.AnimationClip = animationWindow.Document?.AssetPath ?? saved?.AnimationClip;
			states.Timeline = timelineWindow.Document?.AssetPath ?? saved?.Timeline;
			states.LastScene = lastScene ?? saved?.LastScene;
			states.ReloadScriptsOnPlay = reloadScriptsOnPlay;

			states.Open["UI Builder"] = uiBuilder != null && uiBuilder.IsOpen;
			states.Open["Audio Studio"] = audioStudio != null && audioStudio.IsOpen;
		}

		/// <summary>Opens and closes the built-in windows as they were saved (the first frame of a project).</summary>
		private void RestoreWindowStates()
		{
			WindowStates states = WindowStates.Load(WindowStatesFile);
			if (states == null)
			{
				return;
			}

			bool Saved(string name, bool fallback) => states.Open.TryGetValue(name, out bool open) ? open : fallback;
			SceneView.Open = Saved("Scene", true);
			SceneView.Maximized = SceneView.Open && states.Maximized == "Scene";
			GameView.Open = Saved("Game", true);
			hierarchy.Open = Saved("Hierarchy", true);
			inspector.Open = Saved("Inspector", true);
			projectPanel.Open = Saved("Project", true);
			consolePanel.Open = Saved("Console", true);
			lightingPanel.Open = Saved("Lighting", true);
			navigationPanel.Open = Saved("Navigation", false);
			inputManagerWindow.Open = Saved("Input Manager", false);
			testRunnerWindow.Open = Saved("Test Runner", false);
			meshBakerWindow.Open = Saved("Mesh Baker", false);
			if (Saved("Project Settings", false))
			{
				projectSettingsWindow.Restore(Enum.TryParse(states.ProjectSettingsTab, out ProjectSettingsWindow.Tab tab) ? tab : ProjectSettingsWindow.Tab.Lighting);
			}

			try
			{
				string Existing(string path) => !string.IsNullOrEmpty(path) && File.Exists(AssetDatabase.ToAbsolute(path)) ? path : null;
				if (Saved("VFX Graph", false))
				{
					OpenVfxGraph(Existing(states.VfxGraph));
				}

				if (Saved("Animator", false))
				{
					OpenAnimator(Existing(states.Animator));
				}

				if (Saved("Animation", false))
				{
					OpenAnimationWindow(Existing(states.AnimationClip));
				}

				if (Saved("Timeline", false))
				{
					OpenTimeline(Existing(states.Timeline));
				}

				if (Saved("UI Builder", false))
				{
					OpenUIBuilder(null);
				}

				if (Saved("Audio Studio", false))
				{
					OpenAudioStudio();
				}
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Editor] Cannot reopen a window: " + e.Message);
			}
		}

		/// <summary>
		///     The built-in windows' open state and what they showed, the scene open last, Reload Scripts On Play: the project's
		///     UserSettings/Windows.json (windows.json in the editor's data folder for every project before 2026-12-21).
		/// </summary>
		private sealed class WindowStates
		{
			public Dictionary<string, bool> Open { get; set; } = new Dictionary<string, bool>();
			public string ProjectSettingsTab { get; set; }

			/// <summary>The maximized window ("Scene"), null when none.</summary>
			public string Maximized { get; set; }

			/// <summary>The graph the VFX Graph window showed.</summary>
			public string VfxGraph { get; set; }

			/// <summary>The controller the Animator window showed.</summary>
			public string Animator { get; set; }

			/// <summary>The clip the Animation window showed.</summary>
			public string AnimationClip { get; set; }

			/// <summary>The timeline the Timeline window showed.</summary>
			public string Timeline { get; set; }

			/// <summary>The scene open last (the user's, so not in Project.json).</summary>
			public string LastScene { get; set; }

			/// <summary>Edit > Reload Scripts On Play.</summary>
			public bool ReloadScriptsOnPlay { get; set; } = true;

			public static WindowStates Load(string file)
			{
				try
				{
					WindowStates states = file != null && File.Exists(file) ? System.Text.Json.JsonSerializer.Deserialize<WindowStates>(File.ReadAllText(file)) : null;
					if (states != null)
					{
						states.Open ??= new Dictionary<string, bool>();
					}

					return states;
				}
				catch (Exception e) when (e is IOException || e is System.Text.Json.JsonException || e is UnauthorizedAccessException)
				{
					return null;
				}
			}

			public void Save(string file)
			{
				try
				{
					UserSettings.PrepareFolder(file);
					File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(this, new System.Text.Json.JsonSerializerOptions
					{
						WriteIndented = true,
						DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
					}));
				}
				catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
				{
					Debug.LogWarning("[Editor] Cannot save the open windows: " + e.Message);
				}
			}
		}

		private static bool HasStaticRenderer(GameObject go)
		{
			MeshRenderer renderer = go.GetComponent<MeshRenderer>();
			if (renderer != null && renderer.IsStatic)
			{
				return true;
			}

			foreach (Transform child in go.transform.Children)
			{
				if (HasStaticRenderer(child.gameObject))
				{
					return true;
				}
			}

			return false;
		}

		/// <summary>
		///     The keyboard is the game's: play mode (playing or paused) with the Game view focused. The editor's UI then gets
		///     no key presses and no typed text but its play shortcuts (<see cref="IsPlayShortcut" />): Tab, Escape, Space,
		///     the arrows (ImGui's keyboard navigation), Ctrl+Tab (its window switching), Ctrl+S / Z / D, Delete, F and every
		///     window's own keys belong to the game. Another window clicked gives the editor its keyboard back.
		/// </summary>
		private bool GameHasKeyboard => IsPlaying && GameView.HasInputFocus;

		/// <summary>Play / stop (Ctrl+P) and pause / resume (Ctrl+Shift+P): the editor's, also while the game has the keyboard.</summary>
		private static bool IsPlayShortcut(KeyboardKeyEventArgs e)
		{
			const LELEngine.Windowing.KeyModifiers control = LELEngine.Windowing.KeyModifiers.Control;
			const LELEngine.Windowing.KeyModifiers chord = control | LELEngine.Windowing.KeyModifiers.Alt
				| LELEngine.Windowing.KeyModifiers.Super;
			return e.Key == LELEngine.Windowing.Keys.P && (e.Modifiers & chord) == control;
		}

		// The main window's ImGui context (ImGuiController.KeyPressFilter). The play shortcuts reach it as any key and
		// HandleShortcuts runs them in the next frame, so the decision here never depends on which handler of the window's
		// event runs first.
		private bool UIReceivesKeyPress(KeyboardKeyEventArgs e)
		{
			return !GameHasKeyboard || IsPlayShortcut(e);
		}

		// Game input: keys reach the game only while it plays and the game view has focus; the play shortcuts are the editor's.
		private void OnWindowKeyDown(KeyboardKeyEventArgs e)
		{
			if (PlayState == PlayState.Playing && GameView.HasInputFocus && !IsPlayShortcut(e))
			{
				Input.Input_KeyDown(e);
			}
		}

		private static void OnWindowKeyUp(KeyboardKeyEventArgs e)
		{
			Input.Input_KeyUp(e);
		}

		/// <summary>Game mouse coordinates are relative to the game view image, as in a standalone window.</summary>
		private void OnWindowMouseMove(NativeWindow source, MouseMoveEventArgs e)
		{
			System.Numerics.Vector2 origin = GameView.ImageOrigin;
			float x = e.X;
			float y = e.Y;
			if (Window.Controller?.Viewports != null)
			{
				// The image's place is the desktop's with viewports; the event's is its window's content's.
				Vector2i client = source.ClientLocation;
				x += client.X;
				y += client.Y;
			}

			Input.Input_MouseMove(new MouseMoveEventArgs(x - origin.X, y - origin.Y, e.DeltaX, e.DeltaY));
		}

		private bool GameReceivesInput => PlayState == PlayState.Playing && GameView.HasInputFocus;

		private void OnWindowMouseDown(MouseButtonEventArgs e)
		{
			if (GameReceivesInput && GameView.IsMouseOverImage)
			{
				Input.Input_MouseDown(e);
			}
		}

		private void OnWindowMouseUp(MouseButtonEventArgs e)
		{
			if (GameReceivesInput)
			{
				Input.Input_MouseUp(e);
			}
		}

		private void OnWindowMouseWheel(MouseWheelEventArgs e)
		{
			if (GameReceivesInput && GameView.IsMouseOverImage)
			{
				Input.Input_MouseWheel(e);
			}
		}

		private void OnWindowTextInput(TextInputEventArgs e)
		{
			if (GameReceivesInput)
			{
				Input.Input_TextInput(e);
			}
		}

		/// <summary>A run driven by a script (focus=0, hidden=1, exitframe=, screenshot=): no saved window state is used or written.</summary>
		public static bool IsAutomatedRun(string[] args)
		{
			return Array.IndexOf(args, "focus=0") >= 0 || Array.IndexOf(args, "hidden=1") >= 0
				|| Array.Exists(args, a => a.StartsWith("exitframe=", StringComparison.OrdinalIgnoreCase) || a.StartsWith("screenshot=", StringComparison.OrdinalIgnoreCase));
		}

		/// <summary>The project folder the command line names (project=folder or -projectPath folder), or null.</summary>
		public static string ProjectArgument(string[] args)
		{
			return GetValue(args, "project") ?? CommandLine.Parse(args).Get("projectpath");
		}

		/// <summary>The full path of the project folder the command line opens or creates (project=, -projectPath, newproject=), or null.</summary>
		public static string ProjectFolderArgument(string[] args)
		{
			string root = ProjectArgument(args);
			string made = root == null ? GetValue(args, "newproject") : null;
			if (made != null)
			{
				string[] parts = made.Split(';');
				root = Path.Combine(parts[0], parts.Length > 1 ? parts[1] : "NewProject");
			}

			return root == null ? null : Path.GetFullPath(root);
		}

		/// <summary>The command line opens (or creates) a project itself: the project chooser is skipped (automated runs).</summary>
		public static bool OpensProjectDirectly(string[] args)
		{
			return ProjectArgument(args) != null || GetValue(args, "newproject") != null;
		}

		private static string GetValue(string[] args, string name)
		{
			foreach (string arg in args)
			{
				int eq = arg.IndexOf('=');
				if (eq > 0 && string.Equals(arg.Substring(0, eq), name, StringComparison.OrdinalIgnoreCase))
				{
					return arg.Substring(eq + 1).Trim().Trim('"');
				}
			}

			return null;
		}

		#endregion

		#region NestedTypes

		/// <summary>Size and last write time of a file: a different stamp means someone else wrote it since (default: no file).</summary>
		private readonly record struct FileStamp(long Length, DateTime WrittenUtc)
		{
			public static FileStamp Of(string path)
			{
				try
				{
					var info = new FileInfo(path);
					return info.Exists ? new FileStamp(info.Length, info.LastWriteTimeUtc) : default;
				}
				catch (Exception)
				{
					return default;
				}
			}
		}

		#endregion
	}
}
