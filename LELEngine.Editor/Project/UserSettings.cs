using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LELEngine.Editor
{
	/// <summary>
	///     The user's own editor state of a project, in the project's UserSettings folder and never committed (the folder holds
	///     a .gitignore that ignores everything in it, so a project from before needs no line of its own): the docking layout
	///     and the windows open (Layout.ini, Windows.json, the Audio Studio's and the UI Builder's layouts), the hierarchy's
	///     folding and the objects the scene view hides (Hierarchy.json), the scene view's camera (SceneView.json), the scripted
	///     windows open (EditorWindows.txt), and the preferences that belong to a project (Preferences.json: play sessions, the
	///     library cache server, the windows' toggles). What is the same in every project (the theme, the console, the external
	///     tools, the editor scripts' values, the recent projects, the main window's place) stays in the editor's data folder
	///     (%APPDATA%/LELEngine/Editor).
	///     Until 2026-12-21 the editor kept all of it in that folder for every project at once, so one project's windows,
	///     hidden objects and servers showed in the others; a project opened by the user's editor without a UserSettings folder
	///     starts from what those files held for it (<see cref="Seed" />). Automated runs read these files and write none of
	///     them (they name files of their own: layoutfile=, windowsfile=, hierarchyfile=, editorstatefile=, preferencesfile=).
	/// </summary>
	internal static class UserSettings
	{
		#region PublicFields

		public const string FolderName = "UserSettings";

		public const string Layout = "Layout.ini";
		public const string Windows = "Windows.json";
		public const string Hierarchy = "Hierarchy.json";
		public const string Preferences = "Preferences.json";
		public const string SceneView = "SceneView.json";
		public const string EditorWindows = "EditorWindows.txt";
		public const string AudioStudioLayout = "AudioStudioLayout.ini";
		public const string UIBuilderLayout = "UIBuilderLayout.ini";

		#endregion

		#region PrivateFields

		private const string IgnoreFile = ".gitignore";
		private const string IgnoreText = "# The user's own editor state of this project (LELEngine): never committed.\n*\n";

		#endregion

		#region PublicMethods

		/// <summary>The project's UserSettings folder.</summary>
		public static string Folder(string projectRoot)
		{
			return Path.Combine(Path.GetFullPath(projectRoot), FolderName);
		}

		/// <summary>A file of the project's user settings (<see cref="Layout" />, <see cref="Windows" />, ...); nothing is made.</summary>
		public static string PathOf(string projectRoot, string name)
		{
			return Path.Combine(Folder(projectRoot), name);
		}

		/// <summary>
		///     The docking layout of a window of its own (<see cref="AudioStudioLayout" />, <see cref="UIBuilderLayout" />) for
		///     the open project; with none (they open with a project) the editor's data folder's.
		/// </summary>
		public static string WindowLayout(ProjectInfo project, string name)
		{
			return project != null ? PathOf(project.RootPath, name) : Path.Combine(RecentProjects.EditorDataFolder, name);
		}

		/// <summary>
		///     Makes the folder <paramref name="file" /> goes into, before it is written; a project's UserSettings folder gets its
		///     .gitignore with it.
		/// </summary>
		public static void PrepareFolder(string file)
		{
			string folder = Path.GetDirectoryName(Path.GetFullPath(file));
			if (string.IsNullOrEmpty(folder))
			{
				return;
			}

			Directory.CreateDirectory(folder);
			if (string.Equals(Path.GetFileName(folder), FolderName, StringComparison.Ordinal))
			{
				string ignore = Path.Combine(folder, IgnoreFile);
				if (!File.Exists(ignore))
				{
					File.WriteAllText(ignore, IgnoreText);
				}
			}
		}

		/// <summary>
		///     The user's editor opens a project without a UserSettings folder: the folder is made, and its files start from what
		///     the editor's data folder kept for every project before (2026-12-21): the docking layouts and the windows open as
		///     they were, this project's entries of windows.json and hierarchy.json, the scene view's camera and the scripted
		///     windows from the project's Library, the windows' toggles, and the play session and library cache servers unless
		///     their address names another portal project (…/api/{project}/…: they stay off then). The old files stay as they
		///     are. Nothing for automated runs (<paramref name="automated" />), nor for a project that has the folder.
		/// </summary>
		public static void Seed(string projectRoot, bool automated)
		{
			if (automated || projectRoot == null || !Directory.Exists(projectRoot) || Directory.Exists(Folder(projectRoot)))
			{
				return;
			}

			string root = Path.GetFullPath(projectRoot);
			try
			{
				PrepareFolder(PathOf(root, IgnoreFile));
				string shared = RecentProjects.EditorDataFolder;
				string library = Path.Combine(root, "Library");
				Copy(Path.Combine(shared, "layout.ini"), PathOf(root, Layout));
				Copy(Path.Combine(shared, "audio-studio-layout.ini"), PathOf(root, AudioStudioLayout));
				Copy(Path.Combine(shared, "audio-studio-layout.ini.version"), PathOf(root, AudioStudioLayout + ".version"));
				Copy(Path.Combine(shared, "builder-layout.ini"), PathOf(root, UIBuilderLayout));
				Copy(Path.Combine(library, "EditorState.json"), PathOf(root, SceneView));
				Copy(Path.Combine(library, "EditorWindows.txt"), PathOf(root, EditorWindows));
				Convert(Path.Combine(shared, "windows.json"), PathOf(root, Windows), old => SeedWindows(old, root));
				Convert(Path.Combine(shared, "hierarchy.json"), PathOf(root, Hierarchy), old => SeedHierarchy(old, root));
				Convert(Path.Combine(shared, "preferences.json"), PathOf(root, Preferences), old => SeedPreferences(old, ProjectName(root)));
			}
			catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
			{
				Debug.LogWarning("[Editor] Cannot make the project's user settings (" + FolderName + "): " + e.Message);
			}
		}

		/// <summary>
		///     The portal project a server address names (https://host/api/{project}/...), or null when it names none.
		/// </summary>
		public static string PortalProjectOf(string url)
		{
			if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri uri))
			{
				return null;
			}

			string[] segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
			for (int i = 0; i + 1 < segments.Length; i++)
			{
				if (string.Equals(segments[i], "api", StringComparison.OrdinalIgnoreCase))
				{
					return Uri.UnescapeDataString(segments[i + 1]);
				}
			}

			return null;
		}

		/// <summary>Whether a server address names a portal project other than <paramref name="projectName" /> (case, spaces and punctuation aside).</summary>
		public static bool NamesAnotherProject(string url, string projectName)
		{
			string named = PortalProjectOf(url);
			return named != null && Simplified(named) != Simplified(projectName);
		}

		#endregion

		#region PrivateMethods

		private static void Copy(string source, string target)
		{
			if (System.IO.File.Exists(source) && !System.IO.File.Exists(target))
			{
				System.IO.File.Copy(source, target);
			}
		}

		private static void Convert(string source, string target, Func<JsonNode, JsonNode> convert)
		{
			if (!System.IO.File.Exists(source) || System.IO.File.Exists(target))
			{
				return;
			}

			JsonNode made;
			try
			{
				JsonNode old = JsonNode.Parse(System.IO.File.ReadAllText(source));
				made = old == null ? null : convert(old);
			}
			catch (Exception e) when (e is JsonException || e is InvalidOperationException || e is FormatException)
			{
				Debug.LogWarning("[Editor] Cannot read " + source + " for the project's user settings: " + e.Message);
				return;
			}

			if (made != null)
			{
				System.IO.File.WriteAllText(target, made.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
			}
		}

		/// <summary>windows.json kept the windows open for every project and the rest per project folder: the project's own.</summary>
		private static JsonNode SeedWindows(JsonNode old, string root)
		{
			var made = new JsonObject();
			foreach (string name in new[] { "Open", "ProjectSettingsTab", "Maximized" })
			{
				if (old[name] != null)
				{
					made[name] = old[name].DeepClone();
				}
			}

			Pick(old, "VfxGraphs", root, made, "VfxGraph");
			Pick(old, "Animators", root, made, "Animator");
			Pick(old, "AnimationClips", root, made, "AnimationClip");
			Pick(old, "Timelines", root, made, "Timeline");
			Pick(old, "LastScenes", root, made, "LastScene");
			Pick(old, "ReloadScriptsOnPlay", root, made, "ReloadScriptsOnPlay");
			return made;
		}

		private static void Pick(JsonNode old, string map, string root, JsonObject made, string name)
		{
			if (old[map] is JsonObject entries)
			{
				foreach ((string key, JsonNode value) in entries)
				{
					if (value != null && SamePath(key, root))
					{
						made[name] = value.DeepClone();
					}
				}
			}
		}

		/// <summary>hierarchy.json kept every project's scenes ("C:\Project|Scenes/A.scene"): the project's, by scene.</summary>
		private static JsonNode SeedHierarchy(JsonNode old, string root)
		{
			var made = new JsonObject();
			if (old is JsonObject entries)
			{
				foreach ((string key, JsonNode value) in entries)
				{
					int bar = key.IndexOf('|');
					if (value != null && bar > 0 && SamePath(key.Substring(0, bar), root))
					{
						made[key.Substring(bar + 1)] = value.DeepClone();
					}
				}
			}

			return made;
		}

		/// <summary>preferences.json kept the project's sections for every project: the toggles, and the servers meant for it.</summary>
		private static JsonNode SeedPreferences(JsonNode old, string projectName)
		{
			var made = new JsonObject();
			if (old["Toggles"] != null)
			{
				made["Toggles"] = old["Toggles"].DeepClone();
			}

			if (old["PlaySessions"] is JsonObject sessions && !NamesAnotherProject((string)sessions["ServerUrl"], projectName))
			{
				made["PlaySessions"] = sessions.DeepClone();
			}

			if (old["CacheServer"] is JsonObject cache && !NamesAnotherProject((string)cache["Url"], projectName))
			{
				made["CacheServer"] = cache.DeepClone();
			}

			return made;
		}

		private static string ProjectName(string root)
		{
			try
			{
				string file = Path.Combine(root, "ProjectSettings", "Project.json");
				string name = System.IO.File.Exists(file) ? (string)JsonNode.Parse(System.IO.File.ReadAllText(file))?["Name"] : null;
				return string.IsNullOrEmpty(name) ? Path.GetFileName(root) : name;
			}
			catch (Exception e) when (e is IOException || e is JsonException || e is InvalidOperationException)
			{
				return Path.GetFileName(root);
			}
		}

		private static bool SamePath(string a, string b)
		{
			try
			{
				string left = Path.GetFullPath(a).TrimEnd('\\', '/');
				string right = Path.GetFullPath(b).TrimEnd('\\', '/');
				return string.Equals(left, right, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
			}
			catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
			{
				return false;
			}
		}

		private static string Simplified(string name)
		{
			var text = new StringBuilder();
			foreach (char c in name ?? "")
			{
				if (char.IsLetterOrDigit(c))
				{
					text.Append(char.ToLowerInvariant(c));
				}
			}

			return text.ToString();
		}

		#endregion
	}
}
