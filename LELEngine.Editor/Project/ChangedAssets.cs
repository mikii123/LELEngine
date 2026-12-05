using System;
using System.Collections.Generic;
using System.IO;
using LELEngine.Animation;
using LELEngine.Audio;
using LELEngine.Serialization;
using LELEngine.Shaders;
using LELEngine.UIElements;
using LELEngine.VFX;

namespace LELEngine.Editor
{
	/// <summary>
	///     What the asset watcher saw change since the last import, so the import that follows looks at that and not at the
	///     whole project (the user's report, 2026-12-05: every save of a scene, a prefab or an asset froze the editor under
	///     the import's progress bar with nothing to import: the look went over every model, image, material and meta file
	///     of the project, 0.4 s and more on a large one, also after the editor's own writes). Files whose contents were
	///     written are noted by path. Anything else (a file made, deleted or moved, the watcher's events lost, very many
	///     files, a refresh asked for) is <see cref="Everything" />: the whole project is looked at, as before. Any thread
	///     notes, the main thread takes.
	/// </summary>
	internal sealed class ChangedAssets
	{
		#region PrivateFields

		// More files than this in one import (a checkout): the whole project's look costs no more than theirs.
		private const int MostFiles = 256;

		// Files no import reads: their change is taken in by the caches that loaded them (by their files' stamps), by the
		// scene's own check, or by the scripts' own watcher.
		private static readonly HashSet<string> NotImported = NotImportedExtensions();

		private readonly object sync = new object();
		private readonly HashSet<string> written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		private bool everything;

		#endregion

		#region PublicMethods

		/// <summary>A file's contents were written (its absolute path). Any thread.</summary>
		public void Written(string file)
		{
			lock (sync)
			{
				if (everything)
				{
					return;
				}

				written.Add(file);
				if (written.Count > MostFiles)
				{
					everything = true;
					written.Clear();
				}
			}
		}

		/// <summary>Something changed that is not known file by file: the next import looks at the whole project. Any thread.</summary>
		public void Everything()
		{
			lock (sync)
			{
				everything = true;
				written.Clear();
			}
		}

		/// <summary>Forgets what was noted (the project closes).</summary>
		public void Clear()
		{
			lock (sync)
			{
				everything = false;
				written.Clear();
			}
		}

		/// <summary>What changed since the last call, sorted by what an import has to look at; noted changes start over. Main thread.</summary>
		public Set Take()
		{
			List<string> files;
			lock (sync)
			{
				if (everything)
				{
					everything = false;
					written.Clear();
					return new Set { Everything = true, Index = true, Shaders = true };
				}

				files = new List<string>(written);
				written.Clear();
			}

			var set = new Set();
			foreach (string file in files)
			{
				string assetPath = AssetDatabase.ToAssetPath(file);
				if (assetPath == null)
				{
					continue;
				}

				// A meta file holds its asset's import settings (and its GUID: the index is read again).
				if (assetPath.EndsWith(AssetDatabase.MetaExtension, StringComparison.OrdinalIgnoreCase))
				{
					set.Index = true;
					assetPath = assetPath.Substring(0, assetPath.Length - AssetDatabase.MetaExtension.Length);
				}

				// A folder (its time changes with its files, which tell of themselves).
				if (Directory.Exists(AssetDatabase.ToAbsolute(assetPath)))
				{
					continue;
				}

				string extension = Path.GetExtension(assetPath);
				if (ModelAssets.IsModelFile(assetPath))
				{
					set.Models.Add(assetPath);
				}
				else if (TextureAssets.IsImageFile(assetPath))
				{
					// An image asset may be made of several files (a cubemap's faces, a volume's slices), all in its folder.
					set.ImageFolders.Add(FolderOf(assetPath));
				}
				else if (IsShaderSource(extension))
				{
					set.Shaders = true;
				}
				else if (!NotImported.Contains(extension))
				{
					// A file of a kind not known here (a shader's include, a model's side file): everything is looked at.
					return new Set { Everything = true, Index = true, Shaders = true };
				}
			}

			return set;
		}

		#endregion

		#region PrivateMethods

		// A shader, or what picks a shader's variants (a material's keywords) or generates programs (an effect graph).
		private static bool IsShaderSource(string extension)
		{
			return string.Equals(extension, ".shader", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(extension, Material.Extension, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(extension, VfxGraph.Extension, StringComparison.OrdinalIgnoreCase);
		}

		private static string FolderOf(string assetPath)
		{
			int slash = assetPath.LastIndexOf('/');
			return slash < 0 ? "" : assetPath.Substring(0, slash);
		}

		private static HashSet<string> NotImportedExtensions()
		{
			var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
			{
				SceneSerializer.Extension,
				Prefab.Extension,
				ScriptableObjectAssets.Extension,
				".cs",
				".svg",
				AnimationClip.Extension,
				AnimatorController.Extension,
				TimelineAsset.Extension,
				PhysicsMaterial2D.Extension
			};
			extensions.UnionWith(UIAssets.StyleSheetExtensions);
			extensions.UnionWith(UIAssets.VisualTreeExtensions);
			extensions.UnionWith(UIAssets.FontExtensions);
			extensions.UnionWith(AudioClip.Extensions);
			return extensions;
		}

		#endregion

		/// <summary>What one import has to look at (<see cref="Take" />).</summary>
		public sealed class Set
		{
			/// <summary>Not known file by file: the whole project is looked at.</summary>
			public bool Everything;

			/// <summary>The asset index is read again (files made, moved or deleted; a meta file written).</summary>
			public bool Index;

			/// <summary>A shader, a material or an effect graph was written: the shaders' look runs.</summary>
			public bool Shaders;

			/// <summary>The models written (or given new import settings).</summary>
			public readonly List<string> Models = new List<string>();

			/// <summary>The folders (asset paths, "" the root) with an image written (or given new import settings).</summary>
			public readonly HashSet<string> ImageFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			/// <summary>An import has something to look at.</summary>
			public bool AnyImport => Everything || Shaders || Models.Count > 0 || ImageFolders.Count > 0;

			/// <summary>
			///     The models and images to look at when it is not <see cref="Everything" />: the models written and every
			///     image of the folders an image was written in. After the index was read again.
			/// </summary>
			public List<string> ImportScope()
			{
				var scope = new List<string>(Models);
				if (ImageFolders.Count > 0)
				{
					foreach (string image in AssetDatabase.GetAllAssetPaths(TextureAssets.ImageExtensions))
					{
						if (ImageFolders.Contains(FolderOf(image.Replace('\\', '/'))))
						{
							scope.Add(image);
						}
					}
				}

				return scope;
			}
		}
	}
}
