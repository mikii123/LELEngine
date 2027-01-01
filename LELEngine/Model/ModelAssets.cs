using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using LELEngine.Mathematics;

namespace LELEngine
{
	/// <summary>Turns model files of some formats into <see cref="ModelData" />.</summary>
	public interface IModelImportBackend
	{
		/// <summary>Bumped when the import code changes: cached imports of an older version are imported again.</summary>
		int Version { get; }

		/// <param name="extension">Lower-case file extension with the dot.</param>
		bool CanImport(string extension);

		/// <summary>
		///     Reads the file into nodes, meshes and material descriptions (normals, UV flip and mesh optimization of
		///     <paramref name="settings" /> applied; scale and rotation are applied afterwards for every format).
		/// </summary>
		/// <param name="assetPath">Root-relative path of the model file.</param>
		ModelData Import(string assetPath, ModelImporter settings);
	}

	/// <summary>Creates the .material assets of an import (the editor; players never import).</summary>
	public interface IModelMaterialExtractor
	{
		/// <summary>Sets <see cref="ModelMaterial.AssetPath" /> of the materials of <paramref name="data" />.</summary>
		void Extract(string assetPath, ModelData data);
	}

	/// <summary>
	///     Loads model files. A model file is either imported data (the binary written by <see cref="Write" />, which is
	///     what player builds ship under the model's own name) or a source file that a backend imports: the built-in
	///     .obj reader, and the editor's Assimp importer for the other formats (<see cref="RegisterBackend" />).
	///     Imports are cached in <see cref="CacheFolder" /> (the editor's Library/ModelCache) per asset GUID and
	///     redone when the file, its import settings or the backend changed.
	/// </summary>
	public static class ModelAssets
	{
		#region PublicFields

		/// <summary>
		///     Extension of a mesh asset: a mesh made in the engine (<see cref="SaveMesh" />, e.g. a combined mesh), kept as
		///     imported model data of one node. It needs no importer and has no import settings.
		/// </summary>
		public const string MeshExtension = ".mesh";

		/// <summary>File extensions loaded as models (their meshes are sub-assets).</summary>
		public static readonly string[] Extensions = { ".obj", ".fbx", ".gltf", ".glb", ".dae", ".3ds", ".blend", ".ply", ".stl", MeshExtension };

		/// <summary>Folder of the import cache (null: no cache, every load imports).</summary>
		public static string CacheFolder { get; set; }

		/// <summary>Creates the material assets of imports (null: imported models use the default material).</summary>
		public static IModelMaterialExtractor MaterialExtractor { get; set; }

		/// <summary>
		///     Imports other machines made (the editor's library cache server; null: none): a model without a valid import in
		///     <see cref="CacheFolder" /> takes the one stored for its file's content, settings and importer before importing
		///     it here, and an import made here is offered to it. Under the kind <see cref="ResultKind" />.
		/// </summary>
		public static IImportResultCache ResultCache { get; set; }

		/// <summary>The kind of <see cref="ResultCache" /> entries that hold model imports.</summary>
		public const string ResultKind = "models";

		/// <summary>Raised after a model was imported (not when it came from the cache).</summary>
		public static event Action<string> Imported;

		#endregion

		#region PrivateFields

		// 2 (2026-10-25): vertices carry a second UV set (Vertex.texcoord2).
		// Mesh assets (MeshExtension) are project files in this format, not a cache that an import makes again: a version
		// after 2 has to go on reading the versions mesh assets were written in.
		// 3 adds per-material skin palettes and weights. Keep static .mesh assets byte-compatible with 2.
		private const int FormatVersion = 3;
		private static bool Supported(int version) => version == 2 || version == FormatVersion;
		private static readonly byte[] Magic = Encoding.ASCII.GetBytes("LELMODEL");
		private static readonly object sync = new object();
		private static readonly Dictionary<string, Model> models = new Dictionary<string, Model>(StringComparer.OrdinalIgnoreCase);

		// The loaded mesh assets' files as they were read or written: no import notices one changed outside the editor.
		private static readonly AssetFileStamps meshFileStamps = new AssetFileStamps();
		private static readonly List<IModelImportBackend> backends = new List<IModelImportBackend> { new ObjModelBackend() };

		// Beside a cached import: what it was made from and which files hold that (IsCurrent), at most so many: a few
		// checkouts with one Library.
		private const string KnownFilesExtension = ".stamp";
		private const int MaxKnownFiles = 8;

		// Source files' contents (ContentOf), with the size and time they were hashed at.
		private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Length, long Ticks, string Content)> contentHashes
			= new System.Collections.Concurrent.ConcurrentDictionary<string, (long, long, string)>(StringComparer.OrdinalIgnoreCase);

		#endregion

		#region PublicMethods

		/// <summary>Adds an importer; for a format two backends can read, the one registered last is used.</summary>
		public static void RegisterBackend(IModelImportBackend backend)
		{
			lock (sync)
			{
				backends.Remove(backend);
				backends.Add(backend);
			}
		}

		public static bool IsModelFile(string path)
		{
			string extension = Path.GetExtension(path ?? "");
			return Array.Exists(Extensions, e => string.Equals(e, extension, StringComparison.OrdinalIgnoreCase));
		}

		/// <summary>The file is a mesh asset (<see cref="MeshExtension" />): a mesh made in the engine, without a source file or import settings.</summary>
		public static bool IsMeshFile(string path)
		{
			return path != null && path.EndsWith(MeshExtension, StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>The model of a file (cached after the first load).</summary>
		public static Model Load(string assetPath)
		{
			lock (sync)
			{
				if (models.TryGetValue(assetPath, out Model cached))
				{
					return cached;
				}
			}

			// Not the static batches' meshes: they are the engine's own files, named by what they hold, never changed in place
			// (their times move when a cache uses them).
			if (IsMeshFile(assetPath) && !assetPath.StartsWith(AssetDatabase.StaticBatchPrefix, StringComparison.OrdinalIgnoreCase))
			{
				// Before it is read: a write in between counts as a change.
				meshFileStamps.Note(assetPath);
			}

			long started = FrameProfiler.Timestamp;
			ModelData data = LoadData(assetPath);
			var model = new Model(assetPath, data);
			AttachBakedDistanceFields(model, assetPath);
			lock (sync)
			{
				// The loading thread and the main thread may both have read the file: the first one kept wins (the other
				// copy's meshes replaced it in the cache, so unloads and saves never released or updated the first's).
				if (models.TryGetValue(assetPath, out Model raced))
				{
					return raced;
				}

				models[assetPath] = model;
			}

			// Only with the hitch profiler on (its text is not built otherwise).
			if (started != 0)
			{
				FrameProfiler.EventSince(started, "model load", assetPath, model.Meshes.Count + " meshes");
			}
			return model;
		}

		/// <summary>The distance fields a game build baked for the model's meshes ("model.ext.sdf" next to it), when there are some.</summary>
		private static void AttachBakedDistanceFields(Model model, string assetPath)
		{
			// Under the root also for built-in models: the build writes their fields into its Data folder.
			string file = AssetDatabase.ToRootAbsolute(assetPath) + Rendering.DistanceField.DistanceFieldFile.Extension;
			if (!File.Exists(file))
			{
				return;
			}

			try
			{
				List<KeyValuePair<string, Rendering.DistanceField.BakedDistanceField>> fields = Rendering.DistanceField.DistanceFieldFile.Read(file, out _);
				if (fields == null)
				{
					return;
				}

				foreach (KeyValuePair<string, Rendering.DistanceField.BakedDistanceField> entry in fields)
				{
					Mesh mesh = model.FindMesh(entry.Key);
					if (mesh != null)
					{
						(mesh.BakedDistanceFields ??= new List<Rendering.DistanceField.BakedDistanceField>()).Add(entry.Value);
					}
				}
			}
			catch (Exception e)
			{
				Debug.LogWarning($"[Model] Cannot read the baked distance fields of {assetPath}: {e.Message}");
			}
		}

		/// <summary>
		///     A mesh of a model file by sub-asset name (null: the first mesh). <paramref name="nameOrPath" /> is an asset
		///     path or a file name that is unique in the project.
		/// </summary>
		public static Mesh LoadMesh(string nameOrPath, string meshName = null)
		{
			string assetPath = AssetDatabase.Resolve(nameOrPath, null) ?? nameOrPath;
			Model model = Load(assetPath);
			if (meshName == null)
			{
				return model.Meshes.Count > 0 ? model.Meshes[0] : null;
			}

			Mesh mesh = model.FindMesh(meshName);
			if (mesh == null && IsMeshFile(assetPath) && model.Meshes.Count == 1)
			{
				// A mesh asset is its one mesh, whatever the reference calls it (the file replaced by another mesh asset).
				return model.Meshes[0];
			}

			if (mesh == null)
			{
				Debug.LogWarning($"[Model] {assetPath} has no mesh '{meshName}'");
			}

			return mesh;
		}

		/// <summary>Forgets a loaded model (it was reimported): the next load reads the new import.</summary>
		public static void Unload(string assetPath)
		{
			lock (sync)
			{
				models.Remove(assetPath);
			}

			meshFileStamps.Forget(assetPath);
		}

		public static void Clear()
		{
			lock (sync)
			{
				models.Clear();
			}

			meshFileStamps.Clear();
		}

		/// <summary>
		///     Writes <paramref name="mesh" /> as a mesh asset (<paramref name="assetPath" /> ends with
		///     <see cref="MeshExtension" />; its meta file is made when it has none) and returns the asset's mesh: the object
		///     scenes reference from then on. A mesh asset holds the geometry and its sub-meshes, no materials: those are the
		///     renderer's. Written over an existing mesh asset, the mesh keeps the name references know it by, and the model
		///     loaded from the old file is forgotten (a renderer still holding the old mesh draws it until it is given the
		///     new one). Main thread.
		/// </summary>
		public static Mesh SaveMesh(string assetPath, Mesh mesh)
		{
			if (mesh == null)
			{
				throw new ArgumentNullException(nameof(mesh));
			}

			assetPath = (assetPath ?? "").Replace('\\', '/').TrimStart('/');
			if (!IsMeshFile(assetPath) || Path.GetFileNameWithoutExtension(assetPath).Length == 0)
			{
				throw new ArgumentException("A mesh asset's path ends with " + MeshExtension + " (got '" + assetPath + "')", nameof(assetPath));
			}

			if (assetPath.StartsWith(AssetDatabase.EnginePrefix, StringComparison.OrdinalIgnoreCase))
			{
				throw new ArgumentException("Engine/ holds the engine's own assets: a mesh asset goes elsewhere (got '" + assetPath + "')", nameof(assetPath));
			}

			string file = AssetDatabase.ToRootAbsolute(assetPath);
			// References name the mesh inside its file: the one a file already there has stays.
			WriteMeshFile(file, mesh, FirstMeshName(file) ?? Path.GetFileNameWithoutExtension(assetPath));
			AssetDatabase.EnsureMeta(assetPath);

			Model previous;
			lock (sync)
			{
				models.Remove(assetPath, out previous);
			}

			if (previous != null)
			{
				foreach (Mesh old in previous.Meshes)
				{
					Rendering.GeometryPool.Release(old);
				}
			}

			Model model = Load(assetPath);
			return model.Meshes[0];
		}

		/// <summary>
		///     Forgets the loaded models whose paths start with <paramref name="prefix" /> and gives their geometry back to
		///     the pool (the GL thread): the next load reads their files again. What still holds one of their meshes draws
		///     it until it lets go. The editor does this to the static batches' meshes when play mode ends.
		/// </summary>
		public static void UnloadUnder(string prefix)
		{
			var removed = new List<Model>();
			lock (sync)
			{
				var paths = new List<string>();
				foreach (string path in models.Keys)
				{
					if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
					{
						paths.Add(path);
					}
				}

				foreach (string path in paths)
				{
					if (models.Remove(path, out Model model))
					{
						removed.Add(model);
					}

					meshFileStamps.Forget(path);
				}
			}

			foreach (Model model in removed)
			{
				foreach (Mesh mesh in model.Meshes)
				{
					Rendering.GeometryPool.Release(mesh);
				}
			}
		}

		/// <summary>
		///     Writes a mesh as a mesh file's data (the <see cref="MeshExtension" /> format: one node and one mesh, both
		///     named <paramref name="name" />, no materials) into a stream: the same mesh and name give the same bytes. No
		///     asset is registered or loaded (<see cref="SaveMesh" /> does that for a project's mesh asset); the static
		///     batcher keeps its batches' meshes with this. Any thread.
		/// </summary>
		public static void WriteMesh(Stream stream, Mesh mesh, string name)
		{
			Write(stream, MeshData(mesh, name, name), null);
		}

		// A mesh file (one node named as the file, one mesh named meshName, no materials) at a path, whole or not at all.
		private static void WriteMeshFile(string file, Mesh mesh, string meshName)
		{
			ModelData data = MeshData(mesh, Path.GetFileNameWithoutExtension(file), meshName);

			// Whole or not at all: written beside it (a dot file is no asset) and put in its place.
			string folder = Path.GetDirectoryName(file);
			Directory.CreateDirectory(folder);
			string temporary = Path.Combine(folder, "." + Path.GetFileName(file) + ".writing");
			try
			{
				using (FileStream stream = File.Create(temporary))
				{
					Write(stream, data, null);
				}

				File.Move(temporary, file, true);
			}
			finally
			{
				if (File.Exists(temporary))
				{
					File.Delete(temporary);
				}
			}
		}

		// A mesh as the data of a mesh file: one node, one mesh (named meshName, else as the node), no materials.
		private static ModelData MeshData(Mesh mesh, string nodeName, string meshName)
		{
			if (mesh == null)
			{
				throw new ArgumentNullException(nameof(mesh));
			}

			var subMeshes = new SubMesh[mesh.SubMeshCount];
			var materials = new int[subMeshes.Length];
			for (int i = 0; i < subMeshes.Length; i++)
			{
				subMeshes[i] = mesh.SubMeshes[i];
				materials[i] = -1;
			}

			var data = new ModelData();
			data.Nodes.Add(new ModelNode { Name = nodeName, Mesh = 0 });
			data.Meshes.Add(new ModelMeshData
			{
				Name = string.IsNullOrEmpty(meshName) ? nodeName : meshName,
				Vertices = mesh.Vertices,
				Indices = mesh.Indices,
				SubMeshes = subMeshes,
				Materials = materials
			});
			return data;
		}

		/// <summary>
		///     The loaded mesh assets whose files changed since they were read or written (a checkout, another program), each
		///     reported once. Their meshes are the old files': the caller unloads them and loads what uses them again.
		/// </summary>
		public static List<string> TakeChangedMeshFiles()
		{
			List<string> loaded;
			lock (sync)
			{
				loaded = new List<string>();
				foreach (string path in models.Keys)
				{
					if (IsMeshFile(path))
					{
						loaded.Add(path);
					}
				}
			}

			return meshFileStamps.TakeChanged(loaded);
		}

		/// <summary>
		///     A file or folder moved: the loaded models and their meshes keep their identity under the new path, and the
		///     models whose material assets moved use them where they are.
		/// </summary>
		internal static void AssetMoved(string fromPath, string toPath)
		{
			lock (sync)
			{
				AssetDatabase.RekeyMoved(models, fromPath, toPath, (model, path) =>
				{
					model.AssetPath = path;
					foreach (Mesh mesh in model.Meshes)
					{
						if (mesh != null && AssetDatabase.MovedPath(mesh.AssetPath, fromPath, toPath) is string meshPath)
						{
							mesh.AssetPath = meshPath;
						}
					}
				});
				meshFileStamps.Moved(fromPath, toPath);

				foreach (Model model in models.Values)
				{
					foreach (ModelMaterial material in model.Data.Materials)
					{
						if (AssetDatabase.MovedPath(material.AssetPath, fromPath, toPath) is string materialPath)
						{
							material.AssetPath = materialPath;
						}
					}
				}
			}
		}

		/// <summary>
		///     Imports every model of the project whose cached import is missing or outdated (new file, changed file,
		///     settings or importer), materials included: the editor runs it when a project opens and after files change,
		///     so a model copied in from outside (Explorer, a script, the command line) is complete before anything uses
		///     it. Needs the import cache (<see cref="CacheFolder" />). With <paramref name="verifyMaterials" /> (a project
		///     opening) an import whose extracted material files are gone counts as outdated too (it reads the cached
		///     imports). Returns the paths imported.
		/// </summary>
		public static List<string> ImportOutdated(bool verifyMaterials = false)
		{
			var imported = new List<string>();
			if (CacheFolder == null)
			{
				return imported;
			}

			// The progress bar's task begins with the first model that needs an import (a check alone shows nothing).
			Progress.Scope progress = null;
			List<string> paths = AssetDatabase.GetAllAssetPaths(Extensions);
			try
			{
				for (int i = 0; i < paths.Count; i++)
				{
					string assetPath = paths[i];
					try
					{
						if (NeedsImport(assetPath, verifyMaterials))
						{
							progress ??= Progress.Begin("Importing models");
							progress.Report(i, paths.Count, assetPath);
							// A fresh import: the cached one may match the file and still miss its material files.
							LoadData(assetPath, true);
							imported.Add(assetPath);
						}
					}
					catch (Exception e)
					{
						Debug.LogWarning($"[Model] Cannot import {assetPath}: {e.Message}");
					}
				}
			}
			finally
			{
				progress?.Dispose();
			}

			return imported;
		}

		/// <summary>
		///     The source models whose cached import is missing or outdated, as <see cref="ImportOutdated" /> finds them, of
		///     <paramref name="assetPaths" /> (null: every model of the project); nothing is imported. One thread at a time,
		///     while nothing imports (an import's identity is taken from its settings object, changed meanwhile).
		/// </summary>
		public static List<string> FindOutdated(bool verifyMaterials, IEnumerable<string> assetPaths = null)
		{
			var outdated = new List<string>();
			if (CacheFolder == null)
			{
				return outdated;
			}

			foreach (string assetPath in assetPaths ?? AssetDatabase.GetAllAssetPaths(Extensions))
			{
				try
				{
					if (IsModelFile(assetPath) && NeedsImport(assetPath, verifyMaterials))
					{
						outdated.Add(assetPath);
					}
				}
				catch (Exception e)
				{
					Debug.LogWarning($"[Model] Cannot check the import of {assetPath}: {e.Message}");
				}
			}

			return outdated;
		}

		/// <summary>The model is loaded (its meshes may be in use).</summary>
		public static bool IsLoaded(string assetPath)
		{
			lock (sync)
			{
				return models.ContainsKey(assetPath);
			}
		}

		/// <summary>The imported data of a model file, importing it when there is no valid cached import.</summary>
		public static ModelData LoadData(string assetPath)
		{
			return LoadData(assetPath, false);
		}

		/// <summary>The imported data of a model file; <paramref name="reimport" /> imports it even when the cached import is valid.</summary>
		public static ModelData LoadData(string assetPath, bool reimport)
		{
			return LoadData(assetPath, reimport, true);
		}

		/// <summary>
		///     The imported data of a model file; <paramref name="reimport" /> imports it even when the cached import is valid;
		///     <paramref name="useResultCache" />: a missing or skipped import is first looked for in <see cref="ResultCache" />
		///     (off for a forced Reimport, which wants the import made here).
		/// </summary>
		public static ModelData LoadData(string assetPath, bool reimport, bool useResultCache)
		{
			string file = AssetDatabase.ToAbsolute(assetPath);
			if (IsImportedFile(file))
			{
				using (FileStream stream = File.OpenRead(file))
				{
					return Read(stream, out _);
				}
			}

			IModelImportBackend backend = FindBackend(assetPath);
			if (backend == null)
			{
				throw new InvalidOperationException(IsMeshFile(assetPath)
					? assetPath + " is not a mesh asset the engine wrote (missing, cut short or another file under that name)."
					: assetPath + " is a source model file that only the editor imports (builds contain the imported data).");
			}

			ModelImporter settings = AssetDatabase.GetImporter<ModelImporter>(assetPath);
			string stamp = Stamp(file, settings, backend);
			string cacheFile = CacheFile(assetPath);
			if (cacheFile != null && File.Exists(cacheFile) && !reimport)
			{
				try
				{
					using (FileStream stream = File.OpenRead(cacheFile))
					{
						ModelData cached = Read(stream, out string cachedStamp);
						if (IsCurrent(cacheFile, cachedStamp, file, stamp))
						{
							return cached;
						}
					}
				}
				catch (Exception e)
				{
					Debug.LogWarning($"[Model] Cannot read the cached import of {assetPath} ({e.Message}); importing again");
				}
			}

			// The import another machine made of the same file, settings and importer, when the shared store has it.
			IImportResultCache results = useResultCache && cacheFile != null ? ResultCache : null;
			string resultKey = null;
			if (results != null && (results.CanFetch || results.CanOffer))
			{
				try
				{
					resultKey = ResultKey(assetPath, file, settings, backend);
					ModelData fetched = results.CanFetch ? FetchResult(results, assetPath, resultKey, settings, stamp, cacheFile) : null;
					if (fetched != null)
					{
						return fetched;
					}
				}
				catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
				{
					Debug.LogWarning($"[Model] Cannot look for the import of {assetPath} in the library cache server: {e.Message}");
				}
			}

			var watch = System.Diagnostics.Stopwatch.StartNew();
			ModelData data = backend.Import(assetPath, settings);
			ApplySettings(data, settings);
			if (settings.importMaterials && MaterialExtractor != null && !AssetDatabase.IsEngineResource(assetPath))
			{
				MaterialExtractor.Extract(assetPath, data);
			}

			int triangles = 0;
			foreach (ModelMeshData mesh in data.Meshes)
			{
				triangles += mesh.Indices.Length / 3;
			}

			if (cacheFile != null)
			{
				string unit = Math.Abs(data.UnitScale - 1f) > 1e-6f ? $", file unit {data.UnitScale:0.####} m" : "";
				Debug.Log($"[Model] Imported {assetPath}: {data.Nodes.Count} nodes, {data.Meshes.Count} meshes, {triangles} triangles, {data.Materials.Count} materials{unit} ({watch.ElapsedMilliseconds} ms)");
				try
				{
					Directory.CreateDirectory(Path.GetDirectoryName(cacheFile));
					using (FileStream stream = File.Create(cacheFile))
					{
						Write(stream, data, stamp);
					}

					WriteKnownFiles(cacheFile, stamp, file);
					if (resultKey != null && results.CanOffer)
					{
						results.Offer(ResultKind, resultKey, cacheFile);
					}
				}
				catch (Exception e)
				{
					Debug.LogWarning($"[Model] Cannot cache the import of {assetPath}: {e.Message}");
				}
			}

			Imported?.Invoke(assetPath);
			return data;
		}

		/// <summary>The file holds imported data (it starts with the format's magic bytes).</summary>
		public static bool IsImportedFile(string file)
		{
			try
			{
				using (FileStream stream = File.OpenRead(file))
				{
					var header = new byte[Magic.Length];
					return stream.Read(header, 0, header.Length) == header.Length && header.AsSpan().SequenceEqual(Magic);
				}
			}
			catch (IOException)
			{
				return false;
			}
		}

		/// <summary>Writes imported data (the cache format, also what builds ship): geometry, skin, hierarchy and materials.</summary>
		public static void Write(Stream stream, ModelData data, string stamp)
		{
			using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
			{
				writer.Write(Magic);
				bool skinned = data.Meshes.Exists(m => m.Skins.Length > 0);
				writer.Write(skinned ? FormatVersion : 2);
				writer.Write(stamp ?? "");
				writer.Write(data.Nodes.Count);
				foreach (ModelNode node in data.Nodes)
				{
					writer.Write(node.Name ?? "");
					writer.Write(node.Parent);
					WriteVector(writer, node.LocalPosition);
					writer.Write(node.LocalRotation.X);
					writer.Write(node.LocalRotation.Y);
					writer.Write(node.LocalRotation.Z);
					writer.Write(node.LocalRotation.W);
					WriteVector(writer, node.LocalScale);
					writer.Write(node.Mesh);
				}

				writer.Write(data.Materials.Count);
				foreach (ModelMaterial material in data.Materials)
				{
					writer.Write(material.Name ?? "");
					writer.Write(material.AssetPath ?? "");
				}

				writer.Write(data.Meshes.Count);
				foreach (ModelMeshData mesh in data.Meshes)
				{
					writer.Write(mesh.Name ?? "");
					writer.Write(mesh.Vertices.Length);
					writer.Write(MemoryMarshal.AsBytes(mesh.Vertices.AsSpan()));
					writer.Write(mesh.Indices.Length);
					writer.Write(MemoryMarshal.AsBytes(mesh.Indices.AsSpan()));
					writer.Write(mesh.SubMeshes.Length);
					for (int i = 0; i < mesh.SubMeshes.Length; i++)
					{
						writer.Write(mesh.SubMeshes[i].FirstIndex);
						writer.Write(mesh.SubMeshes[i].IndexCount);
						writer.Write(i < mesh.Materials.Length ? mesh.Materials[i] : -1);
					}

					if (skinned)
					{
						if (mesh.Skins.Length != 0 && mesh.Skins.Length != mesh.SubMeshes.Length)
						{
							throw new InvalidDataException("A skin needs one palette per sub-mesh.");
						}

						writer.Write(mesh.Skins.Length);
						foreach (ModelSkin skin in mesh.Skins)
						{
							if (skin.Bones.Length != skin.InverseBind.Length)
							{
								throw new InvalidDataException("A skin needs one inverse bind matrix per bone.");
							}

							writer.Write(skin.FirstVertex);
							writer.Write(skin.VertexCount);
							writer.Write(skin.Bones.Length);
							foreach (string name in skin.Bones)
							{
								writer.Write(name);
							}

							writer.Write(MemoryMarshal.AsBytes(skin.InverseBind.AsSpan()));
							writer.Write(skin.Weights.Length);
							writer.Write(MemoryMarshal.AsBytes(skin.Weights.AsSpan()));
						}
					}
				}
			}
		}

		public static ModelData Read(Stream stream, out string stamp)
		{
			using (var reader = new BinaryReader(stream, Encoding.UTF8, true))
			{
				byte[] magic = reader.ReadBytes(Magic.Length);
				if (!magic.AsSpan().SequenceEqual(Magic))
				{
					throw new InvalidDataException("Not an imported model");
				}

				int version = reader.ReadInt32();
				if (!Supported(version))
				{
					throw new InvalidDataException("Imported model format " + version + " (expected " + FormatVersion + ")");
				}

				stamp = reader.ReadString();
				var data = new ModelData();
				int nodeCount = reader.ReadInt32();
				for (int i = 0; i < nodeCount; i++)
				{
					data.Nodes.Add(new ModelNode
					{
						Name = reader.ReadString(),
						Parent = reader.ReadInt32(),
						LocalPosition = ReadVector(reader),
						LocalRotation = new Quaternion(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
						LocalScale = ReadVector(reader),
						Mesh = reader.ReadInt32()
					});
				}

				int materialCount = reader.ReadInt32();
				for (int i = 0; i < materialCount; i++)
				{
					string name = reader.ReadString();
					string assetPath = reader.ReadString();
					data.Materials.Add(new ModelMaterial { Name = name, AssetPath = assetPath.Length > 0 ? assetPath : null });
				}

				int meshCount = reader.ReadInt32();
				for (int i = 0; i < meshCount; i++)
				{
					var mesh = new ModelMeshData { Name = reader.ReadString() };
					mesh.Vertices = new Vertex[reader.ReadInt32()];
					reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(mesh.Vertices.AsSpan()));
					mesh.Indices = new uint[reader.ReadInt32()];
					reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(mesh.Indices.AsSpan()));
					int subMeshCount = reader.ReadInt32();
					mesh.SubMeshes = new SubMesh[subMeshCount];
					mesh.Materials = new int[subMeshCount];
					for (int s = 0; s < subMeshCount; s++)
					{
						mesh.SubMeshes[s] = new SubMesh(reader.ReadInt32(), reader.ReadInt32());
						mesh.Materials[s] = reader.ReadInt32();
					}

					if (version >= 3)
					{
						int count = reader.ReadInt32();
						if (count != 0 && count != subMeshCount)
						{
							throw new InvalidDataException("A skin needs one palette per sub-mesh.");
						}

						mesh.Skins = new ModelSkin[count];
						for (int s = 0; s < count; s++)
						{
							var skin = new ModelSkin { FirstVertex = reader.ReadInt32(), VertexCount = reader.ReadInt32() };
							skin.Bones = new string[reader.ReadInt32()];
							for (int b = 0; b < skin.Bones.Length; b++)
							{
								skin.Bones[b] = reader.ReadString();
							}

							skin.InverseBind = new Matrix4[skin.Bones.Length];
							reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(skin.InverseBind.AsSpan()));
							skin.Weights = new SkinWeight[reader.ReadInt32()];
							reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(skin.Weights.AsSpan()));
							mesh.Skins[s] = skin;
						}
					}

					data.Meshes.Add(mesh);
				}

				return data;
			}
		}

		#endregion

		#region PrivateMethods

		/// <summary>The name of the first mesh of an imported file, read from its start (the geometry is not); null when the file is none.</summary>
		private static string FirstMeshName(string file)
		{
			if (!File.Exists(file))
			{
				return null;
			}

			try
			{
				using (var reader = new BinaryReader(File.OpenRead(file), Encoding.UTF8))
				{
					byte[] magic = reader.ReadBytes(Magic.Length);
					if (!magic.AsSpan().SequenceEqual(Magic) || !Supported(reader.ReadInt32()))
					{
						return null;
					}

					reader.ReadString();
					int nodes = reader.ReadInt32();
					for (int i = 0; i < nodes; i++)
					{
						reader.ReadString();
						// Parent, position, rotation, scale, mesh.
						reader.BaseStream.Seek(4 + 12 + 16 + 12 + 4, SeekOrigin.Current);
					}

					int materials = reader.ReadInt32();
					for (int i = 0; i < materials; i++)
					{
						reader.ReadString();
						reader.ReadString();
					}

					string name = reader.ReadInt32() > 0 ? reader.ReadString() : null;
					return string.IsNullOrEmpty(name) ? null : name;
				}
			}
			catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
			{
				return null;
			}
		}

		private static IModelImportBackend FindBackend(string assetPath)
		{
			string extension = Path.GetExtension(assetPath).ToLowerInvariant();
			lock (sync)
			{
				for (int i = backends.Count - 1; i >= 0; i--)
				{
					if (backends[i].CanImport(extension))
					{
						return backends[i];
					}
				}
			}

			return null;
		}

		/// <summary>
		///     The settings every format shares: the scale (import scale times the file's unit, when converted) baked
		///     into the vertices and node positions, the rotation on the root node.
		/// </summary>
		private static void ApplySettings(ModelData data, ModelImporter settings)
		{
			float scale = settings.scaleFactor * (settings.convertUnits ? data.UnitScale : 1f);
			if (scale > 0f && Math.Abs(scale - 1f) > 1e-6f)
			{
				foreach (ModelMeshData mesh in data.Meshes)
				{
					for (int i = 0; i < mesh.Vertices.Length; i++)
					{
						Vertex v = mesh.Vertices[i];
						mesh.Vertices[i] = new Vertex(v.position * scale, v.normal, v.texcoord, v.tangent, v.bitangent, v.color, v.texcoord2);
					}

					foreach (ModelSkin skin in mesh.Skins)
					{
						for (int i = 0; i < skin.InverseBind.Length; i++)
						{
							skin.InverseBind[i].Row3.Xyz *= scale;
						}
					}
				}

				foreach (ModelNode node in data.Nodes)
				{
					node.LocalPosition *= scale;
				}
			}

			if (data.Nodes.Count > 0 && settings.rotation != Vector3.Zero)
			{
				ModelNode root = data.Nodes[0];
				root.LocalPosition = Vector3.Transform(root.LocalPosition, QuaternionHelper.Euler(settings.rotation.X, settings.rotation.Y, settings.rotation.Z));
				root.LocalRotation = QuaternionHelper.Euler(settings.rotation.X, settings.rotation.Y, settings.rotation.Z) * root.LocalRotation;
			}
		}

		/// <summary>
		///     Identity of an import: the source file (size, time), its settings and the backend's version. The cache is
		///     valid while it matches, or while the file holds what the import was made from (<see cref="IsCurrent" />).
		/// </summary>
		private static string Stamp(string file, ModelImporter settings, IModelImportBackend backend)
		{
			var info = new FileInfo(file);
			// Extractor layout 3 (2026-10-22): materials and embedded textures next to the model, kept by GUID (older
			// imports redo once).
			return $"{SourceOf(info)}:{SettingsHash(settings)}:{backend.GetType().Name}:{backend.Version}:{ExtractorLayout}";
		}

		// The source file's part of a stamp ("size:ticks") and the rest (settings, backend, layout).
		private static (string Source, string Import) Split(string stamp)
		{
			int end = stamp.IndexOf(':', stamp.IndexOf(':') + 1);
			return end < 0 ? (stamp, "") : (stamp.Substring(0, end), stamp.Substring(end));
		}

		/// <summary>
		///     The cached import, which holds <paramref name="cachedStamp" />, is that of the source file with its settings
		///     (<paramref name="stamp" />). Another size or time is not another model: a checkout gives both anew, and worktrees
		///     that share a Library each have their own. Beside the cache file, its ".stamp" says what the import was made from:
		///     the source's size and time in the import's own stamp, the contents (<see cref="FileContents" />), then the sizes
		///     and times of files known to hold them, so that they are read once.
		/// </summary>
		private static bool IsCurrent(string cacheFile, string cachedStamp, string file, string stamp)
		{
			string stampFile = cacheFile + KnownFilesExtension;
			if (cachedStamp == stamp)
			{
				// An import from before there was such a file.
				if (!File.Exists(stampFile))
				{
					WriteKnownFiles(cacheFile, stamp, file);
				}

				return true;
			}

			(string cachedSource, string cachedRest) = Split(cachedStamp);
			(string source, string rest) = Split(stamp);
			if (cachedRest != rest || !File.Exists(stampFile))
			{
				return false;
			}

			try
			{
				string[] lines = File.ReadAllText(stampFile).Split('\n');
				if (lines.Length < 2 || lines[0] != cachedSource)
				{
					return false;
				}

				if (Array.IndexOf(lines, source, 2) >= 0)
				{
					return true;
				}

				if (lines[1] != ContentOf(file))
				{
					return false;
				}

				// The oldest of a full list goes.
				IEnumerable<string> known = lines.Skip(Math.Max(2, lines.Length - MaxKnownFiles + 1)).Append(source);
				WriteReplacing(stampFile, lines[0] + "\n" + lines[1] + "\n" + string.Join("\n", known));
				return true;
			}
			catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
			{
				return false;
			}
		}

		/// <summary>Writes what the cached import was made from, beside it (<see cref="IsCurrent" />). Without it only the size and time tell.</summary>
		private static void WriteKnownFiles(string cacheFile, string stamp, string file)
		{
			try
			{
				string content = ContentOf(file);
				// Changed while it was imported: the import's stamp is older than these contents.
				if (Split(stamp).Source == SourceOf(new FileInfo(file)))
				{
					WriteReplacing(cacheFile + KnownFilesExtension, Split(stamp).Source + "\n" + content);
				}
			}
			catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
			{
				// Another process with this Library writes it, or the next look does.
			}
		}

		private static void WriteReplacing(string file, string text)
		{
			string temporary = file + "." + Environment.ProcessId + "-" + Environment.CurrentManagedThreadId + ".tmp";
			File.WriteAllText(temporary, text);
			File.Move(temporary, file, true);
		}

		private static string SourceOf(FileInfo info) => info.Length + ":" + info.LastWriteTimeUtc.Ticks;

		/// <summary>The source file's contents, "size|hash", the same whatever line ends a checkout gave a text format. Hashed once per size and time.</summary>
		private static string ContentOf(string file)
		{
			var info = new FileInfo(file);
			long length = info.Length;
			long ticks = info.LastWriteTimeUtc.Ticks;
			if (contentHashes.TryGetValue(file, out (long Length, long Ticks, string Content) known) && known.Length == length && known.Ticks == ticks)
			{
				return known.Content;
			}

			(long size, string hash) = FileContents.Forms(file)[0];
			string content = size + "|" + hash;
			contentHashes[file] = (length, ticks, content);
			return content;
		}

		private static int ExtractorLayout => MaterialExtractor != null ? 3 : 0;

		/// <summary>The import settings' identity: the import's own record (the material assets it made) is not a setting.</summary>
		private static string SettingsHash(ModelImporter settings)
		{
			int version = settings.version;
			List<ModelExtractedAsset> materialAssets = settings.materialAssets;
			List<ModelExtractedAsset> textureAssets = settings.textureAssets;
			settings.version = 0;
			settings.materialAssets = null;
			settings.textureAssets = null;
			byte[] settingsBytes = Serialization.Documents.WriteObject(settings, Serialization.DocumentFormat.Binary);
			settings.version = version;
			settings.materialAssets = materialAssets;
			settings.textureAssets = textureAssets;
			return Convert.ToHexString(SHA1.HashData(settingsBytes));
		}

		/// <summary>
		///     The key of a model's import in <see cref="ResultCache" />: what <see cref="Stamp" /> holds, with the file's
		///     content in place of its size and time (the same on every machine, which a checkout's file times are not), and
		///     the asset's path when the import extracts material assets (the import names their files, next to the model).
		/// </summary>
		private static string ResultKey(string assetPath, string file, ModelImporter settings, IModelImportBackend backend)
		{
			bool namesFiles = settings.importMaterials && MaterialExtractor != null && !AssetDatabase.IsEngineResource(assetPath);
			string identity = $"model|{FormatVersion}|{ContentOf(file)}|{SettingsHash(settings)}|{backend.GetType().Name}|{backend.Version}|{ExtractorLayout}"
				+ (namesFiles ? "|" + assetPath.Replace('\\', '/') : "");
			return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();
		}

		/// <summary>
		///     The import stored in <paramref name="results" /> under <paramref name="key" />, written to this machine's cache
		///     file with its own <paramref name="stamp" /> (the stored file holds the stamp of the machine that made it); null
		///     when there is none, it cannot be read, or the material assets it names are missing here (an import then makes
		///     them).
		/// </summary>
		private static ModelData FetchResult(IImportResultCache results, string assetPath, string key, ModelImporter settings, string stamp, string cacheFile)
		{
			string fetchedFile = cacheFile + ".fetched";
			try
			{
				return results.TryFetch(ResultKind, key, fetchedFile) ? InstallResult(assetPath, fetchedFile, settings, stamp, cacheFile) : null;
			}
			finally
			{
				try
				{
					File.Delete(fetchedFile);
				}
				catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
				{
					// A leftover next to the cache file: replaced by the next fetch.
				}
			}
		}

		/// <summary>
		///     A model's import for <see cref="ResultCache" />'s prefetch (an import of many models asks the store for all of
		///     them at once, then downloads them in parallel): its kind, key and the install that writes a downloaded import
		///     into <see cref="CacheFolder" /> with this machine's stamp (false: not used, the model is imported here). Null for
		///     a file no backend imports or without the cache. Any thread, as <see cref="FindOutdated" />; it hashes the file.
		/// </summary>
		public static (string Kind, string Key, Func<string, bool> Install)? ResultPrefetch(string assetPath)
		{
			string file = AssetDatabase.ToAbsolute(assetPath);
			IModelImportBackend backend = FindBackend(assetPath);
			string cacheFile = CacheFile(assetPath);
			if (backend == null || cacheFile == null || IsImportedFile(file))
			{
				return null;
			}

			ModelImporter settings = AssetDatabase.GetImporter<ModelImporter>(assetPath);
			string stamp = Stamp(file, settings, backend);
			string key = ResultKey(assetPath, file, settings, backend);
			return (ResultKind, key, downloaded => InstallResult(assetPath, downloaded, settings, stamp, cacheFile) != null);
		}

		/// <summary>
		///     A downloaded import written to the cache file with this machine's <paramref name="stamp" />; null when it cannot
		///     be read or the material assets it names are missing here.
		/// </summary>
		private static ModelData InstallResult(string assetPath, string fetchedFile, ModelImporter settings, string stamp, string cacheFile)
		{
			try
			{
				ModelData data;
				using (FileStream stream = File.OpenRead(fetchedFile))
				{
					data = Read(stream, out _);
				}

				if (settings.importMaterials && MaterialExtractor != null && !AssetDatabase.IsEngineResource(assetPath))
				{
					foreach (ModelMeshData mesh in data.Meshes)
					{
						foreach (int index in mesh.Materials)
						{
							string materialPath = index >= 0 && index < data.Materials.Count ? data.Materials[index].AssetPath : "";
							if (materialPath == null || (materialPath.Length > 0 && !File.Exists(AssetDatabase.ToAbsolute(materialPath))))
							{
								return null;
							}
						}
					}
				}

				Directory.CreateDirectory(Path.GetDirectoryName(cacheFile));
				using (FileStream stream = File.Create(cacheFile))
				{
					Write(stream, data, stamp);
				}

				WriteKnownFiles(cacheFile, stamp, AssetDatabase.ToAbsolute(assetPath));
				Debug.Log($"[Model] Took the import of {assetPath} from the library cache server: {data.Meshes.Count} meshes, {data.Materials.Count} materials");
				return data;
			}
			catch (Exception e) when (e is InvalidDataException || e is EndOfStreamException)
			{
				Debug.LogWarning($"[Model] The library cache server's import of {assetPath} cannot be read ({e.Message}); importing it here");
				return null;
			}
		}

		// A source model without a cached import of its current file, settings and importer (or, verifying materials,
		// whose import should have material files that are missing).
		private static bool NeedsImport(string assetPath, bool verifyMaterials)
		{
			string file = AssetDatabase.ToAbsolute(assetPath);
			IModelImportBackend backend = FindBackend(assetPath);
			string cacheFile = CacheFile(assetPath);
			if (backend == null || cacheFile == null || IsImportedFile(file))
			{
				return false;
			}

			if (!File.Exists(cacheFile))
			{
				return true;
			}

			try
			{
				using (var reader = new BinaryReader(File.OpenRead(cacheFile), Encoding.UTF8))
				{
					byte[] magic = reader.ReadBytes(Magic.Length);
					if (!magic.AsSpan().SequenceEqual(Magic) || !Supported(reader.ReadInt32()))
					{
						return true;
					}

					ModelImporter settings = AssetDatabase.GetImporter<ModelImporter>(assetPath);
					if (!IsCurrent(cacheFile, reader.ReadString(), file, Stamp(file, settings, backend)))
					{
						return true;
					}

					if (!verifyMaterials || !settings.importMaterials || MaterialExtractor == null)
					{
						return false;
					}
				}

				using (FileStream stream = File.OpenRead(cacheFile))
				{
					// The materials a mesh uses (the extractor makes no asset for the rest).
					ModelData data = Read(stream, out _);
					foreach (ModelMeshData mesh in data.Meshes)
					{
						foreach (int index in mesh.Materials)
						{
							string materialPath = index >= 0 && index < data.Materials.Count ? data.Materials[index].AssetPath : "";
							if (materialPath == null || (materialPath.Length > 0 && !File.Exists(AssetDatabase.ToAbsolute(materialPath))))
							{
								return true;
							}
						}
					}
				}

				return false;
			}
			catch (Exception e) when (e is IOException || e is EndOfStreamException || e is InvalidDataException)
			{
				return true;
			}
		}

		private static string CacheFile(string assetPath)
		{
			if (CacheFolder == null)
			{
				return null;
			}

			string guid = AssetDatabase.GetGuid(assetPath) ?? Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(assetPath.ToLowerInvariant())));
			return Path.Combine(CacheFolder, guid + ".lelmodel");
		}

		private static void WriteVector(BinaryWriter writer, Vector3 value)
		{
			writer.Write(value.X);
			writer.Write(value.Y);
			writer.Write(value.Z);
		}

		private static Vector3 ReadVector(BinaryReader reader)
		{
			return new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
		}

		#endregion
	}
}
