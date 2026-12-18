using System;
using System.Collections.Generic;
using System.IO;
using LELEngine.Serialization;

namespace LELEngine.Editor
{
	// The selection's shortcuts (the user's rule, 2026-12-18): Delete, Ctrl+D, Ctrl+C and Ctrl+V act on what the inspector
	// shows, wherever the keyboard's focus is: the selected objects, else the selected project files (HandleShortcuts).
	// The graph windows (VFX, Animator, Animation, Timeline) keep their own for their own selection.
	internal sealed partial class EditorApplication
	{
		#region PrivateFields

		// What Ctrl+C took: objects (as a document, with the parent of the first) or project files.
		private byte[] copiedObjects;
		private int copiedObjectCount;
		private Transform copiedParent;
		private readonly List<string> copiedAssets = new List<string>();

		#endregion

		#region PublicMethods

		/// <summary>Something was copied to paste (<see cref="CopySelected" />).</summary>
		public bool CanPaste => copiedObjects != null || copiedAssets.Count > 0;

		/// <summary>
		///     Delete on what the inspector shows: the selected objects (one undo step), else the selected project files (the
		///     Project panel's dialog asks first).
		/// </summary>
		public void DeleteInspected()
		{
			if (Selected != null)
			{
				DeleteSelected();
			}
			else if (SelectedAssets.Count > 0)
			{
				projectPanel.AskDelete(new List<string>(SelectedAssets));
			}
		}

		/// <summary>Ctrl+C: the selected objects (as they are now), else the selected project files, kept to paste.</summary>
		public void CopySelected()
		{
			if (Selected != null && Scene != null)
			{
				// One scene's (play mode shows every loaded one): the first's.
				List<GameObject> roots = SelectedRoots();
				Scene own = roots.Count > 0 ? roots[0].scene ?? Scene : Scene;
				roots.RemoveAll(root => (root.scene ?? Scene) != own);
				if (roots.Count == 0)
				{
					return;
				}

				copiedObjects = SceneSerializer.SerializeObjects(own, roots);
				copiedObjectCount = roots.Count;
				copiedParent = roots[0].transform.parent;
				copiedAssets.Clear();
				Debug.Log("[Editor] Copied " + (roots.Count == 1 ? roots[0].Name : roots.Count + " objects"));
			}
			else if (SelectedAssets.Count > 0)
			{
				copiedAssets.Clear();
				copiedAssets.AddRange(SelectedAssets);
				copiedObjects = null;
				Debug.Log("[Editor] Copied " + string.Join(", ", copiedAssets));
			}
		}

		/// <summary>
		///     Ctrl+V: copied objects into the edited scene (one undo step, selected), under the parent of the first one copied
		///     when it is in that scene, else at the top (a prefab's: under its root); copied project files into the folder the
		///     Project panel shows, by their own names (taken: "Name 1", ...), selected.
		/// </summary>
		public void Paste()
		{
			if (copiedObjects != null && Scene != null)
			{
				Transform parent = copiedParent != null && copiedParent.gameObject.scene == Scene ? copiedParent : StageRoot?.transform;
				byte[] data = copiedObjects;
				RecordStructural(copiedObjectCount == 1 ? "Paste object" : "Paste " + copiedObjectCount + " objects", () =>
				{
					List<GameObject> made = SceneSerializer.InstantiateObjects(data, Scene, parent);
					if (made.Count > 0)
					{
						SelectObjects(made, made[made.Count - 1]);
					}
				});
				return;
			}

			if (copiedAssets.Count == 0)
			{
				return;
			}

			string folder = projectPanel.Folder ?? "";
			var copies = new List<string>();
			foreach (string from in copiedAssets)
			{
				try
				{
					bool isFolder = Directory.Exists(AssetDatabase.ToAbsolute(from));
					string to = (folder.Length > 0 ? folder + "/" : "") + Path.GetFileName(from);
					copies.Add(DuplicateAsset(from, Taken(to) ? FreeCopyPath(to, isFolder) : to));
				}
				catch (Exception e) when (e is ArgumentException || e is InvalidOperationException || e is IOException || e is UnauthorizedAccessException)
				{
					Debug.LogError($"[Editor] Cannot paste {from}: {e.Message}");
				}
			}

			List<string> files = copies.FindAll(copy => File.Exists(AssetDatabase.ToAbsolute(copy)));
			if (files.Count > 0)
			{
				SelectAssets(files, files[files.Count - 1]);
			}
		}

		/// <summary>
		///     Duplicates the selected project files (Ctrl+D or Edit > Duplicate with files selected in the Project panel, its
		///     context menu's Duplicate): <see cref="DuplicateAssets" />.
		/// </summary>
		public List<string> DuplicateSelectedAssets() => DuplicateAssets(new List<string>(SelectedAssets));

		/// <summary>
		///     Duplicates project files and folders of any kind (scenes, prefabs, materials, models, textures, scripts,
		///     ScriptableObjects, ...), each next to it as "Name 1" ("Name 2", ... the first free; as Unity names them), with
		///     GUIDs of their own and the originals' import settings (<see cref="DuplicateAsset" />). The copied files are
		///     selected. Not in play mode. Returns the copies' paths.
		/// </summary>
		public List<string> DuplicateAssets(IReadOnlyList<string> assetPaths)
		{
			var copies = new List<string>();
			foreach (string path in assetPaths ?? Array.Empty<string>())
			{
				try
				{
					copies.Add(DuplicateAsset(path));
				}
				catch (Exception e) when (e is ArgumentException || e is InvalidOperationException || e is IOException || e is UnauthorizedAccessException)
				{
					Debug.LogError($"[Editor] Cannot duplicate {path}: {e.Message}");
				}
			}

			List<string> files = copies.FindAll(copy => File.Exists(AssetDatabase.ToAbsolute(copy)));
			if (files.Count > 0)
			{
				SelectAssets(files, files[files.Count - 1]);
			}

			return copies;
		}

		/// <summary>
		///     Copies an asset file or folder to <paramref name="toPath" /> (null: next to it, "Name 1", "Name 2", ...), every
		///     copied file with a GUID of its own and the original's import settings; references in the copies point where the
		///     originals' did. A scene is copied alone, without its own folder (<see cref="SceneDataFolder" />): the copy's
		///     folder is made when the copy is edited (its navmesh baked: a bake writes into the scene's own folder, never into
		///     one its scene names elsewhere, as a copy names its original's; the user's word, 2026-12-18). Its name is one
		///     whose folder is free too, so the copy never takes over a folder left there. The file copied is the one on disk
		///     (a scene open with unsaved changes: as last saved). Not in play mode. Returns the copy's path.
		/// </summary>
		public string DuplicateAsset(string fromPath, string toPath = null)
		{
			if (IsPlaying)
			{
				throw new InvalidOperationException("Stop play mode to duplicate assets.");
			}

			string from = (fromPath ?? "").Replace('\\', '/').Trim('/');
			string fromAbsolute = AssetDatabase.ToAbsolute(from);
			bool folder = Directory.Exists(fromAbsolute);
			if (from.Length == 0 || (!folder && !File.Exists(fromAbsolute)))
			{
				throw new ArgumentException($"No asset '{from}'.");
			}

			Edits.Commit();
			string to = string.IsNullOrWhiteSpace(toPath) ? FreeCopyPath(from, folder) : toPath.Replace('\\', '/').Trim('/');
			if (Taken(to))
			{
				throw new InvalidOperationException($"{to} is there already.");
			}

			if (folder && to.StartsWith(from + "/", StringComparison.OrdinalIgnoreCase))
			{
				throw new ArgumentException("A folder cannot be copied into itself.");
			}

			string parent = Path.GetDirectoryName(AssetDatabase.ToAbsolute(to));
			if (!string.IsNullOrEmpty(parent))
			{
				Directory.CreateDirectory(parent);
			}

			if (folder)
			{
				CopyAssetFolder(from, to);
			}
			else
			{
				CopyAssetFile(from, to);
			}

			AssetDatabase.Refresh(true);
			NotifyAssetsChanged();
			Debug.Log($"[Editor] Duplicated {from} to {to}");
			return to;
		}

		#endregion

		#region PrivateMethods

		// " 1", " 2", ... before the extension (after a folder's name): the first free one; for a scene, one whose own
		// folder is free too.
		private static string FreeCopyPath(string path, bool folder)
		{
			string extension = folder ? "" : Path.GetExtension(path);
			string stem = path.Substring(0, path.Length - extension.Length);
			for (int i = 1; ; i++)
			{
				string candidate = stem + " " + i + extension;
				string data = folder ? null : SceneDataFolder(candidate);
				if (!Taken(candidate) && (data == null || !Taken(data)))
				{
					return candidate;
				}
			}
		}

		private static bool Taken(string assetPath)
		{
			string absolute = AssetDatabase.ToAbsolute(assetPath);
			return File.Exists(absolute) || Directory.Exists(absolute);
		}

		// A file and its meta, the meta's GUID a new one (its import settings kept).
		private static void CopyAssetFile(string from, string to)
		{
			string fromAbsolute = AssetDatabase.ToAbsolute(from);
			string toAbsolute = AssetDatabase.ToAbsolute(to);
			File.Copy(fromAbsolute, toAbsolute);
			string meta = fromAbsolute + AssetDatabase.MetaExtension;
			string guid = AssetDatabase.GetGuid(from);
			if (File.Exists(meta) && !string.IsNullOrEmpty(guid))
			{
				File.WriteAllText(toAbsolute + AssetDatabase.MetaExtension, File.ReadAllText(meta).Replace(guid, Guid.NewGuid().ToString("N"), StringComparison.OrdinalIgnoreCase));
			}
		}

		private static void CopyAssetFolder(string from, string to)
		{
			Directory.CreateDirectory(AssetDatabase.ToAbsolute(to));
			foreach (string file in Directory.GetFiles(AssetDatabase.ToAbsolute(from)))
			{
				if (!file.EndsWith(AssetDatabase.MetaExtension, StringComparison.OrdinalIgnoreCase))
				{
					string name = Path.GetFileName(file);
					CopyAssetFile(from + "/" + name, to + "/" + name);
				}
			}

			foreach (string directory in Directory.GetDirectories(AssetDatabase.ToAbsolute(from)))
			{
				string name = Path.GetFileName(directory);
				CopyAssetFolder(from + "/" + name, to + "/" + name);
			}
		}

		#endregion
	}
}
