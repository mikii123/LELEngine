using System;
using System.Collections.Generic;
using System.IO;
using LELEngine.Serialization;

namespace LELEngine.Editor
{
	// Files from outside the project brought into it (dropped from Explorer on the Project window), as in Unity.
	internal sealed partial class EditorApplication
	{
		#region PublicMethods

		/// <summary>
		///     Copies files and folders from anywhere on the disk into a folder of the project ("" for Assets) and imports them
		///     at once, in front or not (<see cref="ImportAssetsNow" />); then they are selected and shown in the Project panel.
		///     Nothing is ever overwritten: a name already there gives "Name 1", "Name 2", ... Import settings come along from a
		///     folder of another project, or with a meta file among <paramref name="files" />, the GUID with them unless the
		///     project has it already; a meta file of another program (Unity's) is left out. Returns the new assets' paths, one
		///     for each file or folder that was brought in.
		/// </summary>
		public List<string> ImportFiles(IReadOnlyList<string> files, string folder)
		{
			var made = new List<string>();
			if (Project == null || files == null || files.Count == 0)
			{
				return made;
			}

			Edits.Commit();
			folder = (folder ?? "").Replace('\\', '/').Trim('/');
			var given = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
			var copied = new List<string>();
			using (Progress.Scope progress = Progress.Begin("Importing files"))
			{
				for (int i = 0; i < files.Count; i++)
				{
					string from = files[i];
					if (from.EndsWith(AssetDatabase.MetaExtension, StringComparison.OrdinalIgnoreCase))
					{
						// Comes with its file (BringFile), and is nothing without it.
						continue;
					}

					progress.Report(i, files.Count, Path.GetFileName(from));
					try
					{
						string asset = BringIn(from, folder, given.Contains(from + AssetDatabase.MetaExtension), copied);
						if (asset != null)
						{
							made.Add(asset);
						}
					}
					catch (Exception e) when (e is ArgumentException || e is InvalidOperationException || e is IOException || e is UnauthorizedAccessException)
					{
						Debug.LogError($"[Editor] Cannot import {from}: {e.Message}");
					}
				}

				if (copied.Count > 0)
				{
					progress.Report(-1f);
					AssetDatabase.Refresh(true);
					NotifyAssetsChanged();
					ImportAssetsNow(copied, false);
					// An import may make more assets (a model's materials).
					NotifyAssetsChanged();
				}
			}

			if (made.Count == 0)
			{
				return made;
			}

			if (copied.Count > 0)
			{
				Debug.Log($"[Editor] Imported into {(folder.Length > 0 ? "Assets/" + folder : "Assets")}: {string.Join(", ", made.ConvertAll(Path.GetFileName))}");
			}

			List<string> chosen = made.FindAll(asset => File.Exists(AssetDatabase.ToAbsolute(asset)));
			if (chosen.Count > 0)
			{
				SelectAssets(chosen, chosen[chosen.Count - 1]);
			}

			projectPanel.Ping(chosen.Count > 0 ? chosen[chosen.Count - 1] : made[made.Count - 1]);
			return made;
		}

		#endregion

		#region PrivateMethods

		// One dropped file or folder into the project's folder; its asset path there. A file already in that very folder
		// (dragged from Explorer's view of it) stays as it is.
		private static string BringIn(string from, string folder, bool withMeta, List<string> copied)
		{
			from = Path.TrimEndingDirectorySeparator(Path.GetFullPath(from));
			bool isFolder = Directory.Exists(from);
			string name = Path.GetFileName(from);
			if (name.Length == 0 || (!isFolder && !File.Exists(from)))
			{
				throw new ArgumentException(name.Length == 0 ? "a whole drive cannot be imported." : "it is not there.");
			}

			string to = folder.Length > 0 ? folder + "/" + name : name;
			string target = Path.GetFullPath(AssetDatabase.ToRootAbsolute(to));
			if (string.Equals(from, target, StringComparison.OrdinalIgnoreCase))
			{
				return to;
			}

			if (isFolder && target.StartsWith(from + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
			{
				throw new ArgumentException("a folder cannot be copied into itself.");
			}

			if (Taken(to))
			{
				string free = FreeCopyPath(to, isFolder);
				Debug.Log($"[Editor] {to} is there already: imported as {Path.GetFileName(free)}");
				to = free;
			}

			Directory.CreateDirectory(Path.GetDirectoryName(target));
			if (isFolder)
			{
				BringFolder(from, to, copied);
			}
			else
			{
				// A file of this project copied to another folder keeps its import settings, as a duplicate does.
				BringFile(from, to, withMeta || AssetDatabase.ToAssetPath(from) != null, copied);
			}

			return to;
		}

		private static void BringFolder(string from, string to, List<string> copied)
		{
			Directory.CreateDirectory(AssetDatabase.ToRootAbsolute(to));
			foreach (string file in Directory.GetFiles(from))
			{
				if (!file.EndsWith(AssetDatabase.MetaExtension, StringComparison.OrdinalIgnoreCase) && !IsHidden(file))
				{
					BringFile(file, to + "/" + Path.GetFileName(file), true, copied);
				}
			}

			foreach (string directory in Directory.GetDirectories(from))
			{
				if (!IsHidden(directory))
				{
					BringFolder(directory, to + "/" + Path.GetFileName(directory), copied);
				}
			}
		}

		private static void BringFile(string from, string to, bool withMeta, List<string> copied)
		{
			string target = AssetDatabase.ToRootAbsolute(to);
			File.Copy(from, target);
			// A file copied from a read-only place (an archive, a disc) is the project's to change.
			File.SetAttributes(target, File.GetAttributes(target) & ~FileAttributes.ReadOnly);
			copied.Add(to);
			AssetMeta meta = withMeta ? ReadMetaOf(from) : null;
			if (meta == null)
			{
				return;
			}

			if (string.IsNullOrEmpty(meta.guid) || AssetDatabase.GetPath(meta.guid) != null)
			{
				meta.guid = Guid.NewGuid().ToString("N");
			}

			AssetDatabase.SaveMeta(to, meta);
		}

		// The engine's meta document next to a file; null when there is none, or another program's (Unity's are YAML).
		private static AssetMeta ReadMetaOf(string file)
		{
			string meta = file + AssetDatabase.MetaExtension;
			if (!File.Exists(meta))
			{
				return null;
			}

			try
			{
				return Documents.ReadObject<AssetMeta>(File.ReadAllBytes(meta));
			}
			catch (Exception)
			{
				return null;
			}
		}

		// What a folder holds that is no asset: .git, Thumbs.db, desktop.ini.
		private static bool IsHidden(string path)
		{
			return Path.GetFileName(path).StartsWith(".", StringComparison.Ordinal)
				|| (File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.System)) != 0;
		}

		#endregion
	}
}
