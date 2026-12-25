using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using LELEngine.Serialization;

namespace LELEngine.Editor
{
	/// <summary>
	///     The game scripts loaded into the editor. Edits to Assets/**/*.cs start a "dotnet build" in the background;
	///     the editor keeps working with the previous scripts meanwhile. A successful build is applied as a full
	///     reload (never a hot patch): the scene is saved to memory and unloaded, every editor cache holding script
	///     types is dropped, the collectible load context of the old assembly is unloaded, the new assembly is loaded
	///     into a fresh context and the scene is loaded back from its saved state. Compile errors keep the old
	///     scripts running. That the old context really went away is checked in the background; when something still
	///     references it, <see cref="LeakRoots" /> takes a snapshot of the process at that moment and reads the GC's own
	///     roots from it (thread stacks, handles, the finalizer queue, every static), <see cref="LeakTracer" /> finds the
	///     paths from static fields to it on the main thread, and warnings list both; a context that goes later is logged
	///     with the time it took.
	///     Scripts in Editor folders build into Game.Editor.dll (custom inspectors, editor windows, menu items), loaded
	///     into the same context after Game.dll and handed to <see cref="EditorExtensions" />.
	///     Scripts in Tests folders build into Game.Tests.dll after the game's assemblies (dotnet build of the tests'
	///     project alone), loaded into a collectible context of their own that resolves Game.dll from the game's
	///     (<see cref="TestLoadContext" />) and handed to <see cref="EditorTests" />. When only tests changed, only the
	///     tests build and reload (the scene stays); errors in the tests never keep the game scripts from reloading.
	/// </summary>
	internal sealed class ScriptDomain : IDisposable
	{
		#region PublicFields

		/// <summary>Bumped on every domain load (caches keyed by script types compare it).</summary>
		public int Version { get; private set; }

		/// <summary>The last build of the game or editor scripts failed (play mode and game builds wait for a good one).</summary>
		public bool HasErrors { get; private set; }

		public bool IsBuilding => buildTask != null;

		/// <summary>A build runs or waits to start (scripts changed): <see cref="HasErrors" /> may not tell about them yet.</summary>
		public bool IsCompiling => buildTask != null || sourcesChanged;

		/// <summary>No build running or waiting (sources changed, a requested build) and no reload waiting for play mode to end.</summary>
		public bool IsIdle => buildTask == null && !sourcesChanged && pendingReload == null;

		/// <summary>A build running or a reload waiting for play mode to end (scripts only changed on disk do not count).</summary>
		public bool HasWorkInFlight => buildTask != null || pendingReload != null;

		/// <summary>
		///     Scripts changed (or a build was asked for) and no build runs yet: it starts with the next <see cref="Update" /> that
		///     may start builds (the editor in front, <see cref="EditorApplication.ImportsPaused" />).
		/// </summary>
		public bool WaitsForBuild => sourcesChanged && buildTask == null;
		public string StatusText { get; private set; } = "";

		/// <summary>What <see cref="StatusText" /> says, for its icon and colour: compiling, compiled, errors (None: no status yet).</summary>
		public ActivityState StatusState { get; private set; }
		public Assembly GameAssembly { get; private set; }

		/// <summary>The editor scripts (null when the project has none or they did not load).</summary>
		public Assembly EditorAssembly { get; private set; }

		/// <summary>The tests (null when the project has none, they do not compile or did not load).</summary>
		public Assembly TestAssembly { get; private set; }

		/// <summary>The project had test scripts at the last load or build.</summary>
		public bool HasTests { get; private set; }

		/// <summary>How long the last build ran on its worker thread (its compile and weaving; tests included), -1 before one ended.</summary>
		public double LastBuildMilliseconds { get; private set; } = -1;

		/// <summary>Diagnostics of the last build of the tests (their errors keep the tests unloaded).</summary>
		public System.Collections.Generic.IReadOnlyList<BuildDiagnostic> TestDiagnostics { get; private set; } = Array.Empty<BuildDiagnostic>();

		#endregion

		#region PrivateFields

		private readonly EditorApplication editor;
		private readonly ProjectInfo project;
		private readonly string projectFile;
		private readonly string outputFolder;
		private FileSystemWatcher watcher;
		private volatile bool sourcesChanged;
		private double changedAt = double.MinValue;
		private Task<BuildResult> buildTask;

		// The scripts the running build compiles (SourceStamp when it started) and whether it builds the editor scripts.
		private string buildSources;
		private string buildTestSources;
		private bool buildIncludesEditor;

		// Every script, tests included, as the last build started (or as they were loaded at the start without one): scripts
		// that give another stamp changed since, and that build is old (BuildIsOld).
		private string startedSources;

		// Scripts changed while the running build compiles: its result will not load.
		private bool buildOld;

		// The next build compiles the game scripts even when they are current ("Rebuild Scripts").
		private bool fullBuildRequested;

		// A build was asked for (RequestBuild): it starts even when the scripts are those of the last build.
		private bool buildRequested;
		private BuildResult pendingReload;
		private GameLoadContext context;
		private TestLoadContext testContext;
		// Another editor or a batch run can update the shared DLLs without changing our live domain.
		private string loadedSources;
		private byte[] assemblyBytes;
		private byte[] symbolBytes;
		private byte[] editorAssemblyBytes;
		private byte[] editorSymbolBytes;
		private byte[] testAssemblyBytes;
		private byte[] testSymbolBytes;

		// The game build's diagnostics: a build of the tests alone shows them again (it clears the console's build entries).
		private System.Collections.Generic.List<BuildDiagnostic> gameDiagnostics = new System.Collections.Generic.List<BuildDiagnostic>();
		private readonly System.Collections.Generic.List<(WeakReference, string)> trackedComponents = new System.Collections.Generic.List<(WeakReference, string)>();

		// Contexts that outlived their unload check (weak), with the scene components still alive: traced in Update.
		private readonly System.Collections.Concurrent.ConcurrentQueue<(WeakReference context, System.Collections.Generic.List<string> components)> survivors =
			new System.Collections.Concurrent.ConcurrentQueue<(WeakReference, System.Collections.Generic.List<string>)>();

		// Searches of the GC's roots (LeakRoots) finished on their worker thread: logged in Update.
		private readonly System.Collections.Concurrent.ConcurrentQueue<LeakRoots.Report> rootReports = new System.Collections.Concurrent.ConcurrentQueue<LeakRoots.Report>();

		private volatile bool disposed;

		#endregion

		#region Constructors

		public ScriptDomain(EditorApplication editor, ProjectInfo project)
		{
			this.editor = editor;
			this.project = project;
			projectFile = ProjectGenerator.ProjectFile(project);
			outputFolder = Path.Combine(project.LibraryPath, "ScriptAssemblies");
		}

		#endregion

		#region PublicMethods

		/// <summary>
		///     Starts the scripts of a project that opens and waits for them (batch mode): <see cref="BeginStartup" />, the
		///     build it started, if any, waited for on this thread, then <see cref="FinishStartup" />.
		/// </summary>
		public void Initialize()
		{
			if (BeginStartup())
			{
				WaitForStartupBuild();
				FinishStartup();
			}
		}

		/// <summary>Blocks until the build <see cref="BeginStartup" /> started has finished (batch mode).</summary>
		public void WaitForStartupBuild()
		{
			((IAsyncResult)buildTask)?.AsyncWaitHandle.WaitOne();
		}

		/// <summary>
		///     Starts the scripts of a project that opens: the IDE project, the file watcher, and the last built assemblies
		///     loaded when they are current (instant start). Scripts changed since their build (components added while the
		///     editor was closed) are built first, as Unity does: true when that build started, and the caller opens the
		///     scene only once <see cref="StartupBuildRunning" /> ended and <see cref="FinishStartup" /> loaded its result. With
		///     the old assembly loaded the scene read the new components as missing, and the reload when the build finished came
		///     on top (2026-11-09, the user's report). The editor's window keeps drawing while it builds.
		/// </summary>
		public bool BeginStartup()
		{
			if (StartStartupBuild())
			{
				return true;
			}

			LoadCurrentAssemblies();
			return false;
		}

		/// <summary>
		///     The first half of <see cref="BeginStartup" />, on any thread: the IDE project, the file watcher, and the build
		///     when the scripts changed since the last one (true: it started). It reads only the project's files, not the asset
		///     database, so the editor runs it from the load's first step, beside the first frames and the asset index: the
		///     build's process compiles meanwhile (2026-11-19, the user's ask). Nothing else may use the domain until it
		///     returned; then <see cref="StartupBuildRunning" /> / <see cref="FinishStartup" />, or without a build
		///     <see cref="LoadCurrentAssemblies" />, on the main thread.
		/// </summary>
		public bool StartStartupBuild()
		{
			ProjectGenerator.Generate(project);

			watcher = new FileSystemWatcher(project.AssetsPath, "*.cs") { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.DirectoryName };
			watcher.Changed += (s, e) => OnSourcesChanged();
			watcher.Created += (s, e) => OnSourcesChanged();
			watcher.Deleted += (s, e) => OnSourcesChanged();
			watcher.Renamed += (s, e) => OnSourcesChanged();
			watcher.EnableRaisingEvents = true;

			HasTests = HasTestScripts(project);
			if (HasScripts(project) && (!File.Exists(AssemblyFile(project)) || !IsAssemblyCurrent(project, HasEditorScripts(project))))
			{
				Debug.Log("[Scripts] The scripts changed since their last build: compiling them before the scene opens");
				StartBuild();
				return true;
			}

			return false;
		}

		/// <summary>The second half of <see cref="BeginStartup" /> when no build started: the last built assemblies loaded (main thread).</summary>
		public void LoadCurrentAssemblies()
		{
			startedSources = SourceStamp(project, true);
			LoadBuiltAssemblies();
		}

		/// <summary>The build <see cref="BeginStartup" /> started has not finished yet.</summary>
		public bool StartupBuildRunning => buildTask != null && !buildTask.IsCompleted;

		/// <summary>
		///     After the startup build: its diagnostics, the record of its sources and its assemblies loaded (no scene is loaded
		///     yet: the domain alone). A failed build loads the previous assemblies, its errors stay in the console.
		/// </summary>
		public void FinishStartup()
		{
			BuildResult result = buildTask.IsFaulted ? Failed(buildTask.Exception) : buildTask.Result;
			buildTask = null;
			OnBuildFinished(result);
			if (!result.Success || GameAssembly == null)
			{
				LoadBuiltAssemblies();
			}
		}

		/// <summary>The assemblies of the last build, as they are (woven first when an IDE or an older engine built them).</summary>
		private void LoadBuiltAssemblies()
		{
			string dll = AssemblyFile(project);
			bool editorScripts = HasEditorScripts(project);
			if (File.Exists(dll))
			{
				// Scripts built before the weaver existed (or by an IDE): rewritten before they load.
				var woven = new BuildResult();
				string testsDll = TestsAssemblyFile(project);
				if (!ScriptBuilder.Weave(dll, outputFolder, woven) || (editorScripts && File.Exists(EditorAssemblyFile(project)) && !ScriptBuilder.Weave(EditorAssemblyFile(project), outputFolder, woven))
					|| (HasTests && File.Exists(testsDll) && !ScriptBuilder.Weave(testsDll, outputFolder, woven)))
				{
					Debug.LogWarning("[Scripts] " + woven.Diagnostics[0].Message);
				}

				string sources = SourceStamp(project);
				loadedSources = IsAssemblyCurrent(project, editorScripts, sources) ? sources : null;
				assemblyBytes = File.ReadAllBytes(dll);
				symbolBytes = ReadSymbols(dll);
				string editorDll = EditorAssemblyFile(project);
				if (editorScripts && File.Exists(editorDll))
				{
					editorAssemblyBytes = File.ReadAllBytes(editorDll);
					editorSymbolBytes = ReadSymbols(editorDll);
				}

				// Tests built from other sources than the scripts now (or not recorded) wait for their build.
				if (HasTests && File.Exists(testsDll) && IsTestsCurrent(project))
				{
					testAssemblyBytes = File.ReadAllBytes(testsDll);
					testSymbolBytes = ReadSymbols(testsDll);
				}

				LoadDomain();
				// Stale game scripts here mean their build just failed: the next edit builds again.
				if (!HasErrors && (loadedSources == null || HasTests && testAssemblyBytes == null))
				{
					RequestBuild(false);
				}
			}
		}

		/// <summary>The editor build of the scripts (Library/ScriptAssemblies/Game.dll).</summary>
		public static string AssemblyFile(ProjectInfo project)
		{
			return Path.Combine(project.LibraryPath, "ScriptAssemblies", ProjectGenerator.AssemblyName + ".dll");
		}

		/// <summary>The editor scripts (Library/ScriptAssemblies/Game.Editor.dll).</summary>
		public static string EditorAssemblyFile(ProjectInfo project)
		{
			return Path.Combine(project.LibraryPath, "ScriptAssemblies", ProjectGenerator.EditorAssemblyName + ".dll");
		}

		/// <summary>The tests (Library/ScriptAssemblies/Game.Tests.dll).</summary>
		public static string TestsAssemblyFile(ProjectInfo project)
		{
			return Path.Combine(project.LibraryPath, "ScriptAssemblies", ProjectGenerator.TestsAssemblyName + ".dll");
		}

		public static bool HasScripts(ProjectInfo project)
		{
			return Directory.Exists(project.AssetsPath) && Directory.EnumerateFiles(project.AssetsPath, "*.cs", SearchOption.AllDirectories).Any();
		}

		/// <summary>Some script lies in a Tests folder.</summary>
		public static bool HasTestScripts(ProjectInfo project)
		{
			return Directory.Exists(project.AssetsPath) && Directory.EnumerateFiles(project.AssetsPath, "*.cs", SearchOption.AllDirectories).Any(file => ProjectGenerator.IsTestScript(project, file));
		}

		/// <summary>Game.Tests.dll exists and was built from the scripts as they are now (every script: tests and what they test).</summary>
		public static bool IsTestsCurrent(ProjectInfo project)
		{
			string projectFile = ProjectGenerator.ProjectFile(project);
			return IsBuildCurrent(TestsAssemblyFile(project), SourceStamp(project, true), ProjectGenerator.TestsProjectFile(project), Path.ChangeExtension(projectFile, ".packages.props"));
		}

		/// <summary>Records the scripts (<see cref="SourceStamp" /> with the tests) a successful build of the tests compiled.</summary>
		public static void RecordTestSources(ProjectInfo project, string sources)
		{
			try
			{
				File.WriteAllText(SourcesFile(TestsAssemblyFile(project)), sources);
			}
			catch (IOException e)
			{
				Debug.LogWarning("[Tests] Cannot record the built tests: " + e.Message);
			}
		}

		/// <summary>Some script lies in an Editor folder.</summary>
		public static bool HasEditorScripts(ProjectInfo project)
		{
			if (!Directory.Exists(project.AssetsPath))
			{
				return false;
			}

			foreach (string file in Directory.EnumerateFiles(project.AssetsPath, "*.cs", SearchOption.AllDirectories))
			{
				if (ProjectGenerator.IsEditorScript(project, file))
				{
					return true;
				}
			}

			return false;
		}

		/// <summary>
		///     The editor build exists, was built from the scripts as they are now (<see cref="SourceStamp" />) and is newer
		///     than the generated project (with <paramref name="includeEditor" />: Game.Editor.dll too).
		/// </summary>
		public static bool IsAssemblyCurrent(ProjectInfo project, bool includeEditor = false)
		{
			return IsAssemblyCurrent(project, includeEditor, SourceStamp(project));
		}

		private static bool IsAssemblyCurrent(ProjectInfo project, bool includeEditor, string sources)
		{
			string projectFile = ProjectGenerator.ProjectFile(project);
			string packages = Path.ChangeExtension(projectFile, ".packages.props");
			return IsBuildCurrent(AssemblyFile(project), sources, projectFile, packages)
				&& (!includeEditor || IsBuildCurrent(EditorAssemblyFile(project), sources, ProjectGenerator.EditorProjectFile(project), packages));
		}

		/// <summary>
		///     The scripts as one value: every .cs file under Assets with its size and modification time. A successful build
		///     records the value it started from next to its assemblies (<see cref="RecordSources" />), and the build stays
		///     current while the scripts give the same value: a deleted, added, renamed or moved script makes it stale, as
		///     does an edit (a check of the newest modification time alone missed deletions and moves). Scripts in Tests
		///     folders count only with <paramref name="includeTests" /> (the tests' stamp): a test edited leaves the game's
		///     assemblies current. The engine's assemblies count too: scripts built against another engine can call members
		///     it no longer has (MissingMethodException when they run), so a new engine builds them again.
		/// </summary>
		public static string SourceStamp(ProjectInfo project, bool includeTests = false)
		{
			if (!Directory.Exists(project.AssetsPath))
			{
				return "";
			}

			var entries = new System.Collections.Generic.List<string>
			{
				"engine|" + typeof(Game).Assembly.ManifestModule.ModuleVersionId + "|" + typeof(ScriptDomain).Assembly.ManifestModule.ModuleVersionId
				+ "|" + typeof(LELEngine.Testing.TestRun).Assembly.ManifestModule.ModuleVersionId
			};
			foreach (string file in Directory.EnumerateFiles(project.AssetsPath, "*.cs", SearchOption.AllDirectories))
			{
				if (!includeTests && ProjectGenerator.IsTestScript(project, file))
				{
					continue;
				}

				var info = new FileInfo(file);
				entries.Add(Path.GetRelativePath(project.AssetsPath, file).Replace('\\', '/') + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks);
			}

			entries.Sort(StringComparer.Ordinal);
			return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", entries))));
		}

		/// <summary>
		///     Records the scripts a successful build compiled (<paramref name="sources" />: <see cref="SourceStamp" /> when
		///     it started) next to Game.dll, and next to Game.Editor.dll when it built the editor scripts too.
		/// </summary>
		public static void RecordSources(ProjectInfo project, string sources, bool includeEditor)
		{
			try
			{
				File.WriteAllText(SourcesFile(AssemblyFile(project)), sources);
				if (includeEditor)
				{
					File.WriteAllText(SourcesFile(EditorAssemblyFile(project)), sources);
				}
			}
			catch (IOException e)
			{
				// Without the record the next start builds again: slower, never stale.
				Debug.LogWarning("[Scripts] Cannot record the built scripts: " + e.Message);
			}
		}

		// Library/ScriptAssemblies/Game.dll.sources: the SourceStamp of the scripts the assembly was built from.
		private static string SourcesFile(string dll)
		{
			return dll + ".sources";
		}

		private static bool IsBuildCurrent(string dll, string sources, string projectFile, string packages)
		{
			string record = SourcesFile(dll);
			if (!File.Exists(dll) || !File.Exists(record) || File.ReadAllText(record) != sources)
			{
				return false;
			}

			DateTime built = File.GetLastWriteTimeUtc(dll);
			return (!File.Exists(projectFile) || File.GetLastWriteTimeUtc(projectFile) <= built)
				&& (!File.Exists(packages) || File.GetLastWriteTimeUtc(packages) <= built);
		}

		private static byte[] ReadSymbols(string dll)
		{
			string pdb = Path.ChangeExtension(dll, ".pdb");
			return File.Exists(pdb) ? File.ReadAllBytes(pdb) : null;
		}

		/// <summary>Called every frame on the main thread: starts debounced builds, applies finished ones.</summary>
		/// <param name="startBuilds">
		///     False while the editor is not in front: changed scripts wait for it to come back (one build for all of them).
		/// </param>
		/// <remarks>
		///     Scripts changed while a build runs make it old: nothing of it loads, in front or not, and the next build compiles
		///     every change, so the scripts reload once (2026-11-19, the user's correction: one file changed, a build started,
		///     more files changed during it, and that first build reloaded for nothing before the next). It is not stopped: a
		///     killed `dotnet build` goes on in MSBuild's reused nodes and the compiler server, which wrote its old assembly into
		///     obj/ up to 5.8 s after the kill (measured), under the next build. The next build then compiles even where MSBuild
		///     would not (<see cref="StartBuild" />).
		/// </remarks>
		public void Update(bool startBuilds = true)
		{
			if (buildTask != null && !buildTask.IsCompleted && sourcesChanged && !buildOld && !buildRequested && Time.timeD - changedAt > 0.3)
			{
				if (BuildIsOld())
				{
					buildOld = true;
					StatusText = "Scripts changed while compiling: compiling again after this build";
					StatusState = ActivityState.Working;
				}
				else
				{
					// The watcher's late word about a file the build has already.
					sourcesChanged = false;
				}
			}

			if (startBuilds && sourcesChanged && buildTask == null && Time.timeD - changedAt > 0.3)
			{
				sourcesChanged = false;
				StartBuild();
			}

			if (buildTask != null && buildTask.IsCompleted)
			{
				BuildResult result = buildTask.IsFaulted ? Failed(buildTask.Exception) : buildTask.Result;
				bool old = buildOld || sourcesChanged && BuildIsOld();
				buildTask = null;
				buildOld = false;
				if (old)
				{
					// The scripts on disk are newer than what it compiled: the next build (at once in front) loads them.
					sourcesChanged = true;
					StatusText = "Scripts changed while compiling";
					StatusState = ActivityState.Working;
					Debug.Log("[Scripts] Scripts changed while they compiled: that build is dropped, the next one compiles every change");
				}
				else
				{
					if (sourcesChanged && !buildRequested)
					{
						sourcesChanged = false;
					}

					OnBuildFinished(result);
				}
			}

			// Script changes made while playing (or while tests run) apply when play mode (the test run) ends.
			if (pendingReload != null && !editor.IsPlaying && !editor.Tests.IsRunning)
			{
				BuildResult result = pendingReload;
				pendingReload = null;
				Apply(result);
			}

			while (survivors.TryDequeue(out (WeakReference context, System.Collections.Generic.List<string> components) survivor))
			{
				ReportLeak(survivor.context, survivor.components);
			}

			while (rootReports.TryDequeue(out LeakRoots.Report roots))
			{
				ReportLeakRoots(roots);
			}
		}

		/// <param name="full">Build the game scripts even when they are current (else only what changed: the tests alone when only they did).</param>
		public void RequestBuild(bool full = true)
		{
			fullBuildRequested |= full;
			buildRequested = true;
			changedAt = double.MinValue;
			sourcesChanged = true;
		}

		/// <summary>
		///     Starts the build changed scripts wait for now, without the moment the watcher gives them (an import asked for: the
		///     automation, the refresh menu item).
		/// </summary>
		/// <param name="checkFiles">
		///     Compares the scripts on disk with the last build's too: a file written a moment ago, before the watcher told,
		///     builds as well.
		/// </param>
		public void BuildChangedNow(bool checkFiles = false)
		{
			if (checkFiles && buildTask == null && !sourcesChanged && startedSources != null && SourceStamp(project, true) != startedSources)
			{
				sourcesChanged = true;
			}

			if (WaitsForBuild)
			{
				sourcesChanged = false;
				StartBuild();
			}
		}

		/// <summary>
		///     Fresh domain from the current assembly (play mode start: clean statics). The caller has unloaded the
		///     scene already.
		/// </summary>
		public void ReloadNow()
		{
			if (assemblyBytes != null)
			{
				SwapDomain();
			}
		}

		public void OpenInIde()
		{
			ProjectGenerator.Generate(project);
			try
			{
				Process.Start(new ProcessStartInfo(ProjectGenerator.SolutionFile(project)) { UseShellExecute = true });
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Scripts] Cannot open the script project: " + e.Message);
			}
		}

		/// <summary>
		///     Drops a domain whose start began (<see cref="StartStartupBuild" />) but that never loaded anything (the project
		///     closed during its load): the watcher stops, a build it started runs to its end unread. No unload: nothing of it
		///     is loaded, and the type caches it would clear belong to the editor.
		/// </summary>
		public void DropUnloaded()
		{
			disposed = true;
			watcher?.Dispose();
			watcher = null;
		}

		public void Dispose()
		{
			disposed = true;
			watcher?.Dispose();
			watcher = null;
			// The project closes: its build diagnostics go with it (nothing else removes them).
			editor.Log.RemoveSticky();
			WeakReference unloaded = UnloadDomain();
			VerifyUnload(unloaded);
		}

		#endregion

		#region PrivateMethods

		private void OnSourcesChanged()
		{
			changedAt = Time.timeD;
			sourcesChanged = true;
		}

		/// <summary>The scripts changed since the running (or last) build started: what it compiles is not what is on disk.</summary>
		private bool BuildIsOld()
		{
			return SourceStamp(project, true) != startedSources;
		}

		/// <summary>
		///     Scripts changed since the last build started while none is newer than an assembly compiled into obj/: written
		///     during that build (its compile ended after them) or put back with an older date. MSBuild compares dates only and
		///     would skip the compile, so the old code would load as the new one.
		/// </summary>
		private bool CompiledLooksNewer(string stamp)
		{
			if (startedSources == null || stamp == startedSources)
			{
				return false;
			}

			DateTime compiled = DateTime.MinValue;
			foreach (string dll in ScriptBuilder.IntermediateAssemblies(projectFile, "Debug"))
			{
				DateTime time = File.GetLastWriteTimeUtc(dll);
				compiled = time > compiled ? time : compiled;
			}

			if (compiled == DateTime.MinValue)
			{
				return false;
			}

			foreach (string script in Directory.EnumerateFiles(project.AssetsPath, "*.cs", SearchOption.AllDirectories))
			{
				if (File.GetLastWriteTimeUtc(script) > compiled)
				{
					return false;
				}
			}

			return true;
		}

		private void StartBuild()
		{
			// Clear on Recompile clears the other messages: the previous build's diagnostics stay until this build
			// replaces them (compile errors never leave the console before a build without them).
			if (EditorPreferences.Current.Console.ClearOnRecompile)
			{
				editor.Log.Clear();
			}

			ProjectGenerator.Generate(project);
			string file = projectFile;
			bool editorScripts = HasEditorScripts(project);
			bool testScripts = HasTestScripts(project);
			HasTests = testScripts;
			// The game's assemblies are loaded and built from the scripts as they are: only the tests changed. A game build
			// that finished during play (or a test run) is recorded on disk but waits to load: the loaded game is older than
			// the record, so the next build is a whole one (MSBuild finds the game current and only copies it), which loads
			// the game with the tests after play. A tests-only build there replaced the waiting reload: the old game stayed.
			bool gameWaits = pendingReload != null && !pendingReload.TestsOnly;
			buildSources = SourceStamp(project);
			bool testsOnly = !fullBuildRequested && !HasErrors && !gameWaits && GameAssembly != null
				&& (!editorScripts || EditorAssembly != null) && loadedSources == buildSources
				&& IsAssemblyCurrent(project, editorScripts, buildSources);
			bool full = fullBuildRequested;
			fullBuildRequested = false;
			buildRequested = false;
			StatusText = testsOnly ? "Compiling tests..." : "Compiling scripts...";
			StatusState = ActivityState.Working;
			// The scripts as the build starts: an edit made while it runs is newer than what it compiles.
			string stamp = SourceStamp(project, true);
			// Rebuild Scripts compiles everything; scripts that look older than the compiled assemblies compile too (no
			// build runs now, so nothing writes obj/ any more).
			if (full || CompiledLooksNewer(stamp))
			{
				foreach (string dll in ScriptBuilder.IntermediateAssemblies(file, "Debug"))
				{
					try
					{
						File.Delete(dll);
					}
					catch (IOException e)
					{
						Debug.LogWarning("[Scripts] Cannot delete " + dll + " to compile the scripts anew: " + e.Message);
					}
				}
			}

			startedSources = stamp;
			buildTestSources = testScripts ? stamp : null;
			buildIncludesEditor = editorScripts;
			buildTask = Task.Run(() =>
			{
				long start = Stopwatch.GetTimestamp();
				BuildResult result = testsOnly ? new BuildResult { Success = true, TestsOnly = true } : ScriptBuilder.Build(file, "Debug", null, editorScripts);
				if (result.Success && testScripts)
				{
					result.Tests = ScriptBuilder.BuildTests(file, "Debug");
				}

				LastBuildMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
				return result;
			});
		}

		private void OnBuildFinished(BuildResult result)
		{
			// This build's diagnostics replace the previous build's; a build of the tests alone shows the game's again.
			editor.Log.RemoveSticky();
			if (!result.TestsOnly)
			{
				gameDiagnostics = new System.Collections.Generic.List<BuildDiagnostic>(result.Diagnostics);
			}

			foreach (BuildDiagnostic diagnostic in gameDiagnostics)
			{
				editor.Log.Add("[Scripts] " + diagnostic, diagnostic.IsError ? LogType.Error : LogType.Warning, diagnostic.File, diagnostic.Line, true);
			}

			if (!result.Success)
			{
				HasErrors = true;
				StatusText = $"Script errors: {Math.Max(1, result.ErrorCount)}";
				StatusState = ActivityState.Failed;
				editor.Log.Add($"[Scripts] Build failed ({Math.Max(1, result.ErrorCount)} errors); the previous scripts stay loaded. Play mode and game builds wait for a build without errors.", LogType.Error, sticky: true);
				return;
			}

			if (!result.TestsOnly)
			{
				HasErrors = false;
				result.GameSources = buildSources;
				RecordSources(project, buildSources, buildIncludesEditor);
				StatusText = $"Scripts compiled ({result.Seconds:0.0} s)";
				StatusState = ActivityState.Succeeded;
				if (result.WovenChecks > 0)
				{
					Debug.Log($"[Scripts] {result.WovenChecks} null checks treat destroyed objects as null");
				}
			}

			// Errors in the tests are the tests' (the Test Runner lists them too); the game reloads without tests.
			TestDiagnostics = result.Tests?.Diagnostics ?? (System.Collections.Generic.IReadOnlyList<BuildDiagnostic>)Array.Empty<BuildDiagnostic>();
			if (result.Tests != null)
			{
				foreach (BuildDiagnostic diagnostic in result.Tests.Diagnostics)
				{
					editor.Log.Add("[Tests] " + diagnostic, diagnostic.IsError ? LogType.Error : LogType.Warning, diagnostic.File, diagnostic.Line, true);
				}

				if (result.Tests.Success)
				{
					RecordTestSources(project, buildTestSources);
					if (result.TestsOnly)
					{
						StatusText = $"Tests compiled ({result.Tests.Seconds:0.0} s)";
						StatusState = ActivityState.Succeeded;
					}
				}
				else
				{
					StatusText = (result.TestsOnly ? "" : StatusText + ", ") + $"test errors: {Math.Max(1, result.Tests.ErrorCount)}";
					StatusState = ActivityState.Failed;
					editor.Log.Add($"[Tests] The tests do not compile ({Math.Max(1, result.Tests.ErrorCount)} errors); they are unloaded until they do.", LogType.Error, sticky: true);
				}
			}
			else if (result.TestsOnly)
			{
				StatusText = "Tests removed";
				StatusState = ActivityState.Succeeded;
			}

			if (editor.IsPlaying || editor.Tests.IsRunning)
			{
				if (result.TestsOnly && pendingReload != null && !pendingReload.TestsOnly)
				{
					// A game reload waits already: it keeps waiting, with these newer tests (never the tests alone over it).
					pendingReload.Tests = result.Tests;
				}
				else
				{
					pendingReload = result;
				}


				StatusText += editor.IsPlaying ? ", reload after play" : ", reload after the test run";
				return;
			}

			Apply(result);
		}

		private void Apply(BuildResult result)
		{
			bool testsLoad = result.Tests != null && result.Tests.Success;
			testAssemblyBytes = testsLoad ? result.Tests.Assembly : null;
			testSymbolBytes = testsLoad ? result.Tests.Symbols : null;
			if (result.TestsOnly)
			{
				// The game's scripts and the scene stay as they are.
				SwapTests();
				return;
			}

			loadedSources = result.GameSources;
			assemblyBytes = result.Assembly;
			symbolBytes = result.Symbols;
			editorAssemblyBytes = result.EditorAssembly;
			editorSymbolBytes = result.EditorSymbols;
			editor.ReloadSceneAround(SwapDomain);
		}

		private void SwapTests()
		{
			var watch = Stopwatch.StartNew();
			WeakReference unloaded = UnloadTests();
			LoadTests();
			Debug.Log(TestAssembly != null ? $"[Tests] Tests reloaded in {watch.Elapsed.TotalMilliseconds:0} ms" : "[Tests] Tests unloaded");
			VerifyUnload(unloaded, new System.Collections.Generic.List<(WeakReference, string)>());
		}

		/// <summary>Loads Game.Tests.dll (when built) into a context of its own beside the game's and hands it to the Test Runner.</summary>
		private void LoadTests()
		{
			if (GameAssembly != null && testAssemblyBytes != null)
			{
				testContext = new TestLoadContext(context, outputFolder);
				try
				{
					TestAssembly = testContext.Load(testAssemblyBytes, testSymbolBytes);
				}
				catch (Exception e)
				{
					Debug.LogError("[Tests] Cannot load the test assembly: " + e.Message);
					TestAssembly = null;
				}
			}

			editor.Tests.OnTestsLoaded(TestAssembly, TestAssembly != null ? testSymbolBytes : null);
		}

		/// <summary>Drops every test type (runner, tree) and starts unloading the tests' context.</summary>
		private WeakReference UnloadTests()
		{
			editor.Tests.OnTestsUnloading();
			TestAssembly = null;
			if (testContext == null)
			{
				return null;
			}

			var weak = new WeakReference(testContext, false);
			testContext.Unload();
			testContext = null;
			return weak;
		}

		private void SwapDomain()
		{
			var watch = Stopwatch.StartNew();
			WeakReference unloaded = UnloadDomain();
			LoadDomain();
			Debug.Log($"[Scripts] Domain reloaded in {watch.Elapsed.TotalMilliseconds:0} ms");
			VerifyUnload(unloaded);
		}

		private void LoadDomain()
		{
			if (assemblyBytes == null)
			{
				return;
			}

			context = new GameLoadContext(outputFolder);
			try
			{
				GameAssembly = context.Load(assemblyBytes, symbolBytes);
				TypeRegistry.Register(GameAssembly);
			}
			catch (Exception e)
			{
				Debug.LogError("[Scripts] Cannot load the script assembly: " + e.Message);
				GameAssembly = null;
			}

			// Editor scripts: registered for serialization too, so scenes and prefabs can hold their components (tools that
			// exist in the editor only). A player has no such class: game builds leave those components out of every scene
			// and prefab (Building/EditorScriptComponents).
			if (GameAssembly != null && editorAssemblyBytes != null)
			{
				try
				{
					EditorAssembly = context.Load(editorAssemblyBytes, editorSymbolBytes);
					TypeRegistry.Register(EditorAssembly);
				}
				catch (Exception e)
				{
					Debug.LogError("[Scripts] Cannot load the editor script assembly: " + e.Message);
					EditorAssembly = null;
				}
			}

			Version++;
			editor.Extensions.OnDomainLoaded(EditorAssembly);
			editor.AnimatorWindow?.OnDomainLoaded();
			editor.AnimationWindow?.OnDomainLoaded();
			editor.TimelineWindow?.OnDomainLoaded();
			LoadTests();
		}

		/// <summary>
		///     Script components of the scene about to be unloaded (weak): when the old context survives, the leak
		///     report says whether script objects are still reachable or only their types.
		/// </summary>
		public void TrackComponents(Scene scene)
		{
			trackedComponents.Clear();
			if (scene == null || GameAssembly == null)
			{
				return;
			}

			foreach (GameObject go in scene.GameObjects)
			{
				foreach (Behaviour component in go.Components)
				{
					Assembly from = component.GetType().Assembly;
					if (from == GameAssembly || (EditorAssembly != null && from == EditorAssembly))
					{
						trackedComponents.Add((new WeakReference(component), go.Name + "/" + component.GetType().Name));
					}
				}
			}
		}

		/// <summary>Drops everything that holds script types, then starts unloading the context.</summary>
		private WeakReference UnloadDomain()
		{
			// The tests' context references the game's: it goes first (its own check is the game context's: one holds the other).
			UnloadTests();
			editor.ClearTypeCaches();
			// ScriptableObject assets are instances of script classes: OnDisable, then they load again on their next use.
			ScriptableObjectAssets.UnloadAll();
			SerializationUtility.ClearCache();
			if (GameAssembly != null)
			{
				TypeRegistry.Unregister(GameAssembly);
				GameAssembly = null;
			}

			if (EditorAssembly != null)
			{
				TypeRegistry.Unregister(EditorAssembly);
				EditorAssembly = null;
			}

			if (context == null)
			{
				return null;
			}

			var weak = new WeakReference(context, false);
			context.Unload();
			context = null;
			Version++;
			return weak;
		}

		/// <summary>Background check that the old context was collected; a survivor is a leak worth reporting.</summary>
		private void VerifyUnload(WeakReference unloaded)
		{
			var components = new System.Collections.Generic.List<(WeakReference, string)>(trackedComponents);
			trackedComponents.Clear();
			VerifyUnload(unloaded, components);
		}

		/// <param name="components">Script components of the unloaded scene (weak) the report names when they are still alive.</param>
		private void VerifyUnload(WeakReference unloaded, System.Collections.Generic.List<(WeakReference, string)> components)
		{
			if (unloaded == null)
			{
				return;
			}

			Task.Run(async () =>
			{
				var sinceUnload = Stopwatch.StartNew();
				for (int attempt = 0; attempt < 40; attempt++)
				{
					GC.Collect();
					GC.WaitForPendingFinalizers();
					GC.Collect();
					if (!unloaded.IsAlive)
					{
						Console.WriteLine($"[Scripts] Previous script assembly unloaded ({attempt + 1} GC passes)");
						return;
					}

					await Task.Delay(100);
				}

				var alive = new System.Collections.Generic.List<string>();
				foreach ((WeakReference reference, string name) in components)
				{
					if (reference.IsAlive)
					{
						alive.Add(name);
					}
				}

				if (disposed)
				{
					// The editor is closing: no frame left to trace in.
					Console.WriteLine("[Warning] [Scripts] The previous script assembly is still referenced after the reload.");
					return;
				}

				// The GC's own roots, from a snapshot taken now: a hold about to end (a background job) is still in it, and
				// the main thread's trace starts only once it is taken (in the copy, the trace's walk would hold the old
				// objects on the main thread's stack).
				System.Collections.Generic.List<IntPtr> oldTypes = OldTypeHandles(unloaded);
				if (oldTypes.Count > 0)
				{
					rootReports.Enqueue(LeakRoots.Find(oldTypes, () => survivors.Enqueue((unloaded, alive))));
				}
				else
				{
					survivors.Enqueue((unloaded, alive));
				}

				// It may still go: then something held it for a while, not for good (how long tells what to look for). As
				// often as the check above for ten seconds (an unload takes a few collections in a row: coarser checks
				// would add their wait to the time), then every two seconds for forty more.
				for (int wait = 0; wait < 60 && unloaded.IsAlive && !disposed; wait++)
				{
					await Task.Delay(wait < 40 ? 250 : 2000);
					GC.Collect();
					GC.WaitForPendingFinalizers();
					GC.Collect();
				}

				if (!unloaded.IsAlive)
				{
					Console.WriteLine($"[Scripts] Previous script assembly unloaded after all, {sinceUnload.Elapsed.TotalSeconds:0.0} s after the reload: something held it for a while, not for good");
				}
			});
		}

		/// <summary>
		///     Main thread: the warning for a context that outlived its unload check, with the paths
		///     <see cref="LeakTracer" /> finds from the engine's and the editor's static fields, the editor and the runtime's
		///     hooks to what is left of the old scripts.
		/// </summary>
		private void ReportLeak(WeakReference unloaded, System.Collections.Generic.List<string> aliveComponents)
		{
			if (!(unloaded.Target is AssemblyLoadContext old))
			{
				Console.WriteLine("[Scripts] Previous script assembly unloaded (late)");
				return;
			}

			LeakTracer.Report report = LeakTracer.Trace(old, new[] { new System.Collections.Generic.KeyValuePair<string, object>("editor", editor) });
			old = null;
			// The console adds "[Warning]" to the log's line itself.
			var text = new System.Text.StringBuilder("[Scripts] The previous script assembly is still referenced after the reload (it stays in memory with its static state).");
			string searched = report.Visited.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + $" objects searched in {report.Milliseconds:0} ms{(report.Stopped ? ", stopped early" : "")}";
			if (report.Paths.Count > 0)
			{
				text.Append($" Shortest paths from what holds it ({searched}):");
				foreach (string path in report.Paths)
				{
					text.Append("\n  ").Append(path);
				}

				if (report.Roots > report.Paths.Count)
				{
					text.Append($"\n  ... and {report.Roots - report.Paths.Count} more roots");
				}

				text.Append($"\n  {report.Found} object{(report.Found == 1 ? "" : "s")} of the old scripts reached in all (each path stops at the first one).");
			}
			else
			{
				text.Append($" Nothing reachable from the static fields of the engine and the editor, the editor itself or the runtime's events, timers and queued work holds it ({searched}): " +
					"a thread's stack, a GC handle (a native callback, COM), the finalizer queue or a library's static field does; the GC's own roots follow.");
			}

			if (aliveComponents.Count > 0)
			{
				text.Append("\n  Components of the scene unloaded at the reload still alive: ").Append(string.Join(", ", aliveComponents));
			}

			// One console entry for every line (written line by line, the paths would be plain log entries without the warning's color).
			editor.Log.Add(text.ToString(), LogType.Warning);
		}

		/// <summary>
		///     A type of each assembly of the context, as its method table: what <see cref="LeakRoots" /> knows the old
		///     scripts by in a snapshot (a handle keeps nothing alive). A method of its own: its locals go with it.
		/// </summary>
		private static System.Collections.Generic.List<IntPtr> OldTypeHandles(WeakReference unloaded)
		{
			var handles = new System.Collections.Generic.List<IntPtr>();
			if (!(unloaded.Target is AssemblyLoadContext old))
			{
				return handles;
			}

			foreach (Assembly assembly in old.Assemblies)
			{
				Type[] types;
				try
				{
					types = assembly.GetTypes();
				}
				catch (ReflectionTypeLoadException e)
				{
					types = e.Types;
				}
				catch (Exception)
				{
					continue;
				}

				foreach (Type type in types)
				{
					if (type != null && !type.ContainsGenericParameters)
					{
						handles.Add(type.TypeHandle.Value);
						break;
					}
				}
			}

			return handles;
		}

		/// <summary>Main thread: what the GC's roots say holds the old scripts, a second warning after the trace's.</summary>
		private void ReportLeakRoots(LeakRoots.Report report)
		{
			string timing = $"snapshot {report.SnapshotMilliseconds:0} ms ({report.SnapshotFrames} frames drawn meanwhile), search {report.Milliseconds:0} ms in all{(report.Stopped ? ", stopped early" : "")}";
			if (report.Error != null)
			{
				editor.Log.Add($"[Scripts] The GC roots of the old scripts could not be read from a snapshot of the process: {report.Error} ({timing})", LogType.Warning);
				return;
			}

			if (report.Roots == 0)
			{
				Console.WriteLine(report.OldObjects > 0
					? $"[Scripts] No GC root holds the old scripts any more: {report.OldObjects} objects of them in the snapshot wait for the next GC ({timing})"
					: $"[Scripts] The old scripts are not in the snapshot any more: they unloaded late ({timing})");
				return;
			}

			var text = new System.Text.StringBuilder($"[Scripts] GC roots that hold the old scripts ({report.Roots} in {report.Places} place{(report.Places == 1 ? "" : "s")}; {timing}), the shortest path of each:");
			foreach (string path in report.Paths)
			{
				text.Append("\n  ").Append(path);
			}

			if (report.Places > report.Paths.Count)
			{
				text.Append($"\n  ... and {report.Places - report.Paths.Count} more places");
			}

			editor.Log.Add(text.ToString(), LogType.Warning);
		}

		private static BuildResult Failed(Exception exception)
		{
			var result = new BuildResult();
			result.Diagnostics.Add(new BuildDiagnostic { IsError = true, Code = "LEL0003", Message = exception?.GetBaseException().Message ?? "Build failed" });
			return result;
		}

		#endregion

		#region NestedTypes

		/// <summary>
		///     Collectible context of the game scripts. Engine and framework assemblies resolve to the editor's copies
		///     (shared types); the assemblies loaded from memory (Game.dll for Game.Editor.dll) resolve to themselves;
		///     other dependencies (NuGet packages of the game) load from the build output.
		/// </summary>
		/// <summary>
		///     Game.dll and Game.Editor.dll in one context: the editor scripts resolve Game.dll through it (batch mode loads
		///     its scripts the same way).
		/// </summary>
		internal sealed class GameLoadContext : AssemblyLoadContext
		{
			private readonly string folder;

			public GameLoadContext(string folder)
				: base("GameScripts", true)
			{
				this.folder = folder;
			}

			/// <summary>Loads an assembly from its bytes (the files stay free for the next build).</summary>
			public Assembly Load(byte[] assembly, byte[] symbols)
			{
				return symbols != null
					? LoadFromStream(new MemoryStream(assembly), new MemoryStream(symbols))
					: LoadFromStream(new MemoryStream(assembly));
			}

			protected override Assembly Load(AssemblyName assemblyName)
			{
				foreach (Assembly loaded in Assemblies)
				{
					if (string.Equals(loaded.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
					{
						return loaded;
					}
				}

				foreach (Assembly loaded in Default.Assemblies)
				{
					if (string.Equals(loaded.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
					{
						return null;
					}
				}

				string path = Path.Combine(folder, assemblyName.Name + ".dll");
				if (File.Exists(path))
				{
					// From bytes: the file stays free for the next build.
					return LoadFromStream(new MemoryStream(File.ReadAllBytes(path)));
				}

				return null;
			}
		}

		/// <summary>
		///     Collectible context of the tests: Game.dll and the game's packages resolve to the game context's copies (the
		///     tests see the same types the scenes use), engine, test framework and runtime to the editor's; the tests'
		///     own packages load from the build output. It unloads alone when only the tests changed.
		/// </summary>
		internal sealed class TestLoadContext : AssemblyLoadContext
		{
			private readonly GameLoadContext game;
			private readonly string folder;

			public TestLoadContext(GameLoadContext game, string folder)
				: base("GameTests", true)
			{
				this.game = game;
				this.folder = folder;
			}

			public Assembly Load(byte[] assembly, byte[] symbols)
			{
				return symbols != null
					? LoadFromStream(new MemoryStream(assembly), new MemoryStream(symbols))
					: LoadFromStream(new MemoryStream(assembly));
			}

			protected override Assembly Load(AssemblyName assemblyName)
			{
				foreach (Assembly loaded in Assemblies)
				{
					if (string.Equals(loaded.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
					{
						return loaded;
					}
				}

				foreach (Assembly loaded in game.Assemblies)
				{
					if (string.Equals(loaded.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
					{
						return loaded;
					}
				}

				foreach (Assembly loaded in Default.Assemblies)
				{
					if (string.Equals(loaded.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
					{
						return null;
					}
				}

				// A package the game loads lazily resolves through the game's context (one copy of its types).
				Assembly fromGame = null;
				try
				{
					fromGame = game.LoadFromAssemblyName(assemblyName);
				}
				catch (FileNotFoundException)
				{
					// Not the game's: the tests' own package.
				}

				if (fromGame != null)
				{
					return fromGame;
				}

				string path = Path.Combine(folder, assemblyName.Name + ".dll");
				return File.Exists(path) ? LoadFromStream(new MemoryStream(File.ReadAllBytes(path))) : null;
			}
		}

		#endregion
	}
}
