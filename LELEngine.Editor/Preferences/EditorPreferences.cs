using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using NVector4 = System.Numerics.Vector4;

namespace LELEngine.Editor
{
	/// <summary>
	///     The user's editor preferences (Edit > Preferences...). What is the same for every project is this class: the theme
	///     of every editor window, the console, the external script editor, the editor scripts' values; preferences.json in
	///     the editor's data folder (%APPDATA%/LELEngine/Editor). What belongs to a project is <see cref="Project" />: play
	///     sessions, the library cache server, the windows' toggles; the project's UserSettings/Preferences.json, never
	///     committed (<see cref="UserSettings" />), read when the project opens (<see cref="OpenProject" />). Until 2026-12-21
	///     those were in preferences.json for every project at once, and one project's servers took the others' sessions and
	///     imports. Both files are saved a moment after a change (<see cref="Update" />), each only when its text changed;
	///     another editor's change to either is read back. Automated runs use the defaults and save nothing, unless
	///     preferencesfile=path names a file of their own: that one file then holds both, as preferences.json did.
	/// </summary>
	internal sealed class EditorPreferences
	{
		#region PublicFields

		public ThemePreferences Theme = new ThemePreferences();
		public ConsolePreferences Console = new ConsolePreferences();
		public ExternalToolsPreferences ExternalTools = new ExternalToolsPreferences();

		/// <summary>The editor scripts' own values (<see cref="EditorPrefs" />) by key, as invariant text.</summary>
		public Dictionary<string, string> Prefs = new Dictionary<string, string>();

		/// <summary>
		///     Sections this editor does not read, written back as they are: what the file held for every project before
		///     2026-12-21 (PlaySessions, CacheServer, Toggles: the start of a project without settings of its own,
		///     <see cref="UserSettings.Seed" />), a newer editor's.
		/// </summary>
		[JsonExtensionData]
		public Dictionary<string, JsonElement> OtherSections { get; set; }

		public static EditorPreferences Current { get; private set; } = new EditorPreferences();

		/// <summary>The open project's preferences; the defaults while no project is open (nothing of them is saved then).</summary>
		public static ProjectPreferences Project { get; private set; } = new ProjectPreferences();

		/// <summary>Bumped on every change, and when a project's preferences come or go (the console re-filters its entries, the servers read their settings again).</summary>
		public static int Version { get; private set; }

		/// <summary>Bumped when the theme changes: every editor window applies it again before its next frame.</summary>
		public static int ThemeVersion { get; private set; }

		public static string DefaultFile => Path.Combine(RecentProjects.EditorDataFolder, "preferences.json");

		/// <summary>The file read and written (null: an automated run without preferencesfile=, nothing is saved).</summary>
		public static string File { get; private set; }

		/// <summary>
		///     The open project's file (null: no project, or an automated run without preferencesfile=, nothing of the project's
		///     is saved; <see cref="File" /> itself with preferencesfile=).
		/// </summary>
		public static string ProjectFile { get; private set; }

		#endregion

		#region PrivateFields

		private static readonly JsonSerializerOptions Json = new JsonSerializerOptions
		{
			IncludeFields = true,
			WriteIndented = true,
			Converters = { new JsonStringEnumConverter() }
		};

		private const double SaveDelay = 0.4;
		private const double ReadBackInterval = 2.0;

		private static bool dirty;
		private static double changedAt;
		private static double checkedAt;

		/// <summary>preferencesfile=: one file of the run's own holds the project's preferences too.</summary>
		private static bool oneFile;

		/// <summary>Each file as this editor last read or wrote it: an unchanged one is not written again.</summary>
		private static string fileText;
		private static string projectText;
		private static DateTime fileStamp;
		private static DateTime projectStamp;

		#endregion

		#region PublicMethods

		/// <summary>Reads the preferences (before the first window opens: the theme applies to it).</summary>
		public static void Initialize(string[] args)
		{
			string named = null;
			foreach (string arg in args)
			{
				if (arg.StartsWith("preferencesfile=", StringComparison.OrdinalIgnoreCase))
				{
					named = arg.Substring("preferencesfile=".Length).Trim('"');
				}
			}

			oneFile = named != null;
			File = named ?? (EditorApplication.IsAutomatedRun(args) ? null : DefaultFile);
			Current = Read<EditorPreferences>(File, out fileText, out fileStamp) ?? new EditorPreferences();
			Current.Normalize();
			Current.ApplyToEngine();
			ProjectFile = null;
			Project = new ProjectPreferences();
			Project.Normalize();
			Version++;
			ThemeVersion++;
		}

		/// <summary>A project opens: its preferences are read (its UserSettings, or the run's own file with preferencesfile=).</summary>
		public static void OpenProject(string projectRoot)
		{
			Flush();
			ProjectFile = oneFile ? File : File == null || projectRoot == null ? null : UserSettings.PathOf(projectRoot, UserSettings.Preferences);
			Project = Read<ProjectPreferences>(ProjectFile, out projectText, out projectStamp) ?? new ProjectPreferences();
			Project.Normalize();
			MarkRead();
		}

		/// <summary>The project closes: its preferences are saved, the defaults take their place until the next one opens.</summary>
		public static void CloseProject()
		{
			Flush();
			ProjectFile = null;
			projectText = null;
			Project = new ProjectPreferences();
			Project.Normalize();
			MarkRead();
		}

		public static bool GetToggle(string key, bool fallback)
		{
			return Project.Toggles.TryGetValue(key, out bool value) ? value : fallback;
		}

		public static void SetToggle(string key, bool value)
		{
			Project.Toggles[key] = value;
			MarkChanged();
		}

		/// <summary>Something changed (saved a moment later); <paramref name="theme" />: the windows apply the theme again.</summary>
		public static void MarkChanged(bool theme = false)
		{
			Version++;
			if (theme)
			{
				ThemeVersion++;
			}

			Current.ApplyToEngine();
			dirty = true;
			changedAt = Now;
		}

		/// <summary>Every frame of the editor: saves a moment after the last change, reads another editor's changes back.</summary>
		public static void Update()
		{
			if (File == null && ProjectFile == null)
			{
				return;
			}

			double now = Now;
			if (dirty)
			{
				if (now - changedAt >= SaveDelay)
				{
					Save();
				}

				return;
			}

			if (now - checkedAt < ReadBackInterval)
			{
				return;
			}

			checkedAt = now;
			if (Changed(File, fileStamp))
			{
				EditorPreferences read = Read<EditorPreferences>(File, out fileText, out fileStamp);
				if (read != null)
				{
					read.Normalize();
					Current = read;
					Current.ApplyToEngine();
					ThemeVersion++;
					MarkRead();
				}

				if (oneFile && ProjectFile != null)
				{
					ReadProjectBack();
				}
			}

			if (!oneFile && Changed(ProjectFile, projectStamp))
			{
				ReadProjectBack();
			}
		}

		/// <summary>Saves a pending change now (the editor closes, the project changes).</summary>
		public static void Flush()
		{
			if (dirty)
			{
				Save();
			}
		}

		#endregion

		#region PrivateMethods

		private static double Now => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;

		private static void MarkRead()
		{
			Version++;
			Current.ApplyToEngine();
		}

		private static bool Changed(string file, DateTime known)
		{
			if (file == null)
			{
				return false;
			}

			DateTime stamp = Stamp(file);
			return stamp != known && stamp != DateTime.MinValue;
		}

		private static void ReadProjectBack()
		{
			ProjectPreferences read = Read<ProjectPreferences>(ProjectFile, out projectText, out projectStamp);
			if (read != null)
			{
				read.Normalize();
				Project = read;
				MarkRead();
			}
		}

		private static T Read<T>(string file, out string text, out DateTime stamp) where T : class
		{
			text = null;
			stamp = DateTime.MinValue;
			if (file == null || !System.IO.File.Exists(file))
			{
				return null;
			}

			try
			{
				stamp = Stamp(file);
				text = System.IO.File.ReadAllText(file);
				return JsonSerializer.Deserialize<T>(text, Json);
			}
			catch (Exception e) when (e is IOException || e is JsonException || e is UnauthorizedAccessException || e is NotSupportedException)
			{
				System.Console.WriteLine("[Preferences] Cannot read " + file + ": " + e.Message);
				return null;
			}
		}

		private static void Save()
		{
			dirty = false;
			if (oneFile)
			{
				// The run's own file holds both: the project's sections over the ones read with the rest.
				if (File != null)
				{
					JsonObject all = JsonSerializer.SerializeToNode(Current, Json).AsObject();
					if (ProjectFile != null && JsonSerializer.SerializeToNode(Project, Json) is JsonObject project)
					{
						foreach ((string name, JsonNode value) in project)
						{
							all[name] = value?.DeepClone();
						}
					}

					Write(File, all.ToJsonString(Json), ref fileText, ref fileStamp);
				}

				return;
			}

			if (File != null)
			{
				Write(File, JsonSerializer.Serialize(Current, Json), ref fileText, ref fileStamp);
			}

			if (ProjectFile != null)
			{
				Write(ProjectFile, JsonSerializer.Serialize(Project, Json), ref projectText, ref projectStamp);
			}
		}

		private static void Write(string file, string text, ref string written, ref DateTime stamp)
		{
			if (text == written && System.IO.File.Exists(file))
			{
				return;
			}

			try
			{
				UserSettings.PrepareFolder(file);
				System.IO.File.WriteAllText(file, text);
				written = text;
				stamp = Stamp(file);
			}
			catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
			{
				System.Console.WriteLine("[Preferences] Cannot save " + file + ": " + e.Message);
			}
		}

		private static DateTime Stamp(string file)
		{
			try
			{
				return System.IO.File.Exists(file) ? System.IO.File.GetLastWriteTimeUtc(file) : DateTime.MinValue;
			}
			catch (IOException)
			{
				return DateTime.MinValue;
			}
		}

		/// <summary>Sections and lists a hand-edited or older file lacks, values back in range.</summary>
		private void Normalize()
		{
			Theme ??= new ThemePreferences();
			Prefs ??= new Dictionary<string, string>();
			Console ??= new ConsolePreferences();
			ExternalTools ??= new ExternalToolsPreferences();
			Theme.Colors ??= new Dictionary<string, string>();
			Theme.FontSize = Math.Clamp(Theme.FontSize, 10f, 32f);
			Theme.CodeFontSize = Math.Clamp(Theme.CodeFontSize, 8f, 32f);
			Console.Filters ??= new List<ConsoleFilter>();
			Console.HiddenTags ??= new List<string>();
			Console.HiddenFrames ??= new List<string>();
			Console.LinesPerEntry = Math.Clamp(Console.LinesPerEntry, 1, 3);
			Console.MaxEntries = Math.Clamp(Console.MaxEntries, 100, 100000);
			Console.ListFraction = Math.Clamp(Console.ListFraction, 0.1f, 0.9f);
			Console.SourceContextLines = Math.Clamp(Console.SourceContextLines, 0, 10);
			foreach (ConsoleFilter filter in Console.Filters)
			{
				filter.Name ??= "";
				filter.Pattern ??= "";
				filter.Color ??= ConsoleFilter.DefaultColor;
			}

			ExternalTools.CustomPath ??= "";
			ExternalTools.CustomArguments ??= ExternalToolsPreferences.DefaultArguments;
		}

		/// <summary>The engine settings the preferences hold (how much of the call stack log messages record).</summary>
		private void ApplyToEngine()
		{
			Debug.SetStackTraceLogType(LogType.Log, Console.LogStackTrace);
			Debug.SetStackTraceLogType(LogType.Warning, Console.WarningStackTrace);
			Debug.SetStackTraceLogType(LogType.Error, Console.ErrorStackTrace);
		}

		#endregion
	}

	/// <summary>
	///     The preferences that belong to a project (<see cref="EditorPreferences.Project" />): the project's
	///     UserSettings/Preferences.json, never committed (<see cref="UserSettings" />).
	/// </summary>
	internal sealed class ProjectPreferences
	{
		#region PublicFields

		public PlaySessionPreferences PlaySessions = new PlaySessionPreferences();
		public CacheServerPreferences CacheServer = new CacheServerPreferences();

		/// <summary>The toggles of the editor's windows (panels shown, snapping, ...) by name; one not set has the window's default.</summary>
		public Dictionary<string, bool> Toggles = new Dictionary<string, bool>();

		#endregion

		#region PublicMethods

		/// <summary>Sections a hand-edited or older file lacks, values back in range.</summary>
		public void Normalize()
		{
			Toggles ??= new Dictionary<string, bool>();
			PlaySessions ??= new PlaySessionPreferences();
			PlaySessions.KeepDays = Math.Clamp(PlaySessions.KeepDays, PlaySessionPreferences.MinDays, PlaySessionPreferences.MaxDays);
			PlaySessions.MaxTotalMB = PlaySessions.MaxTotalMB <= 0 ? 0 : Math.Clamp(PlaySessions.MaxTotalMB, PlaySessionPreferences.MinTotalMB, PlaySessionPreferences.MaxTotalMBLimit);
			PlaySessions.ServerUrl ??= "";
			PlaySessions.AccessKey ??= "";
			CacheServer ??= new CacheServerPreferences();
			CacheServer.Url ??= "";
			CacheServer.AccessKey ??= "";
			CacheServer.Downloads = CacheServer.Downloads <= 0 ? 8 : Math.Clamp(CacheServer.Downloads, 1, 32);
		}

		#endregion
	}

	/// <summary>The look of every editor window (<see cref="EditorStyle" />).</summary>
	internal sealed class ThemePreferences
	{
		/// <summary>One of <see cref="EditorStyle.Presets" />: the colors the overrides start from.</summary>
		public string Preset = "Dark";

		/// <summary>Size of the editor's text, in pixels.</summary>
		public float FontSize = 17f;

		/// <summary>Size of source code (the console's source view).</summary>
		public float CodeFontSize = 15f;

		/// <summary>Colors changed from the preset's, by name (ImGui's: WindowBg, Button, ...; the editor's: Warning, CodeKeyword, ...) as #RRGGBBAA.</summary>
		public Dictionary<string, string> Colors = new Dictionary<string, string>();
	}

	/// <summary>The Console panel: its toolbar's toggles, list, stack traces, source view and custom filters.</summary>
	internal sealed class ConsolePreferences
	{
		/// <summary>
		///     The editor's own messages (imports, rendering setup, ...: <see cref="ConsoleSource.Editor" />); off hides
		///     its plain messages, its warnings and errors always show. The game's are filtered in the console.
		/// </summary>
		public bool ShowEditorMessages = true;

		public bool ShowLogs = true;
		public bool ShowWarnings = true;
		public bool ShowErrors = true;

		/// <summary>Identical messages (text and stack trace) as one row with a count.</summary>
		public bool Collapse;

		public bool ClearOnPlay = true;
		public bool ClearOnRecompile;

		/// <summary>An error pauses play mode.</summary>
		public bool ErrorPause;

		public bool SearchRegex;
		public bool SearchMatchCase;

		/// <summary>The search looks in stack traces too.</summary>
		public bool SearchStackTraces;

		public bool ShowTimestamps = true;

		/// <summary>The frame (Time.frameCount) a message was logged on, in play mode.</summary>
		public bool ShowFrames;

		/// <summary>The file and line a message came from (its first frame in a source file).</summary>
		public bool ShowSourceColumn = true;

		/// <summary>Lines of a message the list shows per row (1 to 3).</summary>
		public int LinesPerEntry = 1;

		/// <summary>Older messages go beyond this many.</summary>
		public int MaxEntries = 5000;

		/// <summary>Height of the list (the rest is the selected message and its call stack).</summary>
		public float ListFraction = 0.6f;

		public StackTraceLogType LogStackTrace = StackTraceLogType.ScriptOnly;
		public StackTraceLogType WarningStackTrace = StackTraceLogType.ScriptOnly;
		public StackTraceLogType ErrorStackTrace = StackTraceLogType.ScriptOnly;

		/// <summary>Frames of .NET and third-party libraries (exceptions record them) are listed too.</summary>
		public bool ShowLibraryFrames;

		/// <summary>
		///     Frames whose method starts with one of these (Namespace.Type.Method, Namespace.Type.) are folded and never the
		///     frame a message opens: logging wrappers.
		/// </summary>
		public List<string> HiddenFrames = new List<string>();

		/// <summary>The code around a frame's line under it in the call stack (the project's frames and the one a message opens).</summary>
		public bool ShowSourceCode = true;

		/// <summary>Lines of code above and below a frame's line (1: three lines).</summary>
		public int SourceContextLines = 1;

		/// <summary>The toolbar's filters: a toggle each (off hides what it matches), matches marked with its color.</summary>
		public List<ConsoleFilter> Filters = new List<ConsoleFilter>();

		/// <summary>[Tag]s whose messages are hidden (the Tags menu).</summary>
		public List<string> HiddenTags = new List<string>();
	}

	/// <summary>A custom console filter (Console Pro's): what it matches, its color and whether its matches are shown.</summary>
	internal sealed class ConsoleFilter
	{
		public const string DefaultColor = "#4FA3FFFF";

		public string Name = "";
		public string Pattern = "";
		public bool Regex;
		public bool MatchCase;

		/// <summary>Matches in stack traces too (a class or file of the call stack).</summary>
		public bool InStackTrace;

		public string Color = DefaultColor;

		/// <summary>The toolbar toggle: off hides the messages it matches.</summary>
		public bool Shown = true;
	}

	internal enum ScriptEditorKind
	{
		/// <summary>The first installed of Rider, Visual Studio, Visual Studio Code; else the system's.</summary>
		Auto,

		/// <summary>The application the system opens .cs files with (no line).</summary>
		SystemDefault,
		VisualStudioCode,
		Rider,
		VisualStudio,

		/// <summary><see cref="ExternalToolsPreferences.CustomPath" /> with <see cref="ExternalToolsPreferences.CustomArguments" />.</summary>
		Custom
	}

	/// <summary>The application that opens scripts at a line (console stack traces, script assets).</summary>
	internal sealed class ExternalToolsPreferences
	{
		public const string DefaultArguments = "\"$(File)\"";

		public ScriptEditorKind ScriptEditor = ScriptEditorKind.Auto;
		public string CustomPath = "";

		/// <summary>Arguments of the custom editor: $(File), $(Line), $(Column), $(ProjectPath) are replaced.</summary>
		public string CustomArguments = DefaultArguments;
	}

	/// <summary>
	///     Play mode's sessions recorded into the project's Library/PlaySessions (<see cref="PlaySessionRecorder" />): whether
	///     to record them, how long to keep them, the server they go to. The project's own (<see cref="ProjectPreferences" />).
	/// </summary>
	internal sealed class PlaySessionPreferences
	{
		public const int MinDays = 1;
		public const int MaxDays = 365;
		public const int MinTotalMB = 100;
		public const int MaxTotalMBLimit = 100_000;

		/// <summary>Every play session is recorded (frames, messages, input, scenes) by a thread of its own.</summary>
		public bool Record = true;

		/// <summary>Sessions older than this many days are deleted (when a project opens and when a session starts).</summary>
		public int KeepDays = 7;

		/// <summary>The oldest sessions also go while all of them take more than this (MB; 0: no limit).</summary>
		public int MaxTotalMB = 2048;

		/// <summary>
		///     The hitch profiler (<see cref="FrameProfiler" />) runs while a session records, and each frame it reports (its
		///     scopes, first-use work, JIT and GC) goes into the session.
		/// </summary>
		public bool HitchReports = true;

		/// <summary>
		///     Every session that ended is sent to <see cref="ServerUrl" /> (<see cref="PlaySessionServer" />, in the
		///     background), and the ones not sent yet when a project opens.
		/// </summary>
		public bool Upload;

		/// <summary>
		///     The play session server: the play sessions endpoint of a portal project, https://host/api/{project}/play-sessions.
		///     Also what the automation's "sessions --remote" and "session fetch" read, with or without <see cref="Upload" />.
		/// </summary>
		public string ServerUrl = "";

		/// <summary>Sent with every request to it (X-Api-Key). Kept in this file as it is typed.</summary>
		public string AccessKey = "";
	}

	/// <summary>
	///     The library cache server (<see cref="LibraryCacheServer" />): where the Library's import results are shared with
	///     the other editors of a team, and which way they go. The project's own (<see cref="ProjectPreferences" />).
	/// </summary>
	internal sealed class CacheServerPreferences
	{
		/// <summary>Imports ask the server and send it what they make (off: the Library alone, as without a server).</summary>
		public bool Enabled;

		/// <summary>The server's address: the library cache endpoint of a portal project, https://host/api/{project}/library-cache.</summary>
		public string Url = "";

		/// <summary>
		///     Sent with every request (X-Api-Key): a key the server accepts. Kept in this file as it is typed, so the file is
		///     as private as the key.
		/// </summary>
		public string AccessKey = "";

		/// <summary>An import missing from the Library takes the server's result before making it here.</summary>
		public bool Download = true;

		/// <summary>Results made here are sent to the server (in the background; what it has already is not sent).</summary>
		public bool Upload = true;

		/// <summary>How many of an import's results are downloaded at once (its prefetch, before it makes anything).</summary>
		public int Downloads = 8;
	}

	/// <summary>Colors as #RRGGBBAA text (preferences files).</summary>
	internal static class ColorHex
	{
		public static string ToHex(NVector4 color)
		{
			return "#" + Byte(color.X) + Byte(color.Y) + Byte(color.Z) + Byte(color.W);
		}

		public static bool TryParse(string text, out NVector4 color)
		{
			color = default;
			if (string.IsNullOrEmpty(text))
			{
				return false;
			}

			string hex = text.TrimStart('#');
			if ((hex.Length != 6 && hex.Length != 8) || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value))
			{
				return false;
			}

			if (hex.Length == 6)
			{
				value = (value << 8) | 0xFF;
			}

			color = new NVector4((value >> 24 & 0xFF) / 255f, (value >> 16 & 0xFF) / 255f, (value >> 8 & 0xFF) / 255f, (value & 0xFF) / 255f);
			return true;
		}

		public static NVector4 Parse(string text, NVector4 fallback)
		{
			return TryParse(text, out NVector4 color) ? color : fallback;
		}

		private static string Byte(float channel)
		{
			return ((int)MathF.Round(Math.Clamp(channel, 0f, 1f) * 255f)).ToString("X2", CultureInfo.InvariantCulture);
		}
	}
}
