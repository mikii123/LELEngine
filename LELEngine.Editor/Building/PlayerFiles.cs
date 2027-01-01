using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LELEngine.Editor
{
	/// <summary>
	///     The players next to the editor that game builds start from:
	///     <code>
	///     Player/                framework-dependent: the target machine needs the .NET runtime
	///     PlayerSelfContained/   with the .NET runtime, for one platform (runtime identifier)
	///     </code>
	///     `dotnet publish` of the editor writes both (see LELEngine.Editor.csproj). `dotnet build` copies only the
	///     framework-dependent one; the self-contained one is then published from the engine sources the first time a
	///     build asks for it, and again after the player in Player/ changed.
	/// </summary>
	internal static class PlayerFiles
	{
		#region PublicFields

		public const string AssemblyName = "LELEngine.Player";

		public static string FrameworkDependentFolder => Path.Combine(AppContext.BaseDirectory, "Player");

		public static string SelfContainedFolder => Path.Combine(AppContext.BaseDirectory, "PlayerSelfContained");

		/// <summary>
		///     Runtime identifier of the self-contained player (the platform its games run on), null when this editor
		///     cannot build self-contained games (published without a runtime identifier).
		/// </summary>
		public static string SelfContainedRuntime
		{
			get
			{
				if (!selfContainedRuntimeRead)
				{
					selfContainedRuntime = IsPlayer(SelfContainedFolder)
						? RuntimeIdentifierOf(SelfContainedFolder) ?? RuntimeInformation.RuntimeIdentifier
						: SourceProject != null ? RuntimeInformation.RuntimeIdentifier : null;
					selfContainedRuntimeRead = true;
				}

				return selfContainedRuntime;
			}
		}

		#endregion

		#region PrivateFields

		/// <summary>Host libraries of a self-contained app: next to a framework-dependent one they make it start as self-contained.</summary>
		private static readonly string[] HostLibraries =
		{
			"hostfxr.dll", "hostpolicy.dll", "libhostfxr.so", "libhostpolicy.so", "libhostfxr.dylib", "libhostpolicy.dylib"
		};

		private const string NoticesFolder = "Licenses";

		/// <summary>The .NET runtime's list of its third-party code, in the self-contained player (LELEngine.Player.csproj adds it).</summary>
		private const string RuntimeNotices = "DotNet-THIRD-PARTY-NOTICES.txt";

		/// <summary>The license of a library the engine no longer carries: a build that has it is an earlier engine's.</summary>
		private const string FormerLicense = "BRUTAL-LICENSE.txt";

		/// <summary>
		///     Every file earlier engines shipped in Licenses/ for that library, and the math library's license under the name
		///     it had (OpenTK-LICENSE.txt now).
		/// </summary>
		private static readonly string[] FormerNotices =
		{
			"OpenTK-LICENSE.md", "BRUTAL-GLFW-THIRD-PARTY-NOTICES.txt", "BRUTAL-OPENGL-THIRD-PARTY-NOTICES.txt", FormerLicense
		};

		private static readonly object Sync = new object();
		private static string selfContainedRuntime;
		private static bool selfContainedRuntimeRead;

		/// <summary>Records which Player/ the self-contained player was published with (outside its folder: builds copy the folder).</summary>
		private static string StampFile => Path.Combine(AppContext.BaseDirectory, "PlayerSelfContained.stamp");

		/// <summary>The player's project in a development build of the editor (assembly metadata, absent in published editors).</summary>
		private static string SourceProject
		{
			get
			{
				string path = Metadata("LELEngine.PlayerProject");
				return path != null && File.Exists(path) ? path : null;
			}
		}

		#endregion

		#region PublicMethods

		/// <summary>
		///     The folder of the requested player, published first when a development editor has none or an outdated one;
		///     null, with the reason logged, when there is none.
		/// </summary>
		public static string Resolve(bool selfContained, Action<string> log)
		{
			if (!selfContained)
			{
				if (IsPlayer(FrameworkDependentFolder))
				{
					return FrameworkDependentFolder;
				}

				log("Error: the player is missing next to the editor (" + FrameworkDependentFolder + ").");
				return null;
			}

			lock (Sync)
			{
				string source = SourceProject;
				if (IsPlayer(SelfContainedFolder) && (source == null || IsPublishCurrent()))
				{
					return SelfContainedFolder;
				}

				if (source == null)
				{
					log("Error: this editor has no self-contained player. Publish the editor with a runtime identifier " +
						"(dotnet publish LELEngine.Editor -c Release -r <rid>) or turn Self-contained off.");
					return null;
				}

				return Publish(source, log) ? SelfContainedFolder : null;
			}
		}

		/// <summary>
		///     Deletes from <paramref name="output" /> the files an earlier build with the other player left there and
		///     <paramref name="player" /> does not have: a self-contained player's host libraries next to a
		///     framework-dependent player start it as self-contained, which fails, and its runtime is ~70 MB. Those of an
		///     earlier engine's player that this one has no more go too (what its deps file names).
		/// </summary>
		public static void RemoveOtherPlayer(string output, string player, Action<string> log)
		{
			bool selfContained = string.Equals(player, SelfContainedFolder, StringComparison.OrdinalIgnoreCase);
			string other = selfContained ? FrameworkDependentFolder : SelfContainedFolder;
			var keep = new HashSet<string>(RelativeFiles(player), StringComparer.OrdinalIgnoreCase);
			var stale = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			if (IsPlayer(other))
			{
				stale.UnionWith(RelativeFiles(other));
			}

			if (!selfContained)
			{
				stale.UnionWith(HostLibraries);
			}

			if (IsPlayer(output))
			{
				stale.UnionWith(DependencyFiles(output));
			}

			int removed = 0;
			var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (string relative in stale)
			{
				string file = Path.Combine(output, relative);
				if (keep.Contains(relative) || !File.Exists(file))
				{
					continue;
				}

				File.Delete(file);
				removed++;
				for (string folder = Path.GetDirectoryName(relative); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
				{
					folders.Add(folder);
				}
			}

			// Deepest first, so a folder emptied by its subfolders' removal goes too.
			var ordered = new List<string>(folders);
			ordered.Sort((a, b) => b.Length.CompareTo(a.Length));
			foreach (string folder in ordered)
			{
				string path = Path.Combine(output, folder);
				if (Directory.Exists(path) && Directory.GetFileSystemEntries(path).Length == 0)
				{
					Directory.Delete(path);
				}
			}

			if (removed > 0)
			{
				log($"Removed {removed} files of an earlier player.");
			}
		}

		/// <summary>
		///     Deletes from <paramref name="output" /> the player of an earlier build that lies next to the executable (all
		///     builds did until the binaries got their own folder): the files its deps file names, those of the players here,
		///     the player's folders and <paramref name="gameFiles" />. The licenses stay where they are.
		/// </summary>
		public static void RemoveLoosePlayer(string output, IEnumerable<string> gameFiles, Action<string> log)
		{
			if (!IsPlayer(output))
			{
				return;
			}

			var stale = new HashSet<string>(HostLibraries, StringComparer.OrdinalIgnoreCase);
			stale.UnionWith(gameFiles);
			stale.UnionWith(DependencyFiles(output));
			foreach (string player in new[] { FrameworkDependentFolder, SelfContainedFolder })
			{
				if (IsPlayer(player))
				{
					foreach (string file in Directory.GetFiles(player))
					{
						stale.Add(Path.GetFileName(file));
					}
				}
			}

			int removed = 0;
			foreach (string name in stale)
			{
				// An assembly's configuration file goes with it.
				foreach (string file in new[] { Path.Combine(output, name), Path.Combine(output, name + ".config") })
				{
					if (File.Exists(file))
					{
						File.Delete(file);
						removed++;
					}
				}
			}

			foreach (string name in new[] { "Shaders", "BuiltinAssets", RuntimesFolder })
			{
				string folder = Path.Combine(output, name);
				if (Directory.Exists(folder))
				{
					removed += Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length;
					Directory.Delete(folder, true);
				}
			}

			log($"Removed {removed} files of an earlier build from next to the executable.");
		}

		/// <summary>
		///     The files of the engine's Licenses/ a game built from <paramref name="player" /> does not ship, relative to the
		///     player: those no license asks for in a game, and the .NET runtime's when the runtime is not in it.
		/// </summary>
		public static IReadOnlySet<string> UnneededNotices(string player)
		{
			// The folder's table of contents, for who works with the engine.
			var notices = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.Combine(NoticesFolder, "THIRD-PARTY-NOTICES.txt") };
			// GLFW's license (zlib) has to go with its sources only. Its Linux library holds code under the MIT license too (the
			// Wayland protocols), whose notice goes with every copy. A portable player runs on this machine's platform.
			string platform = RuntimeIdentifierOf(player) ?? RuntimeInformation.RuntimeIdentifier;
			if (platform.StartsWith("win", StringComparison.OrdinalIgnoreCase) || platform.StartsWith("osx", StringComparison.OrdinalIgnoreCase))
			{
				notices.Add(Path.Combine(NoticesFolder, "GLFW.txt"));
			}

			string runtimeNotices = Path.Combine(NoticesFolder, RuntimeNotices);
			if (!File.Exists(Path.Combine(player, runtimeNotices)))
			{
				notices.Add(runtimeNotices);
			}

			return notices;
		}

		/// <summary>
		///     Deletes from <paramref name="output" /> the notices an earlier build left there and this one does not ship:
		///     <paramref name="unneeded" /> (<see cref="UnneededNotices" />) and those of a library the engine no longer
		///     carries. A NOTICE.txt without that library's license is the game's own.
		/// </summary>
		public static void RemoveStaleNotices(string output, IEnumerable<string> unneeded, Action<string> log)
		{
			var stale = new List<string>(unneeded);
			if (File.Exists(Path.Combine(output, NoticesFolder, FormerLicense)))
			{
				stale.Add("NOTICE.txt");
			}

			foreach (string name in FormerNotices)
			{
				stale.Add(Path.Combine(NoticesFolder, name));
			}

			int removed = 0;
			foreach (string relative in stale)
			{
				string file = Path.Combine(output, relative);
				if (File.Exists(file))
				{
					File.Delete(file);
					removed++;
				}
			}

			if (removed > 0)
			{
				log($"Removed {removed} notices of an earlier build.");
			}
		}

		/// <summary>The notices a game ships in sight, next to its executable: the engine's Licenses/.</summary>
		public static bool IsNotice(string relative)
		{
			return IsUnder(relative, NoticesFolder);
		}

		/// <summary>
		///     Whether a file of a portable player (`dotnet build`'s Player/) is a native library of another platform than
		///     the one its app host runs on, this machine's.
		/// </summary>
		public static bool IsForOtherPlatform(string relative)
		{
			if (!IsUnder(relative, RuntimesFolder))
			{
				return false;
			}

			string platform = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[1];
			string own = RuntimeInformation.RuntimeIdentifier;
			// "win-x64", or one it falls back to: "win", "unix", "any".
			return !string.Equals(platform, own, StringComparison.OrdinalIgnoreCase) && platform.Contains('-');
		}

		#endregion

		#region PrivateMethods

		private const string RuntimesFolder = "runtimes";

		private static bool IsUnder(string relative, string folder)
		{
			return relative.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>
		///     The assemblies and native libraries the deps file of the player in <paramref name="folder" /> lists, relative to
		///     it: next to the player, but for a portable player's native libraries (runtimes/).
		/// </summary>
		private static IEnumerable<string> DependencyFiles(string folder)
		{
			var names = new List<string>();
			try
			{
				using JsonDocument deps = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, AssemblyName + ".deps.json")));
				foreach (JsonProperty target in deps.RootElement.GetProperty("targets").EnumerateObject())
				{
					foreach (JsonProperty library in target.Value.EnumerateObject())
					{
						foreach (string kind in new[] { "runtime", "native" })
						{
							if (library.Value.TryGetProperty(kind, out JsonElement files))
							{
								foreach (JsonProperty file in files.EnumerateObject())
								{
									names.Add(Path.GetFileName(file.Name));
								}
							}
						}

						if (library.Value.TryGetProperty("runtimeTargets", out JsonElement platforms))
						{
							foreach (JsonProperty file in platforms.EnumerateObject())
							{
								names.Add(file.Name.Replace('/', Path.DirectorySeparatorChar));
							}
						}
					}
				}
			}
			catch (Exception e) when (e is IOException || e is JsonException || e is KeyNotFoundException || e is InvalidOperationException || e is UnauthorizedAccessException)
			{
				// Unreadable: the files of this editor's players go all the same.
			}

			return names;
		}

		private static bool IsPlayer(string folder)
		{
			return File.Exists(Path.Combine(folder, AssemblyName + ".dll"));
		}

		private static IEnumerable<string> RelativeFiles(string folder)
		{
			foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
			{
				yield return Path.GetRelativePath(folder, file);
			}
		}

		/// <summary>The platform a published player is for: the runtime target of its deps file (".NETCoreApp,Version=v10.0/win-x64"), null for a portable one.</summary>
		public static string RuntimeIdentifierOf(string folder)
		{
			try
			{
				using JsonDocument deps = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, AssemblyName + ".deps.json")));
				string name = deps.RootElement.GetProperty("runtimeTarget").GetProperty("name").GetString();
				int slash = name?.IndexOf('/') ?? -1;
				return slash >= 0 ? name.Substring(slash + 1) : null;
			}
			catch (Exception e) when (e is IOException || e is JsonException || e is KeyNotFoundException || e is InvalidOperationException || e is UnauthorizedAccessException)
			{
				return null;
			}
		}

		private static string Metadata(string key)
		{
			foreach (AssemblyMetadataAttribute attribute in typeof(PlayerFiles).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
			{
				if (attribute.Key == key)
				{
					return attribute.Value;
				}
			}

			return null;
		}

		/// <summary>Every file of Player/ (path, size, time): the self-contained player is current while this is what it was published with.</summary>
		private static string FrameworkDependentStamp()
		{
			var lines = new List<string>();
			foreach (string relative in RelativeFiles(FrameworkDependentFolder))
			{
				var info = new FileInfo(Path.Combine(FrameworkDependentFolder, relative));
				lines.Add(relative + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks);
			}

			lines.Sort(StringComparer.Ordinal);
			return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", lines))));
		}

		private static bool IsPublishCurrent()
		{
			try
			{
				return File.Exists(StampFile) && File.ReadAllText(StampFile).Trim() == FrameworkDependentStamp();
			}
			catch (IOException)
			{
				return false;
			}
		}

		/// <summary>Publishes the player project for this machine's platform, self-contained, into PlayerSelfContained/.</summary>
		private static bool Publish(string project, Action<string> log)
		{
			string runtime = RuntimeInformation.RuntimeIdentifier;
			string configuration = Metadata("LELEngine.Configuration") ?? "Release";
			log($"Publishing the self-contained player ({runtime}) from the engine sources (after every change of the player)...");
			var watch = Stopwatch.StartNew();
			var start = new ProcessStartInfo("dotnet",
				$"publish \"{project}\" -c {configuration} -r {runtime} --self-contained true -o \"{SelfContainedFolder}\" -nologo -v q -clp:NoSummary")
			{
				WorkingDirectory = Path.GetDirectoryName(project),
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false,
				CreateNoWindow = true
			};
			start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
			start.Environment["DOTNET_NOLOGO"] = "1";

			// Emptied first: a publish leaves the files of an earlier one, and builds ship every file of the folder.
			if (Directory.Exists(SelfContainedFolder))
			{
				Directory.Delete(SelfContainedFolder, true);
			}

			var output = new List<string>();
			using (var process = new Process { StartInfo = start })
			{
				DataReceivedEventHandler collect = (s, e) =>
				{
					if (!string.IsNullOrWhiteSpace(e.Data))
					{
						lock (output)
						{
							output.Add(e.Data.Trim());
						}
					}
				};
				process.OutputDataReceived += collect;
				process.ErrorDataReceived += collect;
				try
				{
					process.Start();
				}
				catch (Exception e)
				{
					log("Error: cannot start 'dotnet' (is the .NET SDK installed?): " + e.Message);
					return false;
				}

				process.BeginOutputReadLine();
				process.BeginErrorReadLine();
				process.WaitForExit();
				lock (output)
				{
					foreach (string line in output)
					{
						log(line);
					}
				}

				if (process.ExitCode != 0 || !IsPlayer(SelfContainedFolder))
				{
					log($"Error: publishing the self-contained player failed (exit code {process.ExitCode}).");
					return false;
				}
			}

			File.WriteAllText(StampFile, FrameworkDependentStamp());
			selfContainedRuntimeRead = false;
			log($"Published the self-contained player in {watch.Elapsed.TotalSeconds:0.0} s.");
			return true;
		}

		#endregion
	}
}
