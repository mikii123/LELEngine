using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LELEngine.Editor.Automation;
using LELEngine.Testing;

namespace LELEngine.Editor
{
	/// <summary>
	///     Batch mode with the editor itself (-executeMethod, -listen): the editor opens the project as it does with its
	///     window (scripts with the editor scripts' windows, menus and inspectors, the last or -scene scene, selection, undo),
	///     but draws no UI: a hidden window holds the GL context, and the editor only ticks (update, the script windows'
	///     Update, deferred actions, automation). A window is drawn only when captured (<see cref="IEditorPanel.GetScreenshot" />).
	///     <para>
	///         Order: the project opens and its scripts build (the run fails on errors), -scene opens, -runTests runs the
	///         unit tests (failures end the run), -executeMethod runs inside the editor (awaits continue tick by tick; its
	///         result is the exit code), then -listen serves automation commands until "quit". The caller builds the game
	///         afterwards (-build).
	///     </para>
	/// </summary>
	internal static class BatchEditor
	{
		#region PrivateFields

		/// <summary>
		///     Ticks per second by the clock: play mode, a command's "wait &lt;frames&gt;", work in flight, an idle editor.
		///     A command on its way through an editor with nothing else to do ticks without resting (see Run's Tick).
		/// </summary>
		private const double TickRate = 60.0;

		private static bool preciseTimer;

		#endregion

		#region PublicMethods

		/// <param name="build">Builds the game with the open editor's project (null: no build); false when it failed.</param>
		public static int Run(CommandLine options, string[] args, string projectPath, Func<ProjectInfo, bool> build)
		{
			// The editor's arguments: the project, and "automated" (focus=0): defaults for preferences and window states,
			// nothing of the user's saved.
			var editorArgs = new List<string>(args) { "project=" + projectPath, "focus=0" };
			string[] all = editorArgs.ToArray();
			EditorPreferences.Initialize(all);
			// The library cache server: off with the defaults; a run with preferencesfile= naming one uses it.
			ModelAssets.ResultCache = LibraryCacheServer.Instance;
			ImGuiController.ReadOnlyLayouts = true;
			HierarchyExpansion.Initialize(all);
			Window.StartFocused = false;

			// A run of the tests (and the build after them) draws nothing: what its loads bring (the start scene, the tests'
			// prefabs) has its images read from the headers only. Their texels would wait for an upload that never comes, every
			// image the tests met staying in memory, decoded, until the build was done. Methods and commands may take
			// screenshots: their editor loads as ever.
			bool drawsNothing = options.Has("runtests") && !options.Has("executemethod") && !options.Has("listen");
			using IDisposable images = drawsNothing ? TextureImportBatch.BeginOnDemand() : null;
			EditorTextureBakes.InBackground = !drawsNothing;

			using MainWindow window = MainWindow.CreateWithoutUI(all);
			EditorApplication editor = window.Editor;
			try
			{
				if (editor.Project == null)
				{
					Debug.LogError("[Batch] " + (editor.OpenError ?? "The project did not open."));
					return 1;
				}

				var clock = Stopwatch.StartNew();
				double last = 0;
				void Tick()
				{
					double now = clock.Elapsed.TotalSeconds;
					double delta = Math.Max(1.0 / 1000, now - last);
					last = now;
					window.TickWithoutUI(delta);
					// A command on its way through an editor with nothing else to do waits for ticks, not for time: the next
					// tick comes at once (a "set" waits two frames, a thousand of them stood 90 ms each at 60 ticks a second
					// while the machine idled). One long on its way waits for something of its own (a download, a
					// process): a short rest a tick then, not a spinning core.
					if (EditorAutomation.CommandHurries)
					{
						if (EditorAutomation.CommandSeconds > 0.25)
						{
							Thread.Sleep(1);
						}

						return;
					}

					// Ticks read as time (the game in play mode, a command's "wait <frames>") keep the clock's rate exactly; an
					// idle editor rests as the system's timer lets it (about 32 to 64 ticks a second on Windows).
					bool onTheClock = editor.IsPlaying || EditorAutomation.PacedWaiting;
					SetPreciseTimer(onTheClock);
					double spare = 1.0 / TickRate - (clock.Elapsed.TotalSeconds - now);
					if (spare > 0.001)
					{
						if (onTheClock)
						{
							RestExactly(spare);
						}
						else
						{
							// Resting until the clock's next tick, or until a command comes (it starts at once).
							EditorAutomation.WaitForCommand(TimeSpan.FromSeconds(spare));
						}
					}
				}

				// The scripts as they are now: built (or the built ones loaded) before anything runs. The batch run is a command
				// (ImportPendingChanges): what waits for one imports now, a build the load asked for included (tests older than
				// the scripts). Without it that build waited for a command that never came, and -runTests found no tests (exit 0).
				if (!TickUntil(Tick, () =>
				    {
					    editor.ImportPendingChanges();
					    return !editor.IsBusy;
				    }, 900))
				{
					Debug.LogError("[Batch] The editor is still busy after 15 minutes (scripts, assets).");
					return 1;
				}

				if (editor.Scripts != null && editor.Scripts.HasErrors)
				{
					Debug.LogError("[Batch] The scripts do not compile (see the errors above).");
					return 1;
				}

				string scene = options.Get("scene");
				if (scene != null)
				{
					if (!System.IO.File.Exists(AssetDatabase.ToAbsolute(scene)))
					{
						Debug.LogError("[Batch] Scene not found: " + scene);
						return 1;
					}

					editor.OpenScene(scene);
					TickUntil(Tick, () => !editor.IsBusy, 300);
				}

				bool listen = options.Has("listen");
				EditorAutomation.Start(editor, args, listen);
				int code = 0;
				if (options.Has("runtests"))
				{
					code = RunTests(editor, options, Tick);
				}

				string method = code == 0 ? options.Get("executemethod") : null;
				if (method != null)
				{
					Task<int> run = EditorAutomation.ExecuteMethod(method, args);
					TickUntil(Tick, () => run.IsCompleted, double.MaxValue);
					if (run.IsFaulted)
					{
						Debug.LogException(run.Exception?.InnerException ?? run.Exception);
						code = 1;
					}
					else
					{
						code = run.Result;
						if (code != 0)
						{
							Debug.LogError($"[Batch] {method} returned {code}");
						}
					}
				}

				if (listen && code == 0)
				{
					Console.WriteLine($"[Batch] Serving automation commands on {EditorAutomation.ServerName} until 'quit' (LELEngine.Editor.Console -command help)");
					TickUntil(Tick, () => EditorAutomation.QuitRequested, double.MaxValue);
				}

				if (code == 0 && build != null && !build(editor.Project))
				{
					code = 1;
				}

				return code;
			}
			finally
			{
				EditorAutomation.Shutdown();
				editor?.DiscardChangesOnClose();
				editor?.Dispose();
			}
		}

		#endregion

		#region PrivateMethods

		/// <summary>
		///     -runTests: the project's tests (-testFilter, -testCategory) run in the editor, one line per test on the
		///     console, failures with their message and call stack, -testResults as JUnit XML. 0 when every test passed
		///     (skipped ones count as passed), else 1.
		/// </summary>
		private static int RunTests(EditorApplication editor, CommandLine options, Action tick)
		{
			ScriptDomain scripts = editor.Scripts;
			if (scripts != null && scripts.TestDiagnostics.Any(d => d.IsError))
			{
				Debug.LogError("[Tests] The tests do not compile (see the errors above).");
				return 1;
			}

			EditorTests tests = editor.Tests;
			if (tests.Root == null)
			{
				Console.WriteLine("[Tests] No tests in this project (scripts in a folder named Tests under Assets).");
				return 0;
			}

			string filter = options.Get("testfilter");
			string category = options.Get("testcategory");
			List<TestNode> selected = tests.Find(filter, category);
			if (selected.Count == 0)
			{
				Debug.LogError($"[Tests] No test matches{(filter != null ? " -testFilter " + filter : "")}{(category != null ? " -testCategory " + category : "")}.");
				return 1;
			}

			if (!tests.Start(selected, new TestRunOptions()))
			{
				return 1;
			}

			tests.Run.TestFinished += (test, result) =>
			{
				// Written straight to the console: a log message would be the next test's.
				string line = $"[Tests] {result.Outcome,-12} {test.FullName} ({result.Seconds * 1000:0.#} ms)";
				Console.WriteLine(result.Outcome == TestOutcome.Failed ? "[Error] " + line : line);
				if (result.Outcome != TestOutcome.Passed && !string.IsNullOrEmpty(result.Message))
				{
					Console.WriteLine("    " + result.Message.Replace("\n", "\n    "));
				}

				if (result.Outcome == TestOutcome.Failed && result.StackTrace != null)
				{
					Console.WriteLine("    " + result.StackTrace.Replace("\n", "\n    "));
				}
			};
			TickUntil(tick, () => !tests.IsRunning, double.MaxValue);

			TestRun run = tests.Run;
			int fixtureFailures = 0;
			foreach (TestResult result in run.Results.Values.Where(r => run.Tests.All(t => t.FullName != r.FullName)))
			{
				fixtureFailures++;
				Console.WriteLine($"[Error] [Tests] {result.FullName}: {result.Message}");
			}

			string resultsFile = options.Get("testresults");
			if (resultsFile != null)
			{
				TestReport.WriteJUnit(run, resultsFile, tests.Root.Name);
				Console.WriteLine("[Tests] Results written to " + System.IO.Path.GetFullPath(resultsFile));
			}

			Console.WriteLine("[Tests] " + TestReport.Summary(run));
			return run.Failed > 0 || fixtureFailures > 0 || run.Completed < run.Tests.Count ? 1 : 0;
		}

		/// <summary>
		///     Windows' timer at 1 ms while ticks are on the clock, the system's own otherwise: with its default 15.6 ms a
		///     tick's rest of 16.7 ms took 31, so play mode and "wait 60" ran at 32 ticks a second, not 60.
		/// </summary>
		private static void SetPreciseTimer(bool on)
		{
			if (on == preciseTimer || !OperatingSystem.IsWindows())
			{
				return;
			}

			preciseTimer = on;
			if (on)
			{
				timeBeginPeriod(1);
			}
			else
			{
				timeEndPeriod(1);
			}
		}

		/// <summary>Sleeps what the timer measures surely, and yields the last millisecond away.</summary>
		private static void RestExactly(double seconds)
		{
			long target = Stopwatch.GetTimestamp() + (long)(seconds * Stopwatch.Frequency);
			int sleep = (int)(seconds * 1000) - 1;
			if (sleep > 0)
			{
				Thread.Sleep(sleep);
			}

			while (Stopwatch.GetTimestamp() < target)
			{
				Thread.Yield();
			}
		}

		[System.Runtime.InteropServices.DllImport("winmm")]
		private static extern uint timeBeginPeriod(uint uPeriod);

		[System.Runtime.InteropServices.DllImport("winmm")]
		private static extern uint timeEndPeriod(uint uPeriod);

		private static bool TickUntil(Action tick, Func<bool> done, double timeoutSeconds)
		{
			var clock = Stopwatch.StartNew();
			// A few ticks first: the file watchers and the first build request need them.
			for (int i = 0; i < 3; i++)
			{
				tick();
			}

			while (!done())
			{
				if (clock.Elapsed.TotalSeconds > timeoutSeconds)
				{
					return false;
				}

				tick();
			}

			return true;
		}

		#endregion
	}
}
