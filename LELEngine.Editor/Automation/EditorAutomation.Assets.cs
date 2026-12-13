using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using LELEngine.Serialization;

namespace LELEngine.Editor
{
	// Files and objects: asset files made, copied, moved, found and traced to what uses them; list elements inserted,
	// removed and moved; objects deleted, copied, (de)activated, made from and saved as prefabs. Each is what a window
	// does (the Project panel's Create, Rename, a drag; the inspector's list buttons and Remove Component; the hierarchy's
	// Delete, Duplicate, Save as Prefab), without its window and without a question: what needs an answer is an argument.
	public static partial class EditorAutomation
	{
		#region PublicMethods

		// ---------------------------------------------------------------- asset files

		/// <summary>
		///     What <see cref="CreateAsset" /> makes, a line each: the Project panel's kinds (Folder, Script, Material,
		///     Prefab, Scene, VFX, ...) with their file's extension, then every ScriptableObject class with its Create menu
		///     path ([CreateAssetMenu]) and default file name. <paramref name="filter" />: lines containing it.
		/// </summary>
		public static string DescribeAssetTypes(string filter = null)
		{
			var lines = new List<string>();
			foreach ((string kind, string menu, string extension, string defaultName) in AssetCreation.Kinds)
			{
				lines.Add($"{kind,-24} {(extension.Length == 0 ? "(folder)" : extension),-20} {menu}");
			}

			foreach (Type type in TypeSelector.ScriptableObjectTypes())
			{
				CreateAssetMenuAttribute menu = type.GetCustomAttribute<CreateAssetMenuAttribute>(false);
				string line = $"{type.Name,-24} {ScriptableObjectAssets.Extension,-20} {type.FullName}";
				if (menu != null)
				{
					line += $"  menu: {(string.IsNullOrWhiteSpace(menu.menuName) ? type.Name : menu.menuName)}" + (string.IsNullOrWhiteSpace(menu.fileName) ? "" : $"  file: {menu.fileName}");
				}

				lines.Add(line);
			}

			var text = new StringBuilder();
			foreach (string line in lines)
			{
				if (string.IsNullOrEmpty(filter) || line.Contains(filter, StringComparison.OrdinalIgnoreCase))
				{
					text.Append(line).Append('\n');
				}
			}

			return text.ToString();
		}

		/// <summary>
		///     Makes a new asset file, as the Project panel's Create menu does, at <paramref name="assetPath" /> (in an
		///     existing folder; the extension may be left out): <paramref name="what" /> is a kind of the panel's
		///     (<see cref="DescribeAssetTypes" />: Folder, Script, Material, Prefab, Scene, VFX, ...) or a ScriptableObject
		///     class by its name, its full name or its [CreateAssetMenu] path ("Data/Item"), the asset its default values.
		///     The file is selected. Returns its path (a script's is named after its class).
		/// </summary>
		public static string CreateAsset(string what, string assetPath)
		{
			if (string.IsNullOrWhiteSpace(what) || string.IsNullOrWhiteSpace(assetPath))
			{
				throw new ArgumentException("create-asset <kind|ScriptableObject class> <assetPath>");
			}

			string kind = AssetCreation.KindNamed(what);
			Type type = null;
			if (kind == null || kind == AssetCreation.ScriptableObjectKind)
			{
				type = ScriptableObjectClass(what);
				kind = AssetCreation.ScriptableObjectKind;
			}

			string path = AssetPathOf(assetPath);
			string folder = FolderOf(path);
			string file = path.Substring(folder.Length).TrimStart('/');
			string extension = AssetCreation.ExtensionOf(kind);
			string name = file;
			if (extension.Length > 0 && Path.HasExtension(file))
			{
				if (!string.Equals(Path.GetExtension(file), extension, StringComparison.OrdinalIgnoreCase))
				{
					throw new ArgumentException($"{(type != null ? type.Name : kind)} files end {extension}, not {Path.GetExtension(file)}: {path}");
				}

				name = Path.GetFileNameWithoutExtension(file);
			}

			RequireFolder(folder);
			string created = AssetCreation.Create(Editor, kind, folder, name, type);
			if (created != null && File.Exists(AssetDatabase.ToAbsolute(created)))
			{
				Editor.SelectAsset(created);
			}

			return created;
		}

		/// <summary>
		///     Copies an asset file (or a folder with everything in it) to <paramref name="newPath" /> (null: next to it, " 1",
		///     " 2", ... before the extension; a folder there: into it; no extension: the original's), each copy with its own
		///     GUID and the original's import settings. References inside the copies still point at what they pointed at.
		///     Returns the copy's path.
		/// </summary>
		public static string DuplicateAsset(string assetPath, string newPath = null)
		{
			string from = AssetPathOf(assetPath);
			string fromAbsolute = AssetDatabase.ToAbsolute(from);
			bool folder = Directory.Exists(fromAbsolute);
			if (!folder && !File.Exists(fromAbsolute))
			{
				throw new ArgumentException($"No asset '{from}'.");
			}

			string to = string.IsNullOrWhiteSpace(newPath) ? UniquePath(from, folder) : TargetPath(from, newPath, folder);
			string toAbsolute = AssetDatabase.ToAbsolute(to);
			if (File.Exists(toAbsolute) || Directory.Exists(toAbsolute))
			{
				throw new InvalidOperationException($"{to} already exists.");
			}

			RequireFolder(FolderOf(to));
			if (folder)
			{
				if (to.StartsWith(from + "/", StringComparison.OrdinalIgnoreCase))
				{
					throw new ArgumentException("A folder cannot be copied into itself.");
				}

				CopyFolder(fromAbsolute, toAbsolute);
			}
			else
			{
				CopyFile(fromAbsolute, toAbsolute);
			}

			AssetDatabase.Refresh(true);
			Editor.NotifyAssetsChanged();
			if (!folder)
			{
				Editor.SelectAsset(to);
			}

			return to;
		}

		/// <summary>
		///     Renames or moves an asset file or folder, as the Project panel's rename and drags do (its GUID kept, every
		///     reference intact, the open scene and the selection following): <paramref name="newPath" /> a path, a name in
		///     the same folder (no extension: the file's), or a folder to move it into. Returns the new path.
		/// </summary>
		public static string MoveAsset(string assetPath, string newPath)
		{
			string from = AssetPathOf(assetPath);
			string fromAbsolute = AssetDatabase.ToAbsolute(from);
			bool folder = Directory.Exists(fromAbsolute);
			if (!folder && !File.Exists(fromAbsolute))
			{
				throw new ArgumentException($"No asset '{from}'.");
			}

			string to = TargetPath(from, newPath, folder);
			string error = Editor.MoveAsset(from, to);
			if (error != null)
			{
				throw new InvalidOperationException(error);
			}

			return to;
		}

		/// <summary>Makes a folder (with the folders above it that are missing); false when it was there already.</summary>
		public static bool CreateFolder(string folderPath)
		{
			string path = AssetPathOf(folderPath);
			string absolute = AssetDatabase.ToAbsolute(path);
			if (Directory.Exists(absolute))
			{
				return false;
			}

			if (File.Exists(absolute))
			{
				throw new InvalidOperationException($"{path} is a file.");
			}

			Directory.CreateDirectory(absolute);
			AssetDatabase.Refresh(true);
			Editor.NotifyAssetsChanged();
			return true;
		}

		/// <summary>
		///     The project's asset files whose path contains <paramref name="filter" /> (null: every one), of a type when
		///     <paramref name="typeName" /> names one (a ScriptableObject class as <see cref="CreateAsset" /> takes it, or an
		///     asset type: Prefab, Material, Texture, Mesh, SceneAsset, ...: the files loadable as it). Sorted.
		/// </summary>
		public static IReadOnlyList<string> FindAssets(string filter = null, string typeName = null)
		{
			List<string> paths;
			if (string.IsNullOrWhiteSpace(typeName))
			{
				paths = AssetDatabase.GetAllAssetPaths();
			}
			else
			{
				Type type = AssetType(typeName);
				paths = AssetDatabase.FindAssets(type);
			}

			paths = paths.Where(path => !AssetDatabase.IsEngineResource(path) && (string.IsNullOrEmpty(filter) || path.Contains(filter, StringComparison.OrdinalIgnoreCase))).ToList();
			paths.Sort(StringComparer.OrdinalIgnoreCase);
			return paths;
		}

		/// <summary>
		///     The files that reference an asset (or anything in a folder): scenes, prefabs, ScriptableObject assets,
		///     materials, graphs, ... holding its GUID, and asset files whose import settings do ("(import settings)"). Read
		///     from the files on disk, so unsaved changes of the open scene are not in it. Sorted.
		/// </summary>
		public static async Task<IReadOnlyList<string>> FindReferences(string assetPath)
		{
			string path = AssetPathOf(assetPath);
			string absolute = AssetDatabase.ToAbsolute(path);
			var guids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			if (Directory.Exists(absolute))
			{
				foreach (string file in AssetDatabase.GetAllAssetPaths().Where(p => p.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase)))
				{
					if (AssetDatabase.GetGuid(file) is string guid)
					{
						guids[guid] = file;
					}
				}
			}
			else if (AssetDatabase.GetGuid(path) is string guid)
			{
				guids[guid] = path;
			}
			else
			{
				throw new ArgumentException($"No asset '{path}' (or it has no GUID yet: refresh).");
			}

			string root = AssetDatabase.Root;
			HashSet<string> own = new HashSet<string>(guids.Values, StringComparer.OrdinalIgnoreCase);
			List<string> found = await Task.Run(() =>
			{
				var result = new List<string>();
				foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
				{
					bool meta = file.EndsWith(AssetDatabase.MetaExtension, StringComparison.OrdinalIgnoreCase);
					string assetOf = AssetDatabase.ToAssetPath(meta ? file.Substring(0, file.Length - AssetDatabase.MetaExtension.Length) : file);
					if (assetOf == null || own.Contains(assetOf) || !IsText(file))
					{
						continue;
					}

					string content;
					try
					{
						content = File.ReadAllText(file);
					}
					catch (IOException)
					{
						continue;
					}

					foreach (string guid in guids.Keys)
					{
						if (content.Contains(guid, StringComparison.OrdinalIgnoreCase))
						{
							result.Add(meta ? assetOf + " (import settings)" : assetOf);
							break;
						}
					}
				}

				return result;
			});
			found.Sort(StringComparer.OrdinalIgnoreCase);
			return found;
		}

		/// <summary>A ScriptableObject asset's class and its serialized fields with values (as <see cref="DescribeObject" /> lists a component's).</summary>
		public static string DescribeAsset(string assetPath)
		{
			string path = AssetPathOf(assetPath);
			ScriptableObject asset = ScriptableObjectAssets.Load(path) ?? throw new ArgumentException($"No ScriptableObject asset at '{path}' (inspect takes an object of the scene or a ScriptableObject asset).");
			var text = new StringBuilder();
			text.Append(path).Append(" (").Append(asset.GetType().FullName).Append(")\n");
			foreach (SerializedField field in SerializationUtility.GetFields(asset.GetType()))
			{
				text.Append("  ").Append(field.Name).Append(" = ").Append(Clip(DescribeValue(field.GetValue(asset)), 300)).Append('\n');
			}

			return text.ToString();
		}

		/// <summary>
		///     The classes a field or list element of <paramref name="baseTypeName" /> can hold, as "new:Class" takes them (a
		///     polymorphic list's element types, an interface's implementations); <paramref name="filter" />: names containing it.
		/// </summary>
		public static IReadOnlyList<string> ConcreteTypes(string baseTypeName, string filter = null)
		{
			Type baseType = TypeRegistry.Resolve(baseTypeName) ?? AllTypes().FirstOrDefault(t => t.Name == baseTypeName || t.FullName == baseTypeName)
				?? throw new ArgumentException($"No type '{baseTypeName}'.");
			return TypeSelector.ConcreteTypes(baseType)
				.Where(t => string.IsNullOrEmpty(filter) || t.FullName.Contains(filter, StringComparison.OrdinalIgnoreCase))
				.Select(t => t.Name + "  (" + t.FullName + ")")
				.OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
				.ToList();
		}

		// ---------------------------------------------------------------- list elements

		/// <summary>
		///     Inserts an element into a list or an array at <paramref name="index" /> (its count: at the end), as the
		///     inspector's list does: <paramref name="value" /> parsed as <see cref="SetField" /> parses values (null: a new
		///     element, a serialized class's new instance, "new:Class" for a polymorphic list). The field is
		///     "Component.Items" (nested: "Component.Settings.Items", "Component.Groups.2.Items") or an asset's "Items". One
		///     undo step. Returns the list's new count.
		/// </summary>
		public static int InsertElement(string objectPath, string listPath, int index, string value = null)
		{
			int count = 0;
			EditList(objectPath, listPath, (list, listType) =>
			{
				if (index < 0 || index > list.Count)
				{
					throw new ArgumentException($"No place {index}: the list has {list.Count} (0..{list.Count}, {list.Count} adds at the end)");
				}

				Type elementType = ElementType(listType);
				object element = value != null ? ParseValue(elementType, value) : NewElement(elementType);
				IList result = Inserted(list, listType, index, element);
				count = result.Count;
				return result;
			});
			return count;
		}

		/// <summary>Removes a list's or an array's element at <paramref name="index" /> (field as in <see cref="InsertElement" />); one undo step. Returns the new count.</summary>
		public static int RemoveElement(string objectPath, string listPath, int index)
		{
			int count = 0;
			EditList(objectPath, listPath, (list, listType) =>
			{
				RequireElement(list, index);
				IList result = Removed(list, listType, index);
				count = result.Count;
				return result;
			});
			return count;
		}

		/// <summary>Moves a list's or an array's element from <paramref name="from" /> to <paramref name="to" /> (as a drag of its row); one undo step.</summary>
		public static void MoveElement(string objectPath, string listPath, int from, int to)
		{
			EditList(objectPath, listPath, (list, listType) =>
			{
				RequireElement(list, from);
				RequireElement(list, to);
				object element = list[from];
				IList result = Removed(list, listType, from);
				return Inserted(result, listType, to, element);
			});
		}

		// ---------------------------------------------------------------- objects

		/// <summary>Deletes an object of the scene (or of the prefab open for editing) with what is under it; one undo step.</summary>
		public static void DeleteObject(string objectPath)
		{
			GameObject go = RequireObject(objectPath);
			TempObjects.RequireEditable(go);
			if (Editor.Stage != null && go == Editor.StageRoot)
			{
				throw new InvalidOperationException("The root of the edited prefab cannot be deleted.");
			}

			Editor.RecordStructural("Delete " + go.Name, () =>
			{
				if (Editor.SelectedObjects.Any(selected => selected == go || selected.transform.IsChildOf(go.transform)))
				{
					Editor.ClearSelection();
				}

				GameObject.DestroyImmediate(go);
			});
		}

		/// <summary>Copies an object next to it, as Edit > Duplicate ("Name (1)"); one undo step, the copy selected. Returns the copy.</summary>
		public static GameObject DuplicateObject(string objectPath)
		{
			GameObject go = RequireObject(objectPath);
			TempObjects.RequireEditable(go);
			Editor.Select(go);
			Editor.DuplicateSelected();
			GameObject copy = Editor.Selected;
			return copy != null && copy != go ? copy : throw new InvalidOperationException($"'{go.Name}' was not copied.");
		}

		/// <summary>Takes a component off an object, as the inspector's Remove Component; one undo step.</summary>
		public static void RemoveComponent(string objectPath, string typeName)
		{
			GameObject go = RequireObject(objectPath);
			TempObjects.RequireEditable(go);
			Behaviour component = TestHooks.FindComponentByName(go, typeName);
			if (component == null)
			{
				Type type = ComponentType(typeName);
				component = go.GetComponent(type);
			}

			if (component == null)
			{
				throw new ArgumentException($"{go.Name} has no {typeName}");
			}
			if (component is Transform)
			{
				throw new InvalidOperationException("The Transform cannot be removed.");
			}

			Editor.RecordStructural("Remove " + component.GetType().Name, () => GameObject.DestroyImmediate(component));
		}

		/// <summary>Turns an object on or off (the inspector's checkbox by its name); one undo step. False when it already was.</summary>
		public static bool SetActive(string objectPath, bool active)
		{
			GameObject go = RequireObject(objectPath);
			TempObjects.RequireEditable(go);
			if (go.activeSelf == active)
			{
				return false;
			}

			Editor.Undo.Push(new GameObjectStateRecord { Name = (active ? "Activate " : "Deactivate ") + go.Name, ObjectId = go.Id, NameBefore = go.Name, NameAfter = go.Name, ActiveBefore = go.activeSelf, ActiveAfter = active });
			go.SetActive(active);
			Editor.NotifyChanged(go);
			return true;
		}

		/// <summary>
		///     An instance of a prefab in the open scene (or the prefab open for editing), as a drag from the Project panel:
		///     under <paramref name="parentPath" /> with the prefab's own place in it, or at the world's origin (a root) or at
		///     <paramref name="position" /> ("x,y,z", world); one undo step, selected. Returns its root.
		/// </summary>
		public static GameObject InstantiatePrefab(string prefabPath, string parentPath = null, string position = null)
		{
			string path = AssetPathOf(prefabPath);
			if (Prefab.Load(path) == null)
			{
				throw new ArgumentException($"No prefab '{path}'.");
			}

			if (Editor.Scene == null)
			{
				throw new InvalidOperationException("No scene is open.");
			}

			GameObject parent = string.IsNullOrEmpty(parentPath) || string.Equals(parentPath, "none", StringComparison.OrdinalIgnoreCase) ? null : RequireObject(parentPath);
			if (parent != null)
			{
				TempObjects.RequireEditable(parent);
			}

			LELEngine.Mathematics.Vector3? at = position != null ? (LELEngine.Mathematics.Vector3)ParseValue(typeof(LELEngine.Mathematics.Vector3), position)
				: parent == null ? LELEngine.Mathematics.Vector3.Zero : null;
			return Editor.InstantiatePrefab(path, parent?.transform, at)
				?? throw new InvalidOperationException($"'{path}' was not placed (see: console).");
		}

		/// <summary>
		///     Saves an object (with what is under it) as a prefab, as a drag into the Project panel: in
		///     <paramref name="target" />, a folder (the file named after the object) or a ".prefab" path; the object becomes
		///     its instance. A prefab instance's root needs the answer the editor asks: <paramref name="variant" /> true for a
		///     variant of its prefab, false for a prefab of its own. One undo step. Returns the prefab's path.
		/// </summary>
		public static string SavePrefab(string objectPath, string target, bool? variant = null)
		{
			GameObject go = RequireObject(objectPath);
			TempObjects.RequireEditable(go);
			if (go.prefabInstance != null && go.prefabInstance.Root != go)
			{
				throw new InvalidOperationException($"'{go.Name}' is part of the prefab instance '{go.prefabInstance.Root?.Name}': unpack it first, or save its root.");
			}

			if (variant == null && PrefabUtility.IsPrefabInstanceRoot(go) && !go.prefabInstance.IsMissing)
			{
				throw new InvalidOperationException($"'{go.Name}' is an instance of a prefab: say whether the new one is a variant of it (--variant) or a prefab of its own (--original).");
			}

			if (Editor.Stage != null && go == Editor.StageRoot)
			{
				throw new InvalidOperationException("The edited prefab's root cannot be saved as another prefab here; make a variant of the prefab instead (prefab-variant).");
			}

			string wanted = AssetPathOf(target ?? "");
			bool named = wanted.EndsWith(Prefab.Extension, StringComparison.OrdinalIgnoreCase);
			string folder = named ? FolderOf(wanted) : wanted;
			RequireFolder(folder);
			if (named && File.Exists(AssetDatabase.ToAbsolute(wanted)))
			{
				throw new InvalidOperationException($"{wanted} already exists.");
			}

			string made = Editor.CreatePrefab(go, folder, variant) ?? throw new InvalidOperationException($"'{go.Name}' was not saved as a prefab (see: console).");
			if (named && !string.Equals(made, wanted, StringComparison.OrdinalIgnoreCase))
			{
				string error = Editor.MoveAsset(made, wanted);
				if (error != null)
				{
					throw new InvalidOperationException($"Saved as {made}, not moved to {wanted}: {error}");
				}

				made = wanted;
			}

			return made;
		}

		/// <summary>A variant of a prefab file next to it ("Name Variant.prefab"), as the Project panel's Create Prefab Variant; returns its path.</summary>
		public static string CreatePrefabVariant(string prefabPath)
		{
			string path = AssetPathOf(prefabPath);
			if (Prefab.Load(path) == null)
			{
				throw new ArgumentException($"No prefab '{path}'.");
			}

			return Editor.CreatePrefabVariant(path) ?? throw new InvalidOperationException($"No variant of '{path}' was made.");
		}

		/// <summary>Breaks a prefab instance's link to its prefab (<paramref name="completely" />: nested instances too); one undo step.</summary>
		public static void UnpackPrefab(string objectPath, bool completely)
		{
			GameObject go = RequireObject(objectPath);
			TempObjects.RequireEditable(go);
			if (!PrefabUtility.IsPrefabInstanceRoot(go))
			{
				throw new InvalidOperationException($"'{go.Name}' is not the root of a prefab instance.");
			}

			Editor.UnpackPrefab(go, completely ? PrefabUnpackMode.Completely : PrefabUnpackMode.OutermostRoot);
		}

		#endregion

		#region PrivateMethods

		// A path in the project's Assets folder as the commands take it: slashes either way, "Assets/" before it or not.
		private static string AssetPathOf(string path)
		{
			string normalized = (path ?? "").Trim().Replace('\\', '/').Trim('/');
			if (normalized.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
			{
				normalized = normalized.Substring("Assets/".Length);
			}
			else if (string.Equals(normalized, "Assets", StringComparison.OrdinalIgnoreCase))
			{
				normalized = "";
			}

			return normalized;
		}

		private static string FolderOf(string path)
		{
			int slash = path.LastIndexOf('/');
			return slash >= 0 ? path.Substring(0, slash) : "";
		}

		private static void RequireFolder(string folder)
		{
			if (!Directory.Exists(AssetDatabase.ToAbsolute(folder)))
			{
				throw new InvalidOperationException($"The folder '{folder}' does not exist (make it: create-folder {folder}).");
			}
		}

		// Where a move or a copy goes: a folder to go into when it ends with '/' ("Data/", "Assets/" the root) or is a path
		// of an existing folder, else a path, or a name without '/' in the same folder (a file keeps its extension when
		// none is given).
		private static string TargetPath(string from, string to, bool folder)
		{
			string raw = (to ?? "").Trim().Replace('\\', '/');
			bool intoFolder = raw.EndsWith("/", StringComparison.Ordinal);
			string target = AssetPathOf(raw);
			if (target.Length == 0 && !intoFolder)
			{
				throw new ArgumentException("A new path or name is needed (a folder ends with '/': Data/, Assets/ for the root).");
			}

			if (!intoFolder && !raw.Contains('/'))
			{
				target = FolderOf(from).Length > 0 ? FolderOf(from) + "/" + target : target;
			}

			bool existingFolder = Directory.Exists(AssetDatabase.ToAbsolute(target)) && !string.Equals(target, from, StringComparison.OrdinalIgnoreCase);
			if (intoFolder || existingFolder)
			{
				RequireFolder(target);
				return target.Length > 0 ? target + "/" + Path.GetFileName(from) : Path.GetFileName(from);
			}

			if (!folder && !Path.HasExtension(target))
			{
				target += Path.GetExtension(from);
			}

			return target;
		}

		// " 1", " 2", ... before the extension (after a folder's name): the first free one.
		private static string UniquePath(string path, bool folder)
		{
			string extension = folder ? "" : Path.GetExtension(path);
			string stem = path.Substring(0, path.Length - extension.Length);
			for (int i = 1; ; i++)
			{
				string candidate = stem + " " + i + extension;
				string absolute = AssetDatabase.ToAbsolute(candidate);
				if (!File.Exists(absolute) && !Directory.Exists(absolute))
				{
					return candidate;
				}
			}
		}

		// A file and its meta file, the meta's GUID a new one (its import settings kept).
		private static void CopyFile(string from, string to)
		{
			File.Copy(from, to);
			string meta = from + AssetDatabase.MetaExtension;
			if (!File.Exists(meta))
			{
				return;
			}

			string text = File.ReadAllText(meta);
			string guid = AssetDatabase.GetGuid(AssetDatabase.ToAssetPath(from));
			if (!string.IsNullOrEmpty(guid))
			{
				text = text.Replace(guid, Guid.NewGuid().ToString("N"), StringComparison.OrdinalIgnoreCase);
				File.WriteAllText(to + AssetDatabase.MetaExtension, text);
			}
		}

		private static void CopyFolder(string from, string to)
		{
			Directory.CreateDirectory(to);
			foreach (string file in Directory.GetFiles(from))
			{
				if (!file.EndsWith(AssetDatabase.MetaExtension, StringComparison.OrdinalIgnoreCase))
				{
					CopyFile(file, Path.Combine(to, Path.GetFileName(file)));
				}
			}

			foreach (string directory in Directory.GetDirectories(from))
			{
				CopyFolder(directory, Path.Combine(to, Path.GetFileName(directory)));
			}
		}

		// A text file (worth looking into for a GUID): no zero byte in its first 8 KB.
		private static bool IsText(string file)
		{
			try
			{
				using FileStream stream = File.OpenRead(file);
				byte[] head = new byte[Math.Min(8192, stream.Length)];
				int read = stream.Read(head, 0, head.Length);
				return Array.IndexOf(head, (byte)0, 0, read) < 0;
			}
			catch (IOException)
			{
				return false;
			}
			catch (UnauthorizedAccessException)
			{
				return false;
			}
		}

		// A ScriptableObject class by its [CreateAssetMenu] path, its full name or its name (the end of the menu path when
		// that names one class only).
		private static Type ScriptableObjectClass(string name)
		{
			List<Type> types = TypeSelector.ScriptableObjectTypes();
			string MenuOf(Type type)
			{
				CreateAssetMenuAttribute menu = type.GetCustomAttribute<CreateAssetMenuAttribute>(false);
				return menu == null ? null : string.IsNullOrWhiteSpace(menu.menuName) ? type.Name : menu.menuName;
			}

			List<Type> found = types.FindAll(t => string.Equals(MenuOf(t), name, StringComparison.OrdinalIgnoreCase));
			if (found.Count == 0)
			{
				found = types.FindAll(t => t.FullName == name);
			}

			if (found.Count == 0)
			{
				found = types.FindAll(t => t.Name == name);
			}

			if (found.Count == 0)
			{
				found = types.FindAll(t => MenuOf(t) is string menu && menu.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase));
			}

			if (found.Count == 1)
			{
				return found[0];
			}

			if (found.Count > 1)
			{
				throw new ArgumentException($"'{name}' names {found.Count} classes: " + string.Join(", ", found.Select(t => t.FullName)) + " (give the full name).");
			}

			throw new ArgumentException($"No kind of asset or ScriptableObject class '{name}' (list them: asset-types).");
		}

		// A type of asset for find-assets: a ScriptableObject class (as create-asset names one) or a type the asset
		// database loads (Prefab, Material, Texture, ...).
		private static Type AssetType(string name)
		{
			Type type = TypeRegistry.Resolve(name) ?? AllTypes().FirstOrDefault(t => (t.Name == name || t.FullName == name) && AssetDatabase.GetExtensions(t).Length > 0);
			if (type != null && AssetDatabase.GetExtensions(type).Length > 0)
			{
				return type;
			}

			return ScriptableObjectClass(name);
		}

		// A component class by its full name, or by its name when one class of the scripts, the engine or the editor has
		// it ("Holder" for Game.Probe.Holder): what create, add-component and remove-component take.
		internal static Type ComponentType(string name)
		{
			Type type = TypeRegistry.Resolve(name);
			if (type != null && typeof(Behaviour).IsAssignableFrom(type))
			{
				return type;
			}

			List<Type> named = AllTypes().Where(t => t.Name == name && typeof(Behaviour).IsAssignableFrom(t) && !t.IsAbstract).Distinct().ToList();
			return named.Count switch
			{
				1 => named[0],
				0 => throw new ArgumentException("Unknown component type " + name),
				_ => throw new ArgumentException($"'{name}' names {named.Count} component classes: " + string.Join(", ", named.Select(t => t.FullName)) + " (give the full name).")
			};
		}

		private static IEnumerable<Type> AllTypes()
		{
			return TypeRegistry.Assemblies.Concat(new[] { typeof(GameObject).Assembly, typeof(EditorAutomation).Assembly }).Distinct().SelectMany(SafeTypes);
		}

		private static void RequireElement(IList list, int index)
		{
			if (index < 0 || index >= list.Count)
			{
				throw new ArgumentException($"No element {index}: the list has {list.Count}" + (list.Count > 0 ? $" (0..{list.Count - 1})" : ""));
			}
		}

		private static IList Inserted(IList list, Type listType, int index, object element)
		{
			if (!list.IsFixedSize)
			{
				list.Insert(index, element);
				return list;
			}

			Array array = Array.CreateInstance(ElementType(listType), list.Count + 1);
			for (int i = 0, j = 0; i < array.Length; i++)
			{
				array.SetValue(i == index ? element : list[j++], i);
			}

			return array;
		}

		private static IList Removed(IList list, Type listType, int index)
		{
			if (!list.IsFixedSize)
			{
				list.RemoveAt(index);
				return list;
			}

			Array array = Array.CreateInstance(ElementType(listType), list.Count - 1);
			for (int i = 0, j = 0; j < list.Count; j++)
			{
				if (j != index)
				{
					array.SetValue(list[j], i++);
				}
			}

			return array;
		}

		// The list at a field path of a scene object's component or a ScriptableObject asset, changed by `edit` (which
		// returns the list to keep: the same one, or an array's new copy) as one undo step, as SetField does.
		private static void EditList(string objectPath, string listPath, Func<IList, Type, IList> edit)
		{
			if (AssetFieldTarget(objectPath, listPath, out ScriptableObject asset, out string[] assetPath, out int first))
			{
				Editor.Edits.Begin(asset);
				writingAsset = true;
				try
				{
					EditListAt(asset, assetPath, first, edit);
				}
				finally
				{
					writingAsset = false;
				}

				asset.Validate();
				Editor.Edits.RequestCommit();
				Editor.NotifySceneChanged();
				return;
			}

			(Behaviour component, string[] path) = ResolveField(objectPath, listPath);
			TempObjects.RequireEditable(component.gameObject);
			Editor.Edits.Begin(component);
			EditListAt(component, path, 1, edit);
			Editor.Edits.RequestCommit();
			Editor.NotifyChanged(component.gameObject);
		}

		// Down the path to the list (the last name), elements of lists on the way by their index; value types are written
		// back on the way out.
		private static void EditListAt(object target, string[] path, int index, Func<IList, Type, IList> edit)
		{
			if (index >= path.Length)
			{
				throw new ArgumentException("The path names no list: " + string.Join(".", path));
			}

			string name = path[index];
			if (target is IList outer && IsIndex(name, out int element))
			{
				RequireElement(outer, element);
				object item = outer[element] ?? throw new ArgumentException($"Element {element} is null: set it first (new:Class)");
				EditListAt(item, path, index + 1, edit);
				if (item.GetType().IsValueType)
				{
					outer[element] = item;
				}

				return;
			}

			Type type = target.GetType();
			FieldInfo field = FindField(type, name);
			PropertyInfo property = field == null ? type.GetProperty(name, MemberFlags) : null;
			if (field == null && (property == null || property.GetIndexParameters().Length != 0))
			{
				throw new ArgumentException($"{type.Name} has no field or property {name}");
			}

			Type memberType = field?.FieldType ?? property.PropertyType;
			object value = field != null ? field.GetValue(target) : property.GetValue(target);
			if (index == path.Length - 1)
			{
				if (!typeof(IList).IsAssignableFrom(memberType))
				{
					throw new ArgumentException($"{type.Name}.{name} is no list or array ({memberType.Name})");
				}

				IList list = value as IList ?? Resized(null, memberType, 0);
				SetMember(target, field, property, edit(list, memberType), name);
				return;
			}

			if (value == null)
			{
				throw new ArgumentException($"{type.Name}.{name} is null: set it first (null, new:Class or an asset path)");
			}

			EditListAt(value, path, index + 1, edit);
			if (memberType.IsValueType)
			{
				SetMember(target, field, property, value, name);
			}
		}

		#endregion
	}
}
