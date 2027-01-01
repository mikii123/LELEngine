using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using LELEngine.Rendering;
using LELEngine.Rendering.DistanceField;
using LELEngine.Serialization;
using LELEngine.Mathematics;

namespace LELEngine.Editor
{
	/// <summary>
	///     Bakes the mesh distance fields of a game build: every mesh its scenes draw for the GI, at the shape of each
	///     renderer's scale (every uniform scale is one shape; plus shape 1, for copies made at runtime), with the
	///     renderer's own GPU build. The player
	///     uploads them instead of building them, which takes seconds for big meshes right when a scene appears.
	///     Baking needs the GL context on the calling thread; without it only cached fields are used. Fields are cached
	///     in Library/DistanceFieldCache, valid while the model file, its meta file and the field layout are the same. The
	///     editor's full import (<see cref="Store.BuildModelFields" />) takes a missing field from the library cache server
	///     when it has it (<see cref="LibraryCacheServer" />, kind <see cref="ResultKind" />), and the fields the editor
	///     builds are sent to it.
	/// </summary>
	internal static class DistanceFieldBaker
	{
		#region PublicFields

		/// <summary>The kind of the library cache server's entries that hold a mesh's distance field.</summary>
		public const string ResultKind = "distance-fields";

		/// <summary>What one collection found.</summary>
		public sealed class Result
		{
			/// <summary>Per model asset path, the fields of its meshes by mesh name.</summary>
			public readonly Dictionary<string, List<KeyValuePair<string, BakedDistanceField>>> Models = new Dictionary<string, List<KeyValuePair<string, BakedDistanceField>>>(StringComparer.OrdinalIgnoreCase);

			public int Baked;
			public int Cached;

			/// <summary>Fields neither cached nor bakeable here (no GL context): the player builds them.</summary>
			public int Missing;

			public override string ToString()
			{
				return $"Distance fields: {Baked + Cached} ({Baked} baked, {Cached} from the cache{(Missing > 0 ? $", {Missing} left to the player" : "")}).";
			}
		}

		#endregion

		#region PrivateFields

		private const int Version = 1;

		// Per stamp taken or read in this run: it and the stamps the same contents got with other line ends (Matches).
		private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string[]> Forms = new System.Collections.Concurrent.ConcurrentDictionary<string, string[]>();

		private struct Request
		{
			public string ModelPath;
			public string MeshName;

			/// <summary>The shape of the renderers' scale (<see cref="DistanceFieldAtlas.ShapeKey" />).</summary>
			public Vector3i Shape;
		}

		#endregion

		#region PublicMethods

		/// <summary>
		///     The project's GI can read distance fields (<see cref="GlobalIlluminationSettings.UsesDistanceFields" />), by its
		///     settings file as it is on disk (what a build ships; before the project opened too). Without one, or with one that
		///     cannot be read, by the defaults.
		/// </summary>
		public static bool NeededBy(ProjectInfo project)
		{
			ProjectSettings settings = null;
			try
			{
				// Read without using the settings (ProjectSettings.Load would make them the current ones).
				settings = File.Exists(project.ProjectSettingsFile)
					? Documents.ReadObject(File.ReadAllBytes(project.ProjectSettingsFile), typeof(ProjectSettings), new ProjectSettings()) as ProjectSettings
					: null;
			}
			catch (Exception e)
			{
				Debug.LogWarning("[SDF] Cannot read the project settings (" + e.Message + "): distance fields are made as by the defaults");
			}

			return (settings?.GI ?? new GlobalIlluminationSettings()).UsesDistanceFields;
		}

		/// <summary>
		///     The fields of the meshes the scenes (asset paths) draw, their prefab instances included, and of the prefabs
		///     the game may instantiate, at the scales inside them: those the scenes reference, straight or through
		///     ScriptableObject assets at any depth (a ship's model and wreck named by its data asset), those in Resources
		///     folders (and what their ScriptableObjects reference), and <paramref name="shippedPrefabs" /> (every prefab a
		///     build ships). Baked now when this thread has the GL context, else from the cache.
		/// </summary>
		public static Result Collect(ProjectInfo project, IEnumerable<string> scenes, Action<string> log, IEnumerable<string> shippedPrefabs = null)
		{
			var result = new Result();
			var requests = new Dictionary<string, Request>(StringComparer.OrdinalIgnoreCase);
			var prefabs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var assets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			if (shippedPrefabs != null)
			{
				foreach (string path in shippedPrefabs)
				{
					if (path != null && path.EndsWith(Prefab.Extension, StringComparison.OrdinalIgnoreCase))
					{
						prefabs.Add(path);
					}
				}
			}

			foreach (string scene in scenes)
			{
				try
				{
					CollectRequests(File.ReadAllBytes(AssetDatabase.ToAbsolute(scene)), requests, prefabs, assets);
				}
				catch (Exception e)
				{
					log("Warning: the distance fields of " + scene + " could not be listed (" + e.Message + ").");
				}
			}

			foreach (string path in AssetDatabase.GetAllAssetPaths(Prefab.Extension))
			{
				if (Resources.IsInResources(path))
				{
					prefabs.Add(path);
				}
			}

			foreach (string path in AssetDatabase.GetAllAssetPaths(ScriptableObjectAssets.Extension))
			{
				if (Resources.IsInResources(path))
				{
					assets.Add(path);
				}
			}

			// Prefabs reference prefabs and ScriptableObjects, ScriptableObjects reference both: until nothing new turns up.
			var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var queue = new Queue<string>(prefabs);
			foreach (string asset in assets)
			{
				queue.Enqueue(asset);
			}

			while (queue.Count > 0)
			{
				string path = queue.Dequeue();
				if (!done.Add(path))
				{
					continue;
				}

				try
				{
					var referencedPrefabs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
					var referencedAssets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
					if (path.EndsWith(Prefab.Extension, StringComparison.OrdinalIgnoreCase))
					{
						CollectPrefabRequests(path, requests, referencedPrefabs, referencedAssets);
					}
					else
					{
						CollectAssetReferences(path, referencedPrefabs, referencedAssets);
					}

					foreach (string other in referencedPrefabs)
					{
						queue.Enqueue(other);
					}

					foreach (string other in referencedAssets)
					{
						queue.Enqueue(other);
					}
				}
				catch (Exception e)
				{
					log("Warning: the distance fields of " + path + " could not be listed (" + e.Message + ").");
				}
			}

			DistanceFieldAtlas atlas = null;
			try
			{
				// One stamp per model: its meshes and shapes are requests of their own, and the stamp reads the whole file.
				var stamps = new Dictionary<string, string>(StringComparer.Ordinal);
				foreach (Request request in requests.Values)
				{
					Vector3i key = request.Shape;
					string cacheFile = CacheFile(project, request, key);
					if (!stamps.TryGetValue(request.ModelPath, out string stamp))
					{
						stamp = Stamp(request.ModelPath);
						stamps[request.ModelPath] = stamp;
					}

					BakedDistanceField field = ReadCache(cacheFile, stamp);
					if (field != null)
					{
						result.Cached++;
					}
					else if (GraphicsThread.HasContext)
					{
						Mesh mesh = ModelAssets.LoadMesh(request.ModelPath, request.MeshName);
						if (mesh == null || mesh.TriangleCount == 0)
						{
							continue;
						}

						// The baker reads each field itself and writes its own cache (no copy on the mesh, no store), so a
						// field is built whole when asked for (still in short dispatches: no TDR with a huge mesh).
						atlas ??= new DistanceFieldAtlas(DistanceFieldAtlas.AtlasXY) { KeepsFields = false, BuildsOverFrames = false };
						atlas.Reset();
						MeshDistanceField built = atlas.GetOrBuild(mesh, key);
						if (built == null)
						{
							continue;
						}

						field = new BakedDistanceField { ShapeKey = key, Size = built.Size, Voxels = atlas.Read(built) };
						DistanceFieldFile.Write(cacheFile, stamp, new[] { new KeyValuePair<string, BakedDistanceField>(request.MeshName, field) });
						result.Baked++;
					}
					else
					{
						result.Missing++;
						continue;
					}

					if (!result.Models.TryGetValue(request.ModelPath, out List<KeyValuePair<string, BakedDistanceField>> fields))
					{
						fields = new List<KeyValuePair<string, BakedDistanceField>>();
						result.Models[request.ModelPath] = fields;
					}

					fields.Add(new KeyValuePair<string, BakedDistanceField>(request.MeshName, field));
				}
			}
			finally
			{
				atlas?.Delete();
			}

			return result;
		}

		#endregion

		#region PrivateMethods

		/// <summary>The hierarchy of a document as far as the fields need it: parents, local scales, GI renderers' meshes.</summary>
		private sealed class ScaleTree
		{
			public readonly Dictionary<ulong, ulong> Parents = new Dictionary<ulong, ulong>();
			public readonly Dictionary<ulong, Vector3> LocalScales = new Dictionary<ulong, Vector3>();
			public readonly List<(ulong Owner, string ModelPath, string MeshName)> Renderers = new List<(ulong, string, string)>();

			/// <summary>Prefab files the components reference (prefab fields: what scripts may instantiate).</summary>
			public HashSet<string> Prefabs;

			/// <summary>ScriptableObject assets the components reference (their prefab fields are followed in turn).</summary>
			public HashSet<string> Assets;

			public void AddObject(ulong id, ulong parent)
			{
				Parents[id] = parent;
			}

			/// <summary>A component's generic data: a Transform's scale, a MeshRenderer's mesh, prefab references anywhere.</summary>
			public void AddComponent(ulong owner, SerializedNode data)
			{
				string type = data?.TypeName ?? "";
				if (type.StartsWith("Transform,", StringComparison.Ordinal) && data.Find("m_LocalScale")?.Value is Vector3 scale)
				{
					LocalScales[owner] = scale;
				}
				else if (type.StartsWith("MeshRenderer,", StringComparison.Ordinal) && !(data.Find("ContributesToGI")?.Value is bool gi && !gi)
					&& data.Find("mesh")?.Value is AssetReference mesh && !mesh.IsNull)
				{
					string modelPath = AssetDatabase.GetPath(mesh.Guid) ?? mesh.Path;
					if (modelPath != null && ModelAssets.IsModelFile(modelPath))
					{
						Renderers.Add((owner, modelPath, mesh.Name));
					}
				}

				CollectPrefabReferences(data, 0);
			}

			/// <summary>The objects of a prefab instance (its resolved prefab with the instance's changes) in the document's ids.</summary>
			public void AddInstance(PrefabInstanceRecord record)
			{
				string path = PrefabCache.PathOf(record.Prefab);
				ResolvedPrefab prefab = path != null ? PrefabCache.Get(path) : null;
				if (prefab?.Root == null)
				{
					return;
				}

				Prefabs?.Add(path);
				var removedObjects = new HashSet<ulong>(record.RemovedObjects);
				var removedComponents = new HashSet<ulong>(record.RemovedComponents);
				Dictionary<ulong, List<PropertyModification>> modifications = PrefabResolver.GroupByTarget(record.Modifications);
				var skipped = new HashSet<ulong>();
				foreach (PrefabObject obj in prefab.Objects)
				{
					if (removedObjects.Contains(obj.Id) || (obj.Parent != 0 && skipped.Contains(obj.Parent)))
					{
						skipped.Add(obj.Id);
						continue;
					}

					ulong id = record.Id ^ obj.Id;
					AddObject(id, obj.Parent != 0 ? record.Id ^ obj.Parent : record.Parent);
					foreach (PrefabComponent component in obj.Components)
					{
						if (removedComponents.Contains(component.Id))
						{
							continue;
						}

						SerializedNode data = component.Data;
						if (modifications.TryGetValue(component.Id, out List<PropertyModification> changes))
						{
							data = GenericValues.CloneNode(data);
							foreach (PropertyModification change in changes)
							{
								GenericValues.Apply(data, change);
							}
						}

						AddComponent(id, data);
					}
				}

				foreach (DocumentComponent added in record.AddedComponents)
				{
					AddComponent(record.Id ^ added.GameObject, added.Data);
				}
			}

			public void Request(Dictionary<string, Request> requests)
			{
				foreach ((ulong owner, string modelPath, string meshName) in Renderers)
				{
					Add(requests, modelPath, meshName, WorldScale(owner, Parents, LocalScales, 0));
					Add(requests, modelPath, meshName, Vector3.One);
				}
			}

			private void CollectPrefabReferences(object value, int depth)
			{
				if (Prefabs == null || depth > 16)
				{
					return;
				}

				switch (value)
				{
					case SerializedNode node:
						foreach (SerializedProperty property in node.Properties)
						{
							CollectPrefabReferences(property.Value, depth + 1);
						}

						break;
					case SerializedArray array when array.Bytes == null:
						foreach (object item in array.Items)
						{
							CollectPrefabReferences(item, depth + 1);
						}

						break;
					case SerializedDictionary dictionary:
						foreach (KeyValuePair<object, object> entry in dictionary.Entries)
						{
							CollectPrefabReferences(entry.Value, depth + 1);
						}

						break;
					case AssetReference reference when !reference.IsNull:
						Classify(PrefabCache.PathOf(reference), Prefabs, Assets);
						break;
				}
			}
		}

		/// <summary>A referenced file that can lead to GI meshes: a prefab, or a ScriptableObject asset (its references are followed).</summary>
		private static void Classify(string path, HashSet<string> prefabs, HashSet<string> assets)
		{
			if (path == null)
			{
				return;
			}

			if (path.EndsWith(Prefab.Extension, StringComparison.OrdinalIgnoreCase))
			{
				prefabs?.Add(path);
			}
			else if (path.EndsWith(ScriptableObjectAssets.Extension, StringComparison.OrdinalIgnoreCase))
			{
				assets?.Add(path);
			}
		}

		/// <summary>The prefabs and ScriptableObject assets a ScriptableObject asset references (as generic data: no type is loaded).</summary>
		private static void CollectAssetReferences(string assetPath, HashSet<string> prefabs, HashSet<string> assets)
		{
			string file = AssetDatabase.ToAbsolute(assetPath);
			if (!File.Exists(file))
			{
				return;
			}

			byte[] data = File.ReadAllBytes(file);
			if (!Documents.IsDocument(data))
			{
				return;
			}

			foreach (AssetReference reference in DocumentReferences.Collect(data).Assets)
			{
				Classify(PrefabCache.PathOf(reference), prefabs, assets);
			}
		}

		/// <summary>
		///     The GI meshes of a scene document (its prefab instances' too) and their renderers' world scales (the product
		///     of the local scales up the hierarchy, as <see cref="Transform.lossyScale" /> computes it), plus scale 1 for
		///     each mesh; the prefab files the scene uses go into <paramref name="prefabs" />.
		/// </summary>
		private static void CollectRequests(byte[] data, Dictionary<string, Request> requests, HashSet<string> prefabs, HashSet<string> assets)
		{
			var tree = new ScaleTree { Prefabs = prefabs, Assets = assets };
			foreach (DocumentEntry entry in SceneSerializer.ReadDocument(data).Entries)
			{
				if (entry.Instance != null)
				{
					tree.AddInstance(entry.Instance);
					continue;
				}

				tree.AddObject(entry.Object.Id, entry.Object.Parent);
				foreach (DocumentComponent component in entry.Object.Components)
				{
					tree.AddComponent(entry.Object.Id, component.Data);
				}
			}

			tree.Request(requests);
		}

		/// <summary>The GI meshes of a prefab at the scales inside it (an instance made at runtime keeps the prefab's root scale).</summary>
		private static void CollectPrefabRequests(string prefabPath, Dictionary<string, Request> requests, HashSet<string> prefabs, HashSet<string> assets)
		{
			ResolvedPrefab prefab = PrefabCache.Get(prefabPath);
			if (prefab?.Root == null)
			{
				return;
			}

			var tree = new ScaleTree { Prefabs = prefabs, Assets = assets };
			foreach (PrefabObject obj in prefab.Objects)
			{
				tree.AddObject(obj.Id, obj.Parent);
				foreach (PrefabComponent component in obj.Components)
				{
					tree.AddComponent(obj.Id, component.Data);
				}
			}

			tree.Request(requests);
		}

		private static Vector3 WorldScale(ulong id, Dictionary<ulong, ulong> parents, Dictionary<ulong, Vector3> localScales, int depth)
		{
			Vector3 local = localScales.TryGetValue(id, out Vector3 scale) ? scale : Vector3.One;
			ulong parent = parents.TryGetValue(id, out ulong p) ? p : 0;
			return parent == 0 || depth > 64 || !parents.ContainsKey(parent) ? local : WorldScale(parent, parents, localScales, depth + 1) * local;
		}

		private static void Add(Dictionary<string, Request> requests, string modelPath, string meshName, Vector3 scale)
		{
			if (meshName == null)
			{
				// A reference without a mesh name means the model's first mesh: asked for under its name, the one the
				// player's loader looks for in the model's field file (and the editor's own cache at run time).
				try
				{
					Model model = ModelAssets.Load(modelPath);
					meshName = model.Meshes.Count > 0 ? model.Meshes[0].SubAssetName : null;
				}
				catch (Exception)
				{
					// Unreadable model: no field for it.
				}

				if (meshName == null)
				{
					return;
				}
			}

			// Every uniform scale is one shape: one field per mesh for all of them.
			Vector3i key = DistanceFieldAtlas.ShapeKey(scale);
			requests[$"{modelPath}|{meshName}|{key.X},{key.Y},{key.Z}"] = new Request { ModelPath = modelPath, MeshName = meshName, Shape = key };
		}

		private static string CacheFile(ProjectInfo project, Request request, Vector3i key)
		{
			return CacheFile(project, request.ModelPath, request.MeshName, key);
		}

		private static string CacheFile(ProjectInfo project, string modelPath, string meshName, Vector3i key)
		{
			string guid = AssetDatabase.GetGuid(modelPath) ?? Hash(modelPath);
			return Path.Combine(project.LibraryPath, "DistanceFieldCache", $"{guid}-{Hash(meshName ?? "")}-{key.X}_{key.Y}_{key.Z}{DistanceFieldFile.Extension}");
		}

		/// <summary>
		///     The editor's distance fields at run time (edit and play mode): the renderers' atlases take a mesh's field from
		///     the baker's cache in the project's Library instead of building it, and what they do build goes into it, so a
		///     field is computed once per mesh and shape, not in every editor session, and a game build finds it baked.
		///     Meshes of model files only (a mesh built in code has no file to tell when it changed).
		/// </summary>
		public sealed class Store : IDistanceFieldStore
		{
			private readonly ProjectInfo project;
			private readonly object sync = new object();

			// Per model path: the files' sizes and times the content stamp was taken at (so it is not hashed again), the newest
			// last, a few of them: checkouts that share this Library each have their own files at a path.
			private readonly Dictionary<string, List<(string Files, string[] Forms)>> stamps = new Dictionary<string, List<(string, string[])>>(StringComparer.OrdinalIgnoreCase);
			private const int MaxKnownFiles = 8;

			/// <summary>The last column of the index's lines: an earlier engine's have none and are not read.</summary>
			private const string IndexVersion = "2";

			private bool indexRead;
			private bool indexDirty;

			// The models whose meshes all have their field at the uniform shape (the full import, ModelFieldsCurrent): the
			// model's stamp then and the field files' names.
			private readonly Dictionary<string, (string Stamp, string[] Files)> imported = new Dictionary<string, (string, string[])>(StringComparer.OrdinalIgnoreCase);
			private bool importedRead;
			private bool importedDirty;

			public Store(ProjectInfo project)
			{
				this.project = project;
			}

			private string IndexFile => Path.Combine(project.LibraryPath, "DistanceFieldCache", "stamps.txt");
			private string ImportedFile => Path.Combine(project.LibraryPath, "DistanceFieldCache", "models.txt");

			/// <summary>The shape of every uniform scale: the field every renderer without a stretched scale uses.</summary>
			public static Vector3i UniformShape => DistanceFieldAtlas.ShapeKey(Vector3.One);

			/// <summary>
			///     Every mesh of the model has its field at the uniform shape for the model's current files (a record of the
			///     full import, <see cref="BuildModelFields" />, and the field files there). Any thread; a model that cannot be
			///     read counts as current (its import reports it).
			/// </summary>
			public bool ModelFieldsCurrent(string modelPath)
			{
				string stamp;
				try
				{
					stamp = StampOf(modelPath);
				}
				catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
				{
					return true;
				}

				(string Stamp, string[] Files) record;
				lock (sync)
				{
					ReadImported();
					if (!imported.TryGetValue(modelPath, out record) || !Matches(record.Stamp, stamp))
					{
						return false;
					}
				}

				string folder = Path.Combine(project.LibraryPath, "DistanceFieldCache");
				foreach (string file in record.Files)
				{
					if (!File.Exists(Path.Combine(folder, file)))
					{
						return false;
					}
				}

				return true;
			}

			/// <summary>
			///     The model's full import of distance fields: the field of every mesh at the uniform shape, built on the GPU when
			///     the cache has none for the model's current files (with <paramref name="atlas" />, made on first need: the
			///     caller deletes it). Then recorded for <see cref="ModelFieldsCurrent" /> (<see cref="SaveImported" /> writes the
			///     record). Main thread with the graphics context. Returns the fields built.
			/// </summary>
			public int BuildModelFields(string modelPath, ref DistanceFieldAtlas atlas)
			{
				string stamp = StampOf(modelPath);
				// A model in use gives its meshes; else they are read from its import and dropped after (the GPU never gets them).
				Model model = ModelAssets.IsLoaded(modelPath) ? ModelAssets.Load(modelPath) : new Model(modelPath, ModelAssets.LoadData(modelPath));
				Vector3i key = UniformShape;
				var files = new List<string>();
				int built = 0;
				foreach (Mesh mesh in model.Meshes)
				{
					if (!IsStored(mesh) || mesh.TriangleCount == 0)
					{
						continue;
					}

					string file = CacheFile(project, modelPath, mesh.SubAssetName, key);
					files.Add(Path.GetFileName(file));
					if (ReadCache(file, stamp) != null || FetchField(modelPath, mesh.SubAssetName, key, stamp, file))
					{
						continue;
					}

					// The build's own atlas (one field at a time, built whole, read back here), as a game build bakes them.
					atlas ??= new DistanceFieldAtlas(DistanceFieldAtlas.AtlasXY) { KeepsFields = false, BuildsOverFrames = false };
					atlas.Reset();
					MeshDistanceField field = atlas.GetOrBuild(mesh, key);
					if (field == null)
					{
						files.RemoveAt(files.Count - 1);
						continue;
					}

					var baked = new BakedDistanceField { ShapeKey = key, Size = field.Size, Voxels = atlas.Read(field) };
					DistanceFieldFile.Write(file, stamp, new[] { new KeyValuePair<string, BakedDistanceField>(mesh.SubAssetName, baked) });
					OfferField(modelPath, mesh.SubAssetName, key, stamp, file);
					built++;
				}

				lock (sync)
				{
					ReadImported();
					imported[modelPath] = (stamp, files.ToArray());
					importedDirty = true;
				}

				return built;
			}

			/// <summary>Writes the record of the models' full imports of fields and the models' stamps when they changed (after an import).</summary>
			public void SaveImported()
			{
				bool stampsChanged;
				lock (sync)
				{
					stampsChanged = indexDirty;
				}

				if (stampsChanged)
				{
					WriteIndex();
				}

				var lines = new List<string>();
				lock (sync)
				{
					if (!importedDirty)
					{
						return;
					}

					importedDirty = false;
					foreach (KeyValuePair<string, (string Stamp, string[] Files)> entry in imported)
					{
						lines.Add(string.Join("\t", entry.Key, entry.Value.Stamp, string.Join("|", entry.Value.Files)));
					}
				}

				try
				{
					lines.Sort(StringComparer.Ordinal);
					Directory.CreateDirectory(Path.GetDirectoryName(ImportedFile));
					string temporary = ImportedFile + "." + Environment.ProcessId + ".tmp";
					File.WriteAllLines(temporary, lines);
					File.Move(temporary, ImportedFile, true);
				}
				catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
				{
					// Only a record: without it the next import reads the fields' files to find them current.
					Debug.LogWarning("[SDF] Cannot write " + ImportedFile + ": " + e.Message);
				}
			}

			private void ReadImported()
			{
				if (importedRead)
				{
					return;
				}

				importedRead = true;
				try
				{
					if (!File.Exists(ImportedFile))
					{
						return;
					}

					foreach (string line in File.ReadAllLines(ImportedFile))
					{
						string[] parts = line.Split('\t');
						if (parts.Length == 3)
						{
							imported[parts[0]] = (parts[1], parts[2].Length > 0 ? parts[2].Split('|') : Array.Empty<string>());
						}
					}
				}
				catch (Exception)
				{
					// An unreadable record: the models' fields are looked at again.
					imported.Clear();
				}
			}

			public BakedDistanceField Load(Mesh mesh, Vector3i shapeKey, Vector3i size)
			{
				if (!IsStored(mesh))
				{
					return null;
				}

				string file = CacheFile(project, mesh.AssetPath, mesh.SubAssetName, shapeKey);
				if (!File.Exists(file))
				{
					return null;
				}

				BakedDistanceField field = ReadCache(file, StampOf(mesh.AssetPath));
				return field != null && field.Size == size ? field : null;
			}

			public void Save(Mesh mesh, BakedDistanceField field)
			{
				if (!IsStored(mesh) || field?.Voxels == null)
				{
					return;
				}

				string modelPath = mesh.AssetPath;
				string meshName = mesh.SubAssetName;
				string file = CacheFile(project, modelPath, meshName, field.ShapeKey);
				// Written beside the frames (a file of tens to hundreds of KB, and the model's stamp when it is not known yet).
				System.Threading.Tasks.Task.Run(() =>
				{
					try
					{
						string stamp = StampOf(modelPath);
						DistanceFieldFile.Write(file, stamp, new[] { new KeyValuePair<string, BakedDistanceField>(meshName, field) });
						OfferField(modelPath, meshName, field.ShapeKey, stamp, file);
					}
					catch (Exception e)
					{
						Debug.LogWarning($"[SDF] The distance field of {modelPath}#{meshName} could not be cached ({e.Message}).");
					}
				});
			}

			/// <summary>A mesh's field at the uniform shape that the Library lacks (<see cref="MissingFields" />).</summary>
			public sealed class FieldNeed
			{
				public string ModelPath;
				public string MeshName;
				public Vector3i Shape;
				public string File;
				public string Stamp;
			}

			/// <summary>
			///     The fields <see cref="BuildModelFields" /> would build for the model (its meshes at the uniform shape without a
			///     current field in the Library), for the import's prefetch. Main thread (the model's meshes).
			/// </summary>
			public List<FieldNeed> MissingFields(string modelPath)
			{
				var needs = new List<FieldNeed>();
				string stamp = StampOf(modelPath);
				Model model = ModelAssets.IsLoaded(modelPath) ? ModelAssets.Load(modelPath) : new Model(modelPath, ModelAssets.LoadData(modelPath));
				Vector3i key = UniformShape;
				foreach (Mesh mesh in model.Meshes)
				{
					if (!IsStored(mesh) || mesh.TriangleCount == 0)
					{
						continue;
					}

					string file = CacheFile(project, modelPath, mesh.SubAssetName, key);
					if (ReadCache(file, stamp) == null)
					{
						needs.Add(new FieldNeed { ModelPath = modelPath, MeshName = mesh.SubAssetName, Shape = key, File = file, Stamp = stamp });
					}
				}

				return needs;
			}

			/// <summary>
			///     The library cache server's item for a missing field: its key (it hashes the model, once per version) and the
			///     install that writes the downloaded field with this machine's stamp. Any thread.
			/// </summary>
			public LibraryCacheServer.Item PrefetchItem(FieldNeed need)
			{
				string key = FieldKey(need.Stamp, need.MeshName, need.Shape);
				return new LibraryCacheServer.Item(ResultKind, key, downloaded =>
				{
					List<KeyValuePair<string, BakedDistanceField>> fields = DistanceFieldFile.Read(downloaded, out _);
					if (fields == null || fields.Count != 1 || fields[0].Value?.Voxels == null || fields[0].Value.ShapeKey != need.Shape)
					{
						return false;
					}

					DistanceFieldFile.Write(need.File, need.Stamp, fields);
					return ReadCache(need.File, need.Stamp) != null;
				}, need.ModelPath);
			}

			/// <summary>
			///     The field the library cache server has for this mesh and shape of the model's current contents, written to the
			///     Library's <paramref name="file" /> with this machine's <paramref name="stamp" />; false when it has none.
			///     Thread of the import (it waits for the download).
			/// </summary>
			private bool FetchField(string modelPath, string meshName, Vector3i shape, string stamp, string file)
			{
				LibraryCacheServer server = LibraryCacheServer.Instance;
				if (!server.CanFetch)
				{
					return false;
				}

				string fetchedFile = file + ".fetched";
				try
				{
					if (!server.TryFetch(ResultKind, FieldKey(stamp, meshName, shape), fetchedFile))
					{
						return false;
					}

					// The stored file holds the stamp of the machine that built it.
					List<KeyValuePair<string, BakedDistanceField>> fields = DistanceFieldFile.Read(fetchedFile, out _);
					if (fields == null || fields.Count != 1 || fields[0].Value?.Voxels == null || fields[0].Value.ShapeKey != shape)
					{
						Debug.LogWarning($"[SDF] The library cache server's field of {modelPath}#{meshName} is not one field of its shape; building it here");
						return false;
					}

					DistanceFieldFile.Write(file, stamp, fields);
					return ReadCache(file, stamp) != null;
				}
				catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidDataException || e is EndOfStreamException)
				{
					Debug.LogWarning($"[SDF] The library cache server's field of {modelPath}#{meshName} cannot be used ({e.Message}); building it here");
					return false;
				}
				finally
				{
					try
					{
						File.Delete(fetchedFile);
					}
					catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
					{
						// A leftover beside the field: replaced by the next fetch.
					}
				}
			}

			/// <summary>A field built here goes to the library cache server (in the background). Any thread.</summary>
			private void OfferField(string modelPath, string meshName, Vector3i shape, string stamp, string file)
			{
				LibraryCacheServer server = LibraryCacheServer.Instance;
				if (!server.CanOffer)
				{
					return;
				}

				try
				{
					server.Offer(ResultKind, FieldKey(stamp, meshName, shape), file);
				}
				catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
				{
					// The model changed or went meanwhile: its next field is offered.
				}
			}

			private static bool IsStored(Mesh mesh)
			{
				return mesh != null && mesh.SubAssetName != null && !string.IsNullOrEmpty(mesh.AssetPath) && mesh.MirrorSource == null && ModelAssets.IsModelFile(mesh.AssetPath);
			}

			// The baker's stamp of the model (its content and import settings), hashed again only when a file changed.
			private string StampOf(string modelPath)
			{
				string absolute = AssetDatabase.ToAbsolute(modelPath);
				var model = new FileInfo(absolute);
				var meta = new FileInfo(absolute + AssetDatabase.MetaExtension);
				string files = string.Join("\t", model.Exists ? model.Length : -1, model.Exists ? model.LastWriteTimeUtc.Ticks : 0,
					meta.Exists ? meta.Length : -1, meta.Exists ? meta.LastWriteTimeUtc.Ticks : 0);
				lock (sync)
				{
					ReadIndex();
					if (stamps.TryGetValue(modelPath, out List<(string Files, string[] Forms)> known))
					{
						foreach ((string knownFiles, string[] forms) in known)
						{
							if (knownFiles == files)
							{
								return forms[0];
							}
						}
					}
				}

				string stamp = Stamp(modelPath);
				lock (sync)
				{
					if (!stamps.TryGetValue(modelPath, out List<(string Files, string[] Forms)> known))
					{
						stamps[modelPath] = known = new List<(string, string[])>();
					}

					known.RemoveAll(entry => entry.Files == files);
					known.Add((files, Forms[stamp]));
					if (known.Count > MaxKnownFiles)
					{
						known.RemoveAt(0);
					}

					if (!indexDirty)
					{
						indexDirty = true;
						// One write for the stamps of a burst (a scene's meshes asked for in one frame).
						System.Threading.Tasks.Task.Delay(500).ContinueWith(_ => WriteIndex());
					}
				}

				return stamp;
			}

			private void ReadIndex()
			{
				if (indexRead)
				{
					return;
				}

				indexRead = true;
				try
				{
					if (!File.Exists(IndexFile))
					{
						return;
					}

					foreach (string line in File.ReadAllLines(IndexFile))
					{
						string[] parts = line.Split('\t');
						// The path, the files, the stamp's forms (a line of an earlier engine has one stamp: taken again).
						if (parts.Length == 7 && parts[6] == IndexVersion)
						{
							string[] forms = parts[5].Split(';');
							Forms[forms[0]] = forms;
							if (!stamps.TryGetValue(parts[0], out List<(string Files, string[] Forms)> known))
							{
								stamps[parts[0]] = known = new List<(string, string[])>();
							}

							known.Add((string.Join("\t", parts, 1, 4), forms));
						}
					}
				}
				catch (Exception)
				{
					// An unreadable index: the stamps are taken again.
					stamps.Clear();
				}
			}

			private void WriteIndex()
			{
				try
				{
					var lines = new List<string>();
					lock (sync)
					{
						indexDirty = false;
						foreach (KeyValuePair<string, List<(string Files, string[] Forms)>> entry in stamps.OrderBy(entry => entry.Key, StringComparer.Ordinal))
						{
							foreach ((string files, string[] forms) in entry.Value)
							{
								lines.Add(string.Join("\t", entry.Key, files, string.Join(";", forms), IndexVersion));
							}
						}
					}

					Directory.CreateDirectory(Path.GetDirectoryName(IndexFile));
					string temporary = IndexFile + "." + Environment.ProcessId + ".tmp";
					File.WriteAllLines(temporary, lines);
					File.Move(temporary, IndexFile, true);
				}
				catch (Exception)
				{
					// The index is only a shortcut: without it the stamps are hashed again next time.
				}
			}
		}

		/// <summary>
		///     What a field depends on: the model file's content and its import settings, the field layout and this baker.
		///     Contents, not file times: a fresh checkout (CI) gives every file a new time, which made every cached field
		///     stale. Text (the meta file, a model in a text format) counts with its line ends as LF
		///     (<see cref="FileContents" />): every machine and every checkout has the same stamp, and the library cache
		///     server's fields are keyed by it. The stamps the same contents got with other line ends are kept for
		///     <see cref="Matches" />.
		/// </summary>
		private static string Stamp(string modelPath)
		{
			string absolute = AssetDatabase.ToAbsolute(modelPath);
			string meta = absolute + AssetDatabase.MetaExtension;
			string text = File.Exists(meta) ? File.ReadAllText(meta).Replace("\r\n", "\n") : null;
			string[] metaHashes = text == null ? new[] { "" } : new[] { Hash(text), Hash(text.Replace("\n", "\r\n")) };
			string layout = $"{Version}|{DistanceFieldAtlas.TexelsAlongMaxAxis}|{DistanceFieldAtlas.Padding}|{DistanceFieldAtlas.AtlasXY}|";
			var forms = new List<string>();
			foreach ((long length, string hash) in FileContents.Forms(absolute))
			{
				foreach (string metaHash in metaHashes)
				{
					forms.Add($"{layout}{length}|{hash}|{metaHash}");
				}
			}

			Forms[forms[0]] = forms.ToArray();
			return forms[0];
		}

		/// <summary>A field or a record with the stamp <paramref name="stored" /> is of the contents of <paramref name="stamp" /> (<see cref="Stamp" />), whatever line ends they had.</summary>
		private static bool Matches(string stored, string stamp)
		{
			return stored == stamp || (Forms.TryGetValue(stamp, out string[] forms) && Array.IndexOf(forms, stored) >= 0);
		}

		/// <summary>The library cache server's key of one mesh's field at one shape.</summary>
		private static string FieldKey(string stamp, string meshName, Vector3i shape)
		{
			return LibraryCacheServer.Key($"distance-field|{stamp}|{meshName}|{shape.X},{shape.Y},{shape.Z}");
		}

		private static BakedDistanceField ReadCache(string file, string stamp)
		{
			if (!File.Exists(file))
			{
				return null;
			}

			try
			{
				List<KeyValuePair<string, BakedDistanceField>> fields = DistanceFieldFile.Read(file, out string cachedStamp);
				return fields != null && fields.Count == 1 && Matches(cachedStamp, stamp) ? fields[0].Value : null;
			}
			catch (Exception)
			{
				return null;
			}
		}

		private static string Hash(string text)
		{
			return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
		}

		#endregion
	}
}
