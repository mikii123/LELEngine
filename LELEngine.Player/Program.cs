using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using LELEngine.Rendering;
using LELEngine.Mathematics;
using LELEngine.Windowing;

namespace LELEngine.Player
{
	/// <summary>
	///     Runs a game build: reads boot.json next to its own assembly, opens the window with the splash screen as its
	///     first image, and meanwhile loads the game in the background (<see cref="GameLoader" />: the data folder's
	///     index, the project settings, the scripts assembly, the renderer, the start scene). The start scene replaces
	///     the splash screen once it has loaded and the splash screen's time is up; then the game loop runs. A window
	///     application (no console): the log goes to Player.log, with the startup times.
	///     Command line overrides (testing): data=folder game=assembly.dll scene=assetPath fullscreen=0|1
	///     screenshot=folder screenshotframe=N exitframe=N focus=0 shadercache=0 (no program binary cache)
	///     vsync=0|1 (else Project Settings > Graphics > VSync) shaderhelper=0 (no compile helper process)
	///     framesinflight=1|2 (else Project Settings > Graphics > Frames In Flight)
	///     graphics=opengl|vulkan (else the API the game was built for: Project Settings > Graphics > Graphics API)
	///     ssaa=factor ssaafilter=gaussian|area|lanczos ssaasmooth=0..1 (else Project Settings > Graphics > Super Sampling).
	///     compileshaders=requestFile runs the game as its own shader compile helper (<see cref="Shaders.ShaderCompileHelper" />).
	///     Linked shader programs are kept as the driver's binaries in the user's local app data
	///     (LELEngine/&lt;title&gt;/ShaderCache, <see cref="Shaders.ProgramBinaryCache" />): later starts compile nothing.
	/// </summary>
	internal static class Program
	{
		#region PrivateFields

		// Startup times in the log count from the process start: the .NET runtime's part (until Main) plus this clock.
		private static Stopwatch clock;
		private static DateTime mainStartUtc;
		private static double runtimeStartupMs = -1;

		#endregion

		#region PrivateMethods

		private static int Main(string[] args)
		{
			// The game started as its own shader compile helper: no window, no log of its own (the game reads its output).
			string compileRequest = GetValue(args, Shaders.ShaderCompileHelper.Argument);
			if (compileRequest != null)
			{
				return Shaders.ShaderCompileHelper.RunHelper(compileRequest);
			}

			clock = Stopwatch.StartNew();
			mainStartUtc = DateTime.UtcNow;
			string baseDirectory = AppContext.BaseDirectory;
			BootConfig boot = BootConfig.Load(Path.Combine(baseDirectory, BootConfig.FileName));
			// The game's folder, with the executable, is the one that holds its data (the assemblies are in Bin/ there).
			string gameFolder = Path.GetFullPath(Path.Combine(baseDirectory, boot.DataFolder, ".."));
			using (StreamWriter log = OpenLog(gameFolder, boot.Title))
			{
				if (log != null)
				{
					TextWriter file = TextWriter.Synchronized(log);
					Console.SetOut(new TeeWriter(Console.Out, file));
					Console.SetError(new TeeWriter(Console.Error, file));
				}

				// Player.log: every message with its call stack (Debug's carry theirs, console writes get the writer's).
				ConsoleLogWriter.Install();
				try
				{
					return Run(args, baseDirectory, boot);
				}
				catch (Exception e)
				{
					Debug.LogException(e);
					return 1;
				}
				finally
				{
					Console.Out.Flush();
				}
			}
		}

		/// <summary>
		///     Player.log next to the executable; in the user's local app data when the game folder is read-only
		///     (installed under Program Files).
		/// </summary>
		private static StreamWriter OpenLog(string gameFolder, string title)
		{
			string[] folders =
			{
				gameFolder,
				Application.PersistentDataPathFor(title)
			};

			foreach (string folder in folders)
			{
				try
				{
					Directory.CreateDirectory(folder);
					return new StreamWriter(Path.Combine(folder, "Player.log"), false, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
				}
				catch (Exception)
				{
					// Not writable: try the next folder.
				}
			}

			return null;
		}

		private static int Run(string[] args, string baseDirectory, BootConfig boot)
		{
			string dataFolder = Path.GetFullPath(Path.Combine(baseDirectory, GetValue(args, "data") ?? boot.DataFolder));
			string gameAssembly = GetValue(args, "game") ?? boot.GameAssembly;
			string startScene = GetValue(args, "scene") ?? boot.StartScene;
			string fullscreen = GetValue(args, "fullscreen");

			if (!Directory.Exists(dataFolder))
			{
				Console.WriteLine("[Player] Data folder not found: " + dataFolder);
				return 1;
			}

			if (string.IsNullOrEmpty(startScene))
			{
				Console.WriteLine("[Player] No start scene in " + BootConfig.FileName);
				return 1;
			}

			// The game's own files between runs (PlayerPrefs, remapped controls): LELEngine/<title> in the local app data.
			Application.persistentDataPath = Application.PersistentDataPathFor(boot.Title);
			Log("Persistent data " + Application.persistentDataPath);

			// The driver's binaries of the programs an earlier start linked (before the loader builds the first shader).
			if (GetValue(args, "shadercache") != "0")
			{
				Shaders.ProgramBinaryCache.Folder = Path.Combine(Application.persistentDataPath, "ShaderCache");
			}

			// The game's own executable compiles what the game asks for (ShaderCompilation) in a process of its own, into
			// the binary cache: drivers that stop every context of a process while one compiles then leave the game's
			// frames alone. shaderhelper=0 compiles in the game's process.
			if (GetValue(args, "shaderhelper") != "0")
			{
				Shaders.ShaderCompileHelper.Executable = Environment.ProcessPath;
			}

			// While the window opens: the splash screen's logo is read, and the loading that needs no GL context starts.
			Task<SplashScreen> splashFile = Task.Run(() => SplashScreen.Load(boot.SplashScreen, baseDirectory));
			var loader = new GameLoader(
				dataFolder,
				string.IsNullOrEmpty(boot.ProjectSettings) ? null : Path.GetFullPath(Path.Combine(baseDirectory, boot.ProjectSettings)),
				string.IsNullOrEmpty(gameAssembly) ? null : Path.GetFullPath(Path.Combine(baseDirectory, gameAssembly)),
				startScene);
			loader.SettingsLoaded = () => ApplySuperSampling(args);
			loader.Start();

			// The window the game chose last time (Screen keeps it in PlayerPrefs), else boot.json's; fullscreen=0|1 wins.
			bool savedSize = PlayerPrefs.HasKey(Screen.WidthKey) && PlayerPrefs.HasKey(Screen.HeightKey);
			int width = savedSize ? Math.Max(16, PlayerPrefs.GetInt(Screen.WidthKey)) : boot.Width;
			int height = savedSize ? Math.Max(16, PlayerPrefs.GetInt(Screen.HeightKey)) : boot.Height;
			bool savedMode = PlayerPrefs.HasKey(Screen.FullScreenKey);
			bool full = fullscreen != null ? fullscreen == "1" : savedMode ? PlayerPrefs.GetInt(Screen.FullScreenKey) != 0 : boot.Fullscreen;
			// Full screen has a size of its own: the display mode chosen for it, else the desktop's.
			Mathematics.Vector2i? fullSize = Screen.SavedFullScreenSize();
			string window = !full ? $"{width}x{height} windowed" : fullSize.HasValue ? $"full screen at {fullSize.Value.X}x{fullSize.Value.Y}" : "full screen at the desktop's size";
			Log($"Window {window}" + (fullscreen != null ? " (command line)" : savedSize || savedMode ? " (the game's last choice, PlayerPrefs)" : ""));

			// The graphics API the game was built for (Project Settings > Graphics, in boot.json: the window comes before
			// the project settings are read); graphics=opengl / vulkan wins.
			string graphics = GetValue(args, "graphics");
			Graphics.GraphicsApi api;
			if (graphics == null || !Graphics.GraphicsDevice.TryParseApi(graphics, out api))
			{
				if (graphics != null)
				{
					Log($"Unknown graphics API '{graphics}' on the command line. Using {BootConfig.FileName}.");
					graphics = null;
				}

				if (!Graphics.GraphicsDevice.TryParseApi(boot.GraphicsApi, out api))
				{
					Log($"Unknown graphics API '{boot.GraphicsApi}' in {BootConfig.FileName}. Using {api}.");
				}
			}

			Graphics.GraphicsDevice.RequestedApi = api;

			// The window opens hidden and at its final size and state; it appears with the splash screen drawn, so its
			// first image is never blank. The engine's shaders compile later, on the loader thread.
			Window.StartFocused = GetValue(args, "focus") != "0";
			Window.StartHidden = GetValue(args, "hidden") == "1";
			Game.CreateWindow(new GameWindowOptions
			{
				Width = width,
				Height = height,
				Title = boot.Title,
				Fullscreen = full,
				FullscreenSize = fullSize,
				Visible = false,
				CreateRenderer = false
			});
			GameHost host = Game.Mono;
			Log("Graphics API " + Graphics.GraphicsDevice.CurrentApi + (graphics != null ? " (command line)" : "")
				+ (Graphics.GraphicsDevice.FellBackFrom.HasValue ? $" ({Graphics.GraphicsDevice.FellBackFrom} is not available on this machine)" : ""));

			host.RunInBackground = boot.RunInBackground;
			Action<FramebufferResizeEventArgs> resized = e => loader.RequestSplashRedraw(e.Width, e.Height);
			host.FramebufferResize += resized;

			SplashScreen splash = splashFile.Result;
			try
			{
				Vector2i size = host.FramebufferSize;
				host.Show(() => splash.Draw(size.X, size.Y));
				var shown = Stopwatch.StartNew();
				double shownAt = clock.Elapsed.TotalMilliseconds;

				bool loaded = WaitForLoader(host, loader, splash);
				Log(boot.SplashScreen != null
					? $"Splash screen shown {SinceStart(shownAt)} ms after the start"
					: $"Window shown {SinceStart(shownAt)} ms after the start (no splash screen)");
				if (!loaded)
				{
					return loader.Error != null ? Fail(loader.Error) : 0;
				}

				Log($"Loaded in the background ({loader.Summary}), {SinceStart(clock.Elapsed.TotalMilliseconds)} ms after the start");

				// The rest of the splash screen's time, when the loading took less.
				while (!host.IsExiting && shown.Elapsed.TotalSeconds < splash.Duration)
				{
					RedrawSplashIfResized(host, loader, splash);
					host.ProcessEvents(Math.Max(0.001, splash.Duration - shown.Elapsed.TotalSeconds));
				}
			}
			finally
			{
				host.FramebufferResize -= resized;
				splash.Dispose();
			}

			if (host.IsExiting)
			{
				return 0;
			}

			InstallTestHooks(args);

			// The project's choice, read by the loader with the settings; vsync=0 / 1 on the command line wins.
			string vsync = GetValue(args, "vsync");
			bool waitForDisplay = vsync != null ? vsync != "0" : ProjectSettings.Current.Graphics?.VSync ?? true;
			host.VSync = waitForDisplay ? LELEngine.Windowing.VSyncMode.On : LELEngine.Windowing.VSyncMode.Off;
			Log("VSync " + (waitForDisplay ? "on" : "off") + (vsync != null ? " (command line)" : ""));
			// Frames the CPU may prepare ahead of the GPU (Vulkan): the project's choice, framesinflight=1 / 2 wins.
			string framesInFlight = GetValue(args, "framesinflight");
			LELEngine.Graphics.GraphicsDevice.FramesInFlight = int.TryParse(framesInFlight, out int frames) ? frames : ProjectSettings.Current.Graphics?.FramesInFlight ?? 0;
			Log("Frames in flight " + (LELEngine.Graphics.GraphicsDevice.FramesInFlight > 0 ? LELEngine.Graphics.GraphicsDevice.FramesInFlight.ToString() : "auto") + (framesInFlight != null ? " (command line)" : ""));
			// The clouds start with the scene's lifecycle, after the loader's frames: the first frame waits for them behind the
			// splash screen, so the scene does not show without its fog and fill it in a few frames later.
			LELEngine.Volumetrics.VolumetricRuntime.CompleteClouds = true;
			bool first = true;
			host.RenderFrame += _ =>
			{
				// After the frame was drawn.
				if (first)
				{
					LELEngine.Volumetrics.VolumetricRuntime.CompleteClouds = false;
					first = false;
					Log($"Start scene's first frame {SinceStart(clock.Elapsed.TotalMilliseconds)} ms after the start");
				}
			};

			// The scene's lifecycle starts when the window loads (GameHost.OnLoad), on this thread.
			host.Run();
			// What the game set and did not save itself (Unity saves PlayerPrefs on quit too).
			PlayerPrefs.Save();
			return 0;
		}

		/// <summary>
		///     Keeps the window responsive while the loader works: hands it the GL context when it asks (the splash
		///     screen is up by then), redraws the splash screen after a resize while this thread holds the context, and
		///     takes the context back when the loader is done. False when the game does not start: the window was
		///     closed (the loader stops after its current step) or the loading failed.
		/// </summary>
		private static bool WaitForLoader(GameHost host, GameLoader loader, SplashScreen splash)
		{
			bool holdsContext = true;
			bool closed = false;
			while (!loader.IsDone)
			{
				if (host.IsExiting && !closed)
				{
					closed = true;
					host.IsVisible = false;
					loader.Cancel();
				}

				if (holdsContext && loader.WantsContext && !closed)
				{
					Vector2i size = host.ClientSize;
					host.Context.MakeNoneCurrent();
					holdsContext = false;
					loader.GiveContext(host, splash, size.X, size.Y);
				}

				if (holdsContext)
				{
					RedrawSplashIfResized(host, loader, splash);
				}

				// The loader wakes this wait when it is done; its context request waits for the timeout at most.
				host.ProcessEvents(0.01);
			}

			if (!holdsContext)
			{
				host.Context.MakeCurrent();
			}

			return !closed && loader.Error == null && !host.IsExiting;
		}

		private static void RedrawSplashIfResized(GameHost host, GameLoader loader, SplashScreen splash)
		{
			if (loader.TakeSplashRedraw(out int width, out int height))
			{
				splash.Draw(width, height);
				host.Present();
			}
		}

		private static int Fail(Exception error)
		{
			Debug.LogException(error);
			return 1;
		}

		private static void Log(string message)
		{
			Console.WriteLine("[Player] " + message);
		}

		/// <summary>Milliseconds from the process start to a time of Main's clock (the runtime's startup is read once, off the critical path).</summary>
		private static long SinceStart(double clockMs)
		{
			if (runtimeStartupMs < 0)
			{
				try
				{
					runtimeStartupMs = Math.Max(0, (mainStartUtc - Process.GetCurrentProcess().StartTime.ToUniversalTime()).TotalMilliseconds);
				}
				catch (Exception)
				{
					runtimeStartupMs = 0;
				}
			}

			return (long)(runtimeStartupMs + clockMs);
		}

		/// <summary>
		///     Testing aid: screenshot=folder screenshotframe=N writes frame N, exitframe=N closes the game,
		///     exec=Namespace.Type.Method calls a static method of the game's scripts (no parameters) once, in the game
		///     loop's first frame: a scripted scenario of a built game (it may add a component that drives the rest).
		/// </summary>
		private static void InstallTestHooks(string[] args)
		{
			string screenshotFolder = GetValue(args, "screenshot");
			int screenshotFrame = int.TryParse(GetValue(args, "screenshotframe"), out int s) ? s : 120;
			int exitFrame = int.TryParse(GetValue(args, "exitframe"), out int e) ? e : 0;
			string exec = GetValue(args, "exec");
			if (screenshotFolder == null && exitFrame <= 0 && exec == null)
			{
				return;
			}

			int frame = 0;
			Game.Mono.UpdateFrame += _ =>
			{
				frame++;
				if (exec != null && frame == 1)
				{
					Execute(exec);
				}

				if (screenshotFolder != null && frame == screenshotFrame)
				{
					Game.Renderer?.FrameDumper.Start(screenshotFolder, 1);
				}

				if (exitFrame > 0 && frame >= exitFrame)
				{
					Game.Mono.Close();
				}
			};
		}

		// exec=Namespace.Type.Method: a static method without parameters, in any loaded assembly (the game's scripts).
		private static void Execute(string name)
		{
			int dot = name.LastIndexOf('.');
			if (dot <= 0)
			{
				Log("exec=" + name + ": expected Namespace.Type.Method");
				return;
			}

			string typeName = name.Substring(0, dot);
			string methodName = name.Substring(dot + 1);
			foreach (System.Reflection.Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
			{
				Type type = assembly.GetType(typeName, false);
				System.Reflection.MethodInfo method = type?.GetMethod(methodName, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic, Type.EmptyTypes);
				if (method == null)
				{
					continue;
				}

				try
				{
					Log("exec " + name);
					method.Invoke(null, null);
				}
				catch (Exception e)
				{
					Debug.LogException(e.InnerException ?? e);
				}

				return;
			}

			Log("exec=" + name + ": no such static method without parameters");
		}

		/// <summary>
		///     Super sampling starts as the project set it (Project Settings > Graphics, shipped in the build's settings);
		///     ssaa=factor (1 off .. 4), ssaafilter=gaussian|area|lanczos and ssaasmooth=0..1 on the command line win, and
		///     the game may change it at any time (<see cref="QualitySettings.superSampling" />).
		/// </summary>
		private static void ApplySuperSampling(string[] args)
		{
			var culture = System.Globalization.CultureInfo.InvariantCulture;
			var style = System.Globalization.NumberStyles.Float;
			bool overridden = false;
			if (float.TryParse(GetValue(args, "ssaa"), style, culture, out float factor))
			{
				QualitySettings.superSampling = factor;
				overridden = true;
			}

			if (Enum.TryParse(GetValue(args, "ssaafilter") ?? "", true, out SuperSamplingFilter filter) && Enum.IsDefined(filter))
			{
				QualitySettings.superSamplingFilter = filter;
				overridden = true;
			}

			if (float.TryParse(GetValue(args, "ssaasmooth"), style, culture, out float smoothness))
			{
				QualitySettings.superSamplingSmoothness = smoothness;
				overridden = true;
			}

			SuperSamplingSettings settings = ProjectSettings.Current.Graphics?.SuperSampling;
			if (settings == null)
			{
				return;
			}

			string text = settings.Factor > 1.001f
				? $"{SuperSamplingSettings.Label(settings.Factor)} {settings.Filter}" + (settings.Filter == SuperSamplingFilter.Gaussian ? $" (smoothness {settings.Smoothness.ToString("0.00", culture)})" : "")
				: "off";
			Log("Super sampling " + text + (overridden ? " (command line)" : ""));
		}

		private static string GetValue(string[] args, string name)
		{
			foreach (string arg in args)
			{
				int eq = arg.IndexOf('=');
				if (eq > 0 && string.Equals(arg.Substring(0, eq), name, StringComparison.OrdinalIgnoreCase))
				{
					return arg.Substring(eq + 1).Trim();
				}
			}

			return null;
		}

		#endregion

		#region NestedTypes

		/// <summary>Writes to the console (when there is one or stdout is redirected) and the log file.</summary>
		private sealed class TeeWriter : TextWriter
		{
			private readonly TextWriter first;
			private readonly TextWriter second;

			public TeeWriter(TextWriter first, TextWriter second)
			{
				this.first = first;
				this.second = second;
			}

			public override System.Text.Encoding Encoding => first.Encoding;

			public override void Write(char value)
			{
				first.Write(value);
				second.Write(value);
			}

			public override void Write(string value)
			{
				first.Write(value);
				second.Write(value);
			}

			public override void WriteLine(string value)
			{
				first.WriteLine(value);
				second.WriteLine(value);
			}

			public override void Flush()
			{
				first.Flush();
				second.Flush();
			}
		}

		#endregion
	}
}
