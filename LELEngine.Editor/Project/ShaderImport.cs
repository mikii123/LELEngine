using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LELEngine.Graphics;
using LELEngine.Rendering;
using LELEngine.Serialization;
using LELEngine.Shaders;
using LELEngine.VFX;

namespace LELEngine.Editor
{
	/// <summary>
	///     Shader compilation as a step of the assets' import (the user's ask, 2026-12-01: so the editor compiles nothing
	///     when a scene, a view or play mode first draws; into the Library, this machine's only, never the library cache
	///     server): the programs of every shader variant the project's assets use are compiled into the program binary
	///     cache of the project's Library (<see cref="ProjectInfo.ShaderCachePath" />, a folder per GPU driver), and the
	///     editor loads them from there. What is imported:
	///     <list type="bullet">
	///         <item>every .shader file of the project (its program without keywords);</item>
	///         <item>every material's variant (its shader with the keywords its values enable, read from its file);</item>
	///         <item>the always included shaders (Project Settings > Graphics);</item>
	///         <item>every effect graph (.vfx: the programs generated from it, and the runtime's own kernels);</item>
	///     </list>
	///     a variant with the programs the renderer draws it with, as a build has them: its instanced program (GPU-driven
	///     draws) and those of the passes its render state declares (shadow caster, geometry prepass).
	///     <para>
	///         Errors (the user's ask, the same day: seen without a build): a variant is checked as a build checks it
	///         (<see cref="ShaderValidator" />: glslang, for every kind of GPU) while this device compiles it; what fails
	///         goes to the Console as a sticky error (<see cref="ConsoleOwner" />), the material using it named, until it
	///         imports clean (an edit, a new keyword) or its asset goes. A program that does not build here is reported only
	///         when the build's check passed (the same error twice otherwise).
	///     </para>
	///     <para>
	///         A record per driver (imports.txt in the driver's folder) keeps every unit imported clean with a stamp of what
	///         it was made from: the files read (the .shader and its includes, or the graph), the engine's preamble for this
	///         device's features (and the engine itself for graphs, whose code it generates). A look compares stamps only;
	///         a unit whose stamp changed is made again (its programs whose binaries exist just load). A unit that failed is
	///         looked at again in the next session (its errors shown again), within one only when its stamp changes.
	///     </para>
	/// </summary>
	internal sealed class ShaderImport
	{
		#region PublicFields

		/// <summary>The owner of the shader import's sticky errors in the Console (<see cref="ConsoleEntry.Owner" />).</summary>
		public const string ConsoleOwner = "shaders";

		/// <summary>The editor keeps program binaries (not shadercache=0): a project's in its Library, imported here.</summary>
		public static bool Enabled { get; set; }

		/// <summary>The errors changed (main thread): the Console shows them again (<see cref="Errors" />).</summary>
		public static event Action ErrorsChanged;

		/// <summary>An error of the import as the Console shows it.</summary>
		public sealed class Error
		{
			public string Text;

			/// <summary>The file it is in (absolute), or null.</summary>
			public string File;

			public int Line;
		}

		/// <summary>Units the look found missing or outdated.</summary>
		public int Count => work.Count;

		public bool HasWork => work.Count > 0;

		/// <summary>The last run's line for the import's summary ("" when nothing ran).</summary>
		public string Summary { get; private set; } = "";

		#endregion

		#region PrivateFields

		private const string RecordFileName = "imports.txt";

		// Programs started before any of them is waited for: Vulkan compiles them on worker threads together, OpenGL drivers
		// with parallel compile on theirs.
		private const int BatchPrograms = 48;
		private const int BatchGraphs = 4;

		// Users named in an error, then "N more".
		private const int UsersShown = 3;

		// "Engine/Lit.shader:12: error: ..." (glslang, the #line names of the checked copy).
		private static readonly Regex ErrorLocation = new Regex(@"^(?:ERROR: )?(?<file>[^:\r\n]+\.(?:shader|glsl|comp|vfx)):(?<line>\d+):", RegexOptions.Multiline | RegexOptions.IgnoreCase);

		private static readonly object sync = new object();

		// The errors of this project's units (by unit key): kept until the unit imports clean or goes.
		private static readonly Dictionary<string, List<Error>> errors = new Dictionary<string, List<Error>>(StringComparer.OrdinalIgnoreCase);

		// The units that failed in this session, with what they failed at: not made again until it changes.
		private static readonly Dictionary<string, Record> failed = new Dictionary<string, Record>(StringComparer.OrdinalIgnoreCase);

		private static string projectFolder;

		private readonly ProjectInfo project;
		private readonly HashSet<string> scope;
		private readonly bool force;
		private readonly List<Unit> work = new List<Unit>();
		private readonly Dictionary<string, string> fileStamps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		private Dictionary<string, Record> record = new Dictionary<string, Record>(StringComparer.OrdinalIgnoreCase);
		private string recordFile;
		private string preambleStamp;
		private string engineStamp;
		private bool gpuDriven;

		#endregion

		#region Constructors

		/// <param name="project">The project (its graphics settings name the always included shaders).</param>
		/// <param name="assetPaths">The assets whose units to import (null: every one of the project).</param>
		/// <param name="force">Made again even when current (Reimport): checked and reported again.</param>
		public ShaderImport(ProjectInfo project, IEnumerable<string> assetPaths, bool force)
		{
			this.project = project;
			scope = assetPaths != null ? new HashSet<string>(assetPaths.Select(Normalize), StringComparer.OrdinalIgnoreCase) : null;
			this.force = force && scope != null;
		}

		#endregion

		#region PublicMethods

		/// <summary>
		///     The project's binaries go to its Library from now on (a project opening: main thread, nothing building), not
		///     the editor's own folder; the errors of another project go.
		/// </summary>
		public static void UseProjectCache(ProjectInfo project)
		{
			if (!Enabled || project == null)
			{
				return;
			}

			ProgramBinaryCache.Folder = project.ShaderCachePath;
			if (!string.Equals(projectFolder, project.RootPath, StringComparison.OrdinalIgnoreCase))
			{
				projectFolder = project.RootPath;
				lock (sync)
				{
					errors.Clear();
					failed.Clear();
				}

				ErrorsChanged?.Invoke();
			}
		}

		/// <summary>The import's errors now (any thread).</summary>
		public static List<Error> Errors()
		{
			lock (sync)
			{
				return errors.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).SelectMany(pair => pair.Value).ToList();
			}
		}

		/// <summary>
		///     Lists the units whose binaries are missing or outdated (their stamps; nothing is read but the materials and the
		///     record). Main thread with the graphics device (the driver's folder and the device's features).
		/// </summary>
		public void FindWork()
		{
			work.Clear();
			if (!ProgramBinaryCache.Enabled)
			{
				return;
			}

			ShaderFeatures features = ShaderFeatures.Current;
			gpuDriven = GpuScene.IsSupported;
			preambleStamp = PreambleStamp(features, gpuDriven);
			engineStamp = EngineStamp();
			fileStamps.Clear();
			recordFile = Path.Combine(ProgramBinaryCache.DriverFolder, RecordFileName);
			record = ReadRecord(recordFile);
			Dictionary<string, Unit> units = ListUnits();
			if (scope == null)
			{
				// Units that are gone (a material deleted, or with other keywords now) take their errors with them.
				bool changed = false;
				lock (sync)
				{
					foreach (string key in errors.Keys.Where(key => !units.ContainsKey(key)).ToList())
					{
						errors.Remove(key);
						failed.Remove(key);
						changed = true;
					}
				}

				if (changed)
				{
					ErrorsChanged?.Invoke();
				}
			}

			foreach (Unit unit in units.Values)
			{
				if (scope != null && !scope.Contains(unit.Asset) && !unit.Users.Any(scope.Contains))
				{
					continue;
				}

				if (force || !Current(unit))
				{
					work.Add(unit);
				}
			}
		}

		/// <summary>
		///     Imports what <see cref="FindWork" /> found: this device compiles it (main thread; <paramref name="report" />
		///     names each shader or graph, <paramref name="unitDone" /> counts each unit) while the build's check runs on
		///     worker threads; then the record and the errors. Each yield is a moment the caller may draw a frame.
		/// </summary>
		public IEnumerable<bool> Run(Action<string> report, Action unitDone)
		{
			if (work.Count == 0)
			{
				yield break;
			}

			var watch = Stopwatch.StartNew();
			int savedBefore = ProgramBinaryCache.Saved;
			int loadedBefore = ProgramBinaryCache.Loaded;
			List<Unit> variants = work.FindAll(unit => unit.Graph == null);
			List<Unit> graphs = work.FindAll(unit => unit.Graph != null);
			Task<CheckResult> check = Task.Run(() => Check(variants));
			int programs = 0;

			List<List<Unit>> groups = variants.GroupBy(unit => unit.Shader, StringComparer.OrdinalIgnoreCase).Select(group => group.ToList()).ToList();
			for (int next = 0; next < groups.Count;)
			{
				var batch = new List<Group>();
				ShaderProgram.QuietBuildErrors = true;
				try
				{
					for (int started = 0; next < groups.Count && started < BatchPrograms;)
					{
						report(groups[next][0].Shader);
						Group group = Start(groups[next++]);
						batch.Add(group);
						started += group.Programs.Count;
					}

					foreach (Group group in batch)
					{
						programs += Finish(group);
						group.Units.ForEach(_ => unitDone());
					}
				}
				finally
				{
					ShaderProgram.QuietBuildErrors = false;
				}

				yield return true;
			}

			for (int next = 0; next < graphs.Count;)
			{
				var batch = new List<(Unit Unit, VfxGraph Graph, VfxProgramSet Set)>();
				ShaderProgram.QuietBuildErrors = true;
				try
				{
					for (; next < graphs.Count && batch.Count < BatchGraphs; next++)
					{
						Unit unit = graphs[next];
						report(unit.Graph);
						unit.Files.Add(Path.GetFullPath(AssetDatabase.ToAbsolute(unit.Graph)));
						VfxGraph graph = VfxGraph.Read(unit.Graph);
						batch.Add((unit, graph, VfxRuntime.StartForCache(graph)));
					}

					foreach ((Unit unit, VfxGraph graph, VfxProgramSet set) in batch)
					{
						var messages = new List<string>();
						programs += VfxRuntime.FinishForCache(graph, set, messages);
						foreach (string message in messages)
						{
							unit.DeviceErrors.Add(ToError($"{unit.Graph}: {message.Trim()}", unit, AssetDatabase.ToAbsolute(unit.Graph)));
						}

						unitDone();
					}
				}
				finally
				{
					ShaderProgram.QuietBuildErrors = false;
				}

				yield return true;
			}

			// The build's check: waited for here, the caller's frames going on.
			while (!check.Wait(30))
			{
				yield return true;
			}

			var byVariant = new Dictionary<ShaderVariant, Unit>();
			foreach (Unit unit in variants)
			{
				byVariant.TryAdd(unit.Variant, unit);
			}

			int stages = check.Result.Stages;
			foreach (KeyValuePair<ShaderVariant, string> failure in check.Result.Failures)
			{
				if (byVariant.TryGetValue(failure.Key, out Unit unit))
				{
					unit.CheckErrors.Add(ToError(failure.Value, unit, ShaderFile(unit.Shader)));
				}
			}

			int failedUnits = RecordResults();
			int compiled = ProgramBinaryCache.Saved - savedBefore;
			int loaded = ProgramBinaryCache.Loaded - loadedBefore;
			Summary = $"{variants.Count} shader variants and {graphs.Count} effect graphs compiled ({programs} programs: {compiled} compiled, {loaded} from the Library; "
				+ $"{stages} stage sources checked as a build checks them) in {watch.Elapsed.TotalSeconds:F1} s"
				+ (failedUnits > 0 ? $", {failedUnits} with errors (in the Console)" : "");
		}

		#endregion

		#region PrivateMethods

		private static string Normalize(string assetPath)
		{
			return assetPath?.Replace('\\', '/').TrimStart('/');
		}

		// Every unit of the project: its shaders, its materials' variants, the always included shaders, its graphs.
		private Dictionary<string, Unit> ListUnits()
		{
			var units = new Dictionary<string, Unit>(StringComparer.OrdinalIgnoreCase);
			var keywordProperties = new Dictionary<string, List<ShaderProperty>>(StringComparer.OrdinalIgnoreCase);
			foreach (string shader in AssetDatabase.GetAllAssetPaths(".shader"))
			{
				AddVariant(units, shader, Array.Empty<string>(), null);
			}

			foreach (string material in AssetDatabase.GetAllAssetPaths(Material.Extension))
			{
				if (ReadMaterial(material, keywordProperties, out string shader, out string[] keywords))
				{
					AddVariant(units, shader, keywords, Normalize(material));
				}
			}

			foreach (string shader in AlwaysIncludedShaders())
			{
				AddVariant(units, shader, Array.Empty<string>(), BuildDependencies.AlwaysIncludedReason);
			}

			foreach (string graph in AssetDatabase.GetAllAssetPaths(VfxGraph.Extension))
			{
				string path = Normalize(graph);
				units["graph " + path] = new Unit { Key = "graph " + path, Graph = path, Asset = path };
			}

			return units;
		}

		private static void AddVariant(Dictionary<string, Unit> units, string shader, string[] keywords, string user)
		{
			string key = InternalStorage.ShaderKey(shader);
			if (string.IsNullOrEmpty(key) || !File.Exists(ShaderProgram.ResolveShaderPath(key)))
			{
				return;
			}

			var variant = new ShaderVariant(key, keywords);
			string unitKey = "variant " + variant;
			if (!units.TryGetValue(unitKey, out Unit unit))
			{
				unit = new Unit { Key = unitKey, Shader = key, Keywords = variant.Keywords, Asset = Normalize(key) };
				units.Add(unitKey, unit);
			}

			if (user != null && !unit.Users.Contains(user))
			{
				unit.Users.Add(user);
			}
		}

		/// <summary>A material file's shader and the keywords its values enable, as <see cref="Material" /> picks them (without loading it).</summary>
		private static bool ReadMaterial(string material, Dictionary<string, List<ShaderProperty>> keywordProperties, out string shader, out string[] keywords)
		{
			shader = null;
			keywords = Array.Empty<string>();
			try
			{
				using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(AssetDatabase.ToAbsolute(material)));
				JsonElement root = document.RootElement;
				if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("m_Shader", out JsonElement reference) || reference.ValueKind != JsonValueKind.Object)
				{
					return false;
				}

				string guid = StringOf(reference, "guid");
				string hint = StringOf(reference, "path");
				shader = AssetDatabase.GetPath(guid) ?? (hint != null && AssetDatabase.IsEngineResource(hint) ? hint : AssetDatabase.Resolve(hint, "Shaders")) ?? hint;
				if (shader == null)
				{
					return false;
				}

				string key = InternalStorage.ShaderKey(shader);
				if (!keywordProperties.TryGetValue(key, out List<ShaderProperty> properties))
				{
					string file = ShaderProgram.ResolveShaderPath(key);
					properties = File.Exists(file) ? ShaderProgram.ReadProperties(file).FindAll(property => property.Keywords != null) : new List<ShaderProperty>();
					keywordProperties[key] = properties;
				}

				if (properties.Count == 0)
				{
					return true;
				}

				var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
				if (root.TryGetProperty("m_Properties", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
				{
					foreach (JsonElement property in list.EnumerateArray())
					{
						string name = property.ValueKind == JsonValueKind.Object ? StringOf(property, "name") : null;
						if (name != null)
						{
							values[name] = property;
						}
					}
				}

				var enabled = new List<string>();
				foreach (ShaderProperty property in properties)
				{
					values.TryGetValue(property.Name, out JsonElement value);
					string keyword = property.IsMapKeyword
						? TextureSet(value) ? property.Keywords[0] : null
						: property.KeywordFor(FloatOf(value, property.DefaultValue.X));
					if (keyword != null)
					{
						enabled.Add(keyword);
					}
				}

				keywords = enabled.ToArray();
				return true;
			}
			catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is JsonException)
			{
				return false;
			}
		}

		private static string StringOf(JsonElement element, string name)
		{
			return element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
		}

		// A texture property with a texture (GetTexture != null).
		private static bool TextureSet(JsonElement property)
		{
			return property.ValueKind == JsonValueKind.Object && property.TryGetProperty("value", out JsonElement value) && value.ValueKind == JsonValueKind.Object
			       && (StringOf(value, "guid") != null || StringOf(value, "path") != null);
		}

		// Material.GetFloat: a float, an int, a vector's x; the shader's default for anything else.
		private static float FloatOf(JsonElement property, float fallback)
		{
			if (property.ValueKind != JsonValueKind.Object || !property.TryGetProperty("value", out JsonElement value))
			{
				return fallback;
			}

			string type = StringOf(property, "$type") ?? "";
			if ((type.Contains(".FloatProperty") || type.Contains(".IntProperty")) && value.ValueKind == JsonValueKind.Number)
			{
				return value.GetSingle();
			}

			if (type.Contains(".VectorProperty") && value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0 && value[0].ValueKind == JsonValueKind.Number)
			{
				return value[0].GetSingle();
			}

			return fallback;
		}

		// Project Settings > Graphics > Always Included Shaders, read from the project's file (a project's preimport runs
		// before its settings are the live ones).
		private List<string> AlwaysIncludedShaders()
		{
			var result = new List<string>();
			try
			{
				if (project == null || !File.Exists(project.ProjectSettingsFile))
				{
					return result;
				}

				var settings = Documents.ReadObject(File.ReadAllBytes(project.ProjectSettingsFile), typeof(LELEngine.ProjectSettings), new LELEngine.ProjectSettings()) as LELEngine.ProjectSettings;
				foreach (IncludedAsset shader in settings?.Graphics?.AlwaysIncludedShaders ?? new List<IncludedAsset>())
				{
					string path = shader?.Resolve();
					if (path != null)
					{
						result.Add(path);
					}
				}
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Shaders] The always included shaders could not be read: " + e.Message);
			}

			return result;
		}

		// The unit was imported clean with these inputs, or failed with them in this session (its errors stand).
		private bool Current(Unit unit)
		{
			if (record.TryGetValue(unit.Key, out Record recorded) && recorded.Stamp == StampOf(unit, recorded.Files))
			{
				return true;
			}

			lock (sync)
			{
				return failed.TryGetValue(unit.Key, out Record failedWith) && failedWith.Stamp == StampOf(unit, failedWith.Files);
			}
		}

		private string StampOf(Unit unit, IEnumerable<string> files)
		{
			var text = new StringBuilder(unit.Key).Append('\n').Append(preambleStamp);
			if (unit.Graph != null)
			{
				text.Append('\n').Append(engineStamp);
			}

			foreach (string file in files.OrderBy(file => file, StringComparer.OrdinalIgnoreCase))
			{
				if (!fileStamps.TryGetValue(file, out string stamp))
				{
					var info = new FileInfo(file);
					stamp = info.Exists ? file + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks : file + "|gone";
					fileStamps[file] = stamp;
				}

				text.Append('\n').Append(stamp);
			}

			return Hash(text.ToString());
		}

		// What the engine puts before every stage on this device (its features), the API and whether variants draw GPU-driven.
		private static string PreambleStamp(ShaderFeatures features, bool instanced)
		{
			var text = new StringBuilder(GraphicsDevice.CurrentApi.ToString()).Append('\n').Append(features).Append('\n').Append(instanced ? "gpu-driven" : "one by one");
			foreach (ShaderStage stage in new[] { ShaderStage.Vertex, ShaderStage.Fragment, ShaderStage.Geometry, ShaderStage.Compute })
			{
				text.Append('\n').Append(ShaderProgram.InsertPreamble("#version 450\n", stage, new[] { "LEL_IMPORT" }, features));
			}

			return Hash(text.ToString());
		}

		// The engine's build and its shader library: what a graph's generated programs are made by and include.
		private static string EngineStamp()
		{
			var text = new StringBuilder(typeof(ShaderProgram).Assembly.ManifestModule.ModuleVersionId.ToString());
			string root = AssetDatabase.EngineShadersRoot;
			if (Directory.Exists(root))
			{
				foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).OrderBy(file => file, StringComparer.OrdinalIgnoreCase))
				{
					var info = new FileInfo(file);
					text.Append('\n').Append(file).Append('|').Append(info.Length).Append('|').Append(info.LastWriteTimeUtc.Ticks);
				}
			}

			return Hash(text.ToString());
		}

		private static string Hash(string text)
		{
			return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).Substring(0, 32);
		}

		private static string ShaderFile(string shader)
		{
			try
			{
				return Path.GetFullPath(ShaderProgram.ResolveShaderPath(shader));
			}
			catch (Exception)
			{
				return null;
			}
		}

		// The variants' programs started: the shader's own, each variant's, their passes' and instanced programs.
		private Group Start(List<Unit> units)
		{
			var group = new Group { Units = units };
			try
			{
				group.Base = new ShaderProgram(units[0].Shader, Array.Empty<string>(), false);
			}
			catch (Exception e)
			{
				foreach (Unit unit in units)
				{
					unit.DeviceErrors.Add(ToError($"{unit.Variant}: cannot read the shader ({e.Message})", unit, ShaderFile(unit.Shader)));
				}

				return group;
			}

			group.Base.StartBuild();
			group.Programs.Add((group.Base, units.Find(unit => unit.Keywords.Length == 0) ?? units[0]));
			foreach (Unit unit in units)
			{
				ShaderProgram variant = unit.Keywords.Length == 0 ? group.Base : group.Base.GetVariant(unit.Keywords);
				if (variant != group.Base)
				{
					group.Programs.Add((variant, unit));
				}

				AddPasses(group, variant, unit);
				ShaderProgram instanced = gpuDriven ? variant.StartInstancedVariant() : null;
				if (instanced != null)
				{
					group.Programs.Add((instanced, unit));
					AddPasses(group, instanced, unit);
				}
			}

			return group;
		}

		// The programs of the passes a variant draws itself (ShaderProgram.BuildPassVariants), started.
		private static void AddPasses(Group group, ShaderProgram program, Unit unit)
		{
			foreach (ShaderPass pass in ShaderPasses.Drawn)
			{
				if (ShaderPasses.Declares(program.RenderState, pass))
				{
					ShaderProgram passProgram = program.GetPassVariant(pass);
					if (passProgram != null)
					{
						group.Programs.Add((passProgram, unit));
					}
				}
			}
		}

		// Waits for a group's programs (each saved to the binary cache as it finishes), notes the files they were read from
		// and what did not build; lets go of them. Returns how many programs were built.
		private int Finish(Group group)
		{
			foreach ((ShaderProgram program, Unit unit) in group.Programs)
			{
				program.EnsureBuilt();
				foreach (string file in program.SourceFiles)
				{
					unit.Files.Add(file);
				}

				if (!program.IsLinked)
				{
					unit.DeviceErrors.Add(ToError($"{program.Name} does not build on this GPU ({GraphicsDevice.CurrentApi}):\n{program.BuildLog.Trim()}", unit, ShaderFile(unit.Shader)));
				}
			}

			// Every variant reads the shader's files (includes are expanded whatever the defines).
			if (group.Base != null)
			{
				foreach (Unit unit in group.Units)
				{
					unit.Files.UnionWith(group.Base.SourceFiles);
				}
			}

			group.Base?.Delete();
			return group.Programs.Count;
		}

		/// <summary>The build's check of the variants (worker threads, a shader's variants together: they share most stages).</summary>
		private static CheckResult Check(List<Unit> variants)
		{
			var result = new CheckResult();
			List<List<ShaderVariant>> groups = variants.GroupBy(unit => unit.Shader, StringComparer.OrdinalIgnoreCase).Select(group => group.Select(unit => unit.Variant).ToList()).ToList();
			try
			{
				Parallel.ForEach(groups, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, group =>
				{
					ShaderValidator.Result checkedGroup = ShaderValidator.Validate(group);
					lock (result)
					{
						result.Failures.AddRange(checkedGroup.Failures);
						result.Stages += checkedGroup.Stages;
					}
				});
			}
			catch (AggregateException e)
			{
				// The compiler library did not load: this device's compile still reports what fails here.
				Debug.LogWarning("[Shaders] The build's shader check could not run: " + (e.InnerException ?? e).Message);
			}

			return result;
		}

		// A message as it was found (the Console's text is made when the results are recorded, Shown).
		private static Error ToError(string message, Unit unit, string fallbackFile)
		{
			return new Error { Text = message.TrimEnd(), File = fallbackFile };
		}

		// The Console's error of a message: the materials it breaks named, its file and line where the compiler says.
		private static Error Shown(Error found, IReadOnlyCollection<string> users)
		{
			var text = new StringBuilder("Shader import: ").Append(found.Text);
			if (users.Count > 0)
			{
				text.Append("\nUsed by ").Append(string.Join(", ", users.Take(UsersShown)));
				if (users.Count > UsersShown)
				{
					text.Append(" and ").Append(users.Count - UsersShown).Append(" more");
				}
			}

			var error = new Error { Text = text.ToString(), File = found.File };
			Match location = ErrorLocation.Match(found.Text);
			if (location.Success)
			{
				string file = ShaderFile(location.Groups["file"].Value.Trim().Trim('"'));
				if (file != null && File.Exists(file))
				{
					error.File = file;
					error.Line = int.Parse(location.Groups["line"].Value);
				}
			}

			return error;
		}

		/// <summary>
		///     The errors a unit shows: the build's check's, with the materials of every variant of its shader that fails
		///     (the check reports a message once for all of them); this device's only when the check found nothing in the
		///     shader (the same error otherwise, in the device compiler's words).
		/// </summary>
		private static List<Error> ShownErrors(Unit unit, Dictionary<string, List<Unit>> byShader)
		{
			if (unit.Graph != null)
			{
				return unit.DeviceErrors.Select(error => Shown(error, unit.Users)).ToList();
			}

			List<Unit> shader = byShader[unit.Shader];
			if (unit.CheckErrors.Count > 0)
			{
				var users = new List<string>();
				foreach (Unit failing in shader.Where(other => other.CheckErrors.Count + other.DeviceErrors.Count > 0))
				{
					users.AddRange(failing.Users.Where(user => !users.Contains(user)));
				}

				return unit.CheckErrors.Select(error => Shown(error, users)).ToList();
			}

			return shader.Any(other => other.CheckErrors.Count > 0) ? new List<Error>() : unit.DeviceErrors.Select(error => Shown(error, unit.Users)).ToList();
		}

		// The units' results: the clean ones into the record, the others' errors shown. Returns how many failed.
		private int RecordResults()
		{
			fileStamps.Clear();
			int failedUnits = 0;
			Dictionary<string, List<Unit>> byShader = work.Where(unit => unit.Graph == null).GroupBy(unit => unit.Shader, StringComparer.OrdinalIgnoreCase)
				.ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);
			lock (sync)
			{
				foreach (Unit unit in work)
				{
					bool clean = unit.CheckErrors.Count + unit.DeviceErrors.Count == 0;
					List<Error> found = clean ? null : ShownErrors(unit, byShader);
					var result = new Record { Files = unit.Files.ToArray(), Stamp = StampOf(unit, unit.Files) };
					if (clean)
					{
						record[unit.Key] = result;
						errors.Remove(unit.Key);
						failed.Remove(unit.Key);
					}
					else
					{
						// A unit failing for an error another variant of its shader shows has none of its own in the Console.
						failedUnits++;
						record.Remove(unit.Key);
						if (found.Count > 0)
						{
							errors[unit.Key] = found;
						}
						else
						{
							errors.Remove(unit.Key);
						}

						failed[unit.Key] = result;
					}
				}
			}

			WriteRecord();
			ErrorsChanged?.Invoke();
			return failedUnits;
		}

		private static Dictionary<string, Record> ReadRecord(string file)
		{
			var result = new Dictionary<string, Record>(StringComparer.OrdinalIgnoreCase);
			try
			{
				if (!File.Exists(file))
				{
					return result;
				}

				foreach (string line in File.ReadAllLines(file))
				{
					string[] parts = line.Split('\t');
					if (parts.Length == 3)
					{
						result[parts[0]] = new Record { Stamp = parts[1], Files = parts[2].Split('|', StringSplitOptions.RemoveEmptyEntries) };
					}
				}
			}
			catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
			{
				Debug.LogWarning("[Shaders] Cannot read " + file + ": " + e.Message + " (the shaders are imported again)");
			}

			return result;
		}

		private void WriteRecord()
		{
			try
			{
				var text = new StringBuilder();
				foreach (KeyValuePair<string, Record> entry in record.OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase))
				{
					text.Append(entry.Key).Append('\t').Append(entry.Value.Stamp).Append('\t').Append(string.Join("|", entry.Value.Files)).Append('\n');
				}

				// Written aside and moved in: an editor reading it never sees half a file.
				string temporary = recordFile + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
				File.WriteAllText(temporary, text.ToString());
				File.Move(temporary, recordFile, true);
			}
			catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
			{
				Debug.LogWarning("[Shaders] Cannot write " + recordFile + ": " + e.Message + " (the shaders are looked at again next time)");
			}
		}

		#endregion

		#region Nested Types

		/// <summary>What is imported as one: a shader variant (with its passes' and instanced programs) or an effect graph.</summary>
		private sealed class Unit
		{
			/// <summary>"variant Engine/Lit.shader KEYWORD" or "graph Effects/Smoke.vfx": the record's key.</summary>
			public string Key;

			/// <summary>The asset the unit is of (the .shader, or the graph): a scope names it.</summary>
			public string Asset;

			public string Shader;
			public string[] Keywords = Array.Empty<string>();
			public string Graph;

			/// <summary>The materials using the variant (and the graphics settings), named with its errors.</summary>
			public readonly List<string> Users = new List<string>();

			/// <summary>The files it was made from (full paths).</summary>
			public readonly HashSet<string> Files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			/// <summary>The build's check's errors (glslang, every kind of GPU).</summary>
			public readonly List<Error> CheckErrors = new List<Error>();

			/// <summary>This device's errors (programs that do not build here, a graph that does not compile).</summary>
			public readonly List<Error> DeviceErrors = new List<Error>();

			public ShaderVariant Variant => new ShaderVariant(Shader, Keywords);
		}

		/// <summary>The programs of one shader's variants being built.</summary>
		private sealed class Group
		{
			public List<Unit> Units;
			public ShaderProgram Base;
			public readonly List<(ShaderProgram Program, Unit Unit)> Programs = new List<(ShaderProgram, Unit)>();
		}

		private sealed class Record
		{
			public string Stamp;
			public string[] Files;
		}

		private sealed class CheckResult
		{
			public readonly List<KeyValuePair<ShaderVariant, string>> Failures = new List<KeyValuePair<ShaderVariant, string>>();
			public int Stages;
		}

		#endregion
	}
}
