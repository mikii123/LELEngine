using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace LELEngine.Editor
{
	internal static class Program
	{
		#region PrivateMethods

		[STAThread]
		private static int Main(string[] args)
		{
			CommandLine options = CommandLine.Parse(args);
			bool help = options.Has("help") || options.Has("h");

			// -command / -script: a client of a running editor's automation server (nothing of the editor starts here).
			if (options.Has("command") || options.Has("script"))
			{
				bool ownConsole = ConsoleHost.Ensure();
				int code = Automation.AutomationClient.Run(args);
				ConsoleHost.Release(ownConsole);
				return code;
			}

			// Model import: Assimp for the formats beyond .obj, and the imports' materials as project assets.
			ModelAssets.RegisterBackend(new AssimpModelBackend());
			ModelAssets.MaterialExtractor = new ModelMaterialExtractor();

			// Using a destroyed object names the line that destroyed it (ObjectDestroyedException).
			EngineObject.RecordDestroyStackTraces = true;

			// -batchmode: no window, no UI, a console (build machines, scripts).
			if (help || options.Has("batchmode"))
			{
				bool ownConsole = ConsoleHost.Ensure();
				int code = help ? ShowHelp() : BatchMode.Run(args);
				ConsoleHost.Release(ownConsole);
				return code;
			}

			return RunEditor(args);
		}

		/// <summary>
		///     The project chooser in its own small window first (no editor window exists yet), then the editor's window
		///     on the chosen project. A command line naming a project (project=, -projectPath, newproject=: automated
		///     runs) opens the editor directly. File > Close Project shows the chooser again from the editor
		///     (<see cref="EditorApplication" />): its window, GL context and caches stay for the next project.
		/// </summary>
		private static int RunEditor(string[] args)
		{
			// Console writes with their call stack from the start (the project chooser too); the editor's console log takes
			// its place when the editor starts.
			ConsoleLogWriter.Install();

			// The driver's binaries of the programs linked before (keyed by their final sources: an edited shader compiles
			// again), before the first window builds a shader and before a project's import begins; shadercache=0 compiles
			// everything, as the player's switch. A project's are its Library's, compiled as its assets import (ShaderImport);
			// this machine's folder keeps the project chooser's own and the device's caches (Vulkan's pipelines: they depend
			// on no project).
			if (Array.IndexOf(args, "shadercache=0") < 0)
			{
				string machineCache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LELEngine", "Editor", "ShaderCache");
				LELEngine.Shaders.ProgramBinaryCache.Folder = machineCache;
				LELEngine.Shaders.ProgramBinaryCache.DeviceCacheFolder = machineCache;
				ShaderImport.Enabled = true;
			}

			// A project named on the command line: its full import begins now, its bar shown at once (MainWindow.Create
			// finishes it once the editor's window exists, before that window shows).
			AssetPreimport.Opening preimport = EditorApplication.OpensProjectDirectly(args) ? MainWindow.BeginPreimport(args) : null;

			// The user's preferences first: the theme applies to the first window; a project named on the command line brings
			// its own (its UserSettings, made now when it has none) before its import asks the library cache server.
			EditorPreferences.Initialize(args);
			OpenProjectPreferences(args);
			// Model imports ask the library cache server set up there (the textures' and fields' bakes ask it themselves).
			ModelAssets.ResultCache = LibraryCacheServer.Instance;
			// layoutfile=path: a layout of the run's own (automated runs then read and write it, never the user's).
			ImGuiController.LayoutFileOverride = Array.Find(args, a => a.StartsWith("layoutfile=", StringComparison.OrdinalIgnoreCase))?.Substring("layoutfile=".Length).Trim('"');
			ImGuiController.ReadOnlyLayouts = EditorApplication.IsAutomatedRun(args) && ImGuiController.LayoutFileOverride == null;
			HierarchyExpansion.Initialize(args);

			// focus=0: automated runs open their windows without taking the keyboard focus.
			Window.StartFocused = Array.IndexOf(args, "focus=0") < 0;
			// hidden=1: automated runs that are only driven by commands never show their windows (nor give them the focus).
			Window.StartHidden = Array.IndexOf(args, "hidden=1") >= 0;
			if (!EditorApplication.OpensProjectDirectly(args))
			{
				if (Window.StartHidden)
				{
					// The project chooser is a window: nobody could choose in one that is not shown.
					Console.Error.WriteLine("[Editor] hidden=1 needs a project to open (project=<folder>).");
					return 1;
				}

				// The chooser's window makes the graphics device (graphics=, else OpenGL).
				LELEngine.Graphics.GraphicsDevice.RequestedApi = ProjectGraphicsApi.Requested(args, null);
				string chosen = LauncherWindow.Choose(null);
				if (chosen == null)
				{
					return 0;
				}

				// The device is the chooser's: a project on another graphics API opens in an editor process of its own.
				if (ProjectGraphicsApi.NeedsNewProcess(ProjectGraphicsApi.Of(chosen), args))
				{
					return ProjectGraphicsApi.Relaunch(args, chosen) ? 0 : 1;
				}

				args = ProjectGraphicsApi.WithProject(args, chosen);
				OpenProjectPreferences(args);
				// The chosen project's full import begins now, its bar shown at once.
				preimport = MainWindow.BeginPreimport(args);
			}
			else
			{
				// The project's graphics API (Project Settings > Graphics), as its built game runs; graphics= wins.
				LELEngine.Graphics.GraphicsDevice.RequestedApi = ProjectGraphicsApi.Requested(args, EditorApplication.ProjectArgument(args));
			}

			using (MainWindow window = MainWindow.Create(args, preimport))
			{
				window.Run();
			}

			// Restart Editor (a project whose graphics API changed), or a project chosen after File > Close Project that runs
			// on another API: the same editor again, in a process of its own.
			string restart = EditorApplication.RestartProject;
			if (restart != null)
			{
				return ProjectGraphicsApi.Relaunch(args, restart) ? 0 : 1;
			}

			return 0;
		}

		/// <summary>The project the command line names: its user settings (<see cref="UserSettings.Seed" />) and preferences.</summary>
		private static void OpenProjectPreferences(string[] args)
		{
			string root = EditorApplication.ProjectFolderArgument(args);
			if (root != null && ProjectInfo.IsProjectFolder(root))
			{
				UserSettings.Seed(root, EditorApplication.IsAutomatedRun(args));
				EditorPreferences.OpenProject(root);
			}
		}

		private static int ShowHelp()
		{
			Console.WriteLine(BatchMode.Usage);
			return 0;
		}

		#endregion
	}

	/// <summary>
	///     Console of batch mode. The editor is a window application (no console when it shows its UI); in batch mode it
	///     writes to the terminal it was started from, or to a console window of its own when there is none (started
	///     from Explorer). Redirected output (build machines) and the console twin LELEngine.Editor.Console.exe need
	///     nothing.
	/// </summary>
	internal static class ConsoleHost
	{
		#region PrivateFields

		private const int AttachParentProcess = -1;
		private const int StdOutputHandle = -11;
		private const uint FileTypeUnknown = 0;
		private const int ProcessBasicInformationClass = 0;

		#endregion

		#region PrivateFields

		// The console window made for this process belongs to a person: started from the desktop (Explorer, a shortcut).
		private static bool openedByPerson;

		#endregion

		#region PublicMethods

		/// <summary>Makes the console output visible; true when a console window was created for this process.</summary>
		public static bool Ensure()
		{
			if (!OperatingSystem.IsWindows() || GetConsoleWindow() != IntPtr.Zero || IsOutputRedirected())
			{
				return false;
			}

			if (AttachConsole(AttachParentProcess))
			{
				ReopenStreams();
				// The calling shell printed its prompt already: start on a fresh line.
				Console.WriteLine();
				return false;
			}

			if (AllocConsole())
			{
				ReopenStreams();
				openedByPerson = StartedFromDesktop();
				return true;
			}

			return false;
		}

		/// <summary>
		///     A console window of its own would close with the process: keep it until a key is pressed, but only for a
		///     person who opened it from the desktop (Explorer, a shortcut) and sees it. A process started by a script, an
		///     agent or a tool (PowerShell's Start-Process, hidden or not) never waits: nobody presses a key there, and a batch
		///     editor told to 'quit' stayed for ever after its work.
		/// </summary>
		public static void Release(bool ownConsole)
		{
			if (!ownConsole || !openedByPerson || !IsWindowVisible(GetConsoleWindow()))
			{
				return;
			}

			Console.WriteLine("Press any key to close.");
			try
			{
				Console.ReadKey(true);
			}
			catch (InvalidOperationException)
			{
				// No keyboard input available.
			}
		}

		#endregion

		#region PrivateMethods

		private static bool IsOutputRedirected()
		{
			IntPtr handle = GetStdHandle(StdOutputHandle);
			return handle != IntPtr.Zero && handle != new IntPtr(-1) && GetFileType(handle) != FileTypeUnknown;
		}

		/// <summary>The parent process is the desktop's shell (Explorer), and started before this one (not a reused id).</summary>
		private static bool StartedFromDesktop()
		{
			try
			{
				using Process self = Process.GetCurrentProcess();
				var information = new ProcessBasicInformation();
				if (NtQueryInformationProcess(self.Handle, ProcessBasicInformationClass, ref information, Marshal.SizeOf<ProcessBasicInformation>(), out _) != 0)
				{
					return false;
				}

				using Process parent = Process.GetProcessById((int)information.InheritedFromUniqueProcessId);
				return string.Equals(parent.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase) && parent.StartTime <= self.StartTime;
			}
			catch (Exception)
			{
				// The parent has ended or cannot be read: not a person's desktop.
				return false;
			}
		}

		private static void ReopenStreams()
		{
			var output = new StreamWriter(new FileStream("CONOUT$", FileMode.Open, FileAccess.Write)) { AutoFlush = true };
			Console.SetOut(output);
			Console.SetError(output);
			Console.SetIn(new StreamReader(new FileStream("CONIN$", FileMode.Open, FileAccess.Read)));
		}

		[DllImport("kernel32.dll", SetLastError = true)]
		private static extern bool AttachConsole(int processId);

		[DllImport("kernel32.dll", SetLastError = true)]
		private static extern bool AllocConsole();

		[DllImport("kernel32.dll")]
		private static extern IntPtr GetConsoleWindow();

		[DllImport("user32.dll")]
		private static extern bool IsWindowVisible(IntPtr window);

		[DllImport("kernel32.dll")]
		private static extern IntPtr GetStdHandle(int handle);

		[DllImport("kernel32.dll")]
		private static extern uint GetFileType(IntPtr handle);

		[DllImport("ntdll.dll")]
		private static extern int NtQueryInformationProcess(IntPtr process, int informationClass, ref ProcessBasicInformation information, int length, out int returnLength);

		#endregion

		#region NestedTypes

		[StructLayout(LayoutKind.Sequential)]
		private struct ProcessBasicInformation
		{
			public IntPtr ExitStatus;
			public IntPtr PebBaseAddress;
			public IntPtr AffinityMask;
			public IntPtr BasePriority;
			public IntPtr UniqueProcessId;
			public IntPtr InheritedFromUniqueProcessId;
		}

		#endregion
	}
}
