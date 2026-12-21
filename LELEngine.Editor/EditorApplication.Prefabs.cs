using System;
using System.Collections.Generic;
using System.IO;
using Hexa.NET.ImGui;
using LELEngine.Serialization;
using LELEngine.Mathematics;
using NVector2 = System.Numerics.Vector2;

namespace LELEngine.Editor
{
	/// <summary>A prefab open for editing (prefab mode): its file and how it is saved.</summary>
	internal sealed class PrefabStage
	{
		public string AssetPath;
		public string Name;

		/// <summary>Changes are written to the file as they are made (as in Unity's prefab mode).</summary>
		public bool AutoSave = true;
	}

	/// <summary>What a prefab stage replaced (the scene, or the stage of the prefab it was opened from), restored when it closes.</summary>
	internal sealed class StageFrame
	{
		public PrefabStage Stage;
		public byte[] Snapshot;
		public string Path;
		public string Name;
		public bool Dirty;
		public ulong[] Selection;
		public (List<UndoRecord> undo, List<UndoRecord> redo) Undo;
	}

	internal sealed partial class EditorApplication
	{
		#region PublicFields

		/// <summary>The prefab being edited (prefab mode), or null when the scene is.</summary>
		public PrefabStage Stage => stageFrames.Count > 0 ? stageFrames[stageFrames.Count - 1].Stage : null;

		/// <summary>The open prefab stages, outermost first (the breadcrumb: the scene, then each prefab).</summary>
		public IReadOnlyList<StageFrame> StageFrames => stageFrames;

		/// <summary>The edited prefab's root object (prefab mode), or null.</summary>
		public GameObject StageRoot
		{
			get
			{
				if (Stage == null || Scene == null)
				{
					return null;
				}

				foreach (GameObject root in Scene.GetRootGameObjects())
				{
					if (!root.dead && (root.hideFlags & HideFlags.DontSave) == 0)
					{
						return root;
					}
				}

				return null;
			}
		}

		#endregion

		#region PrivateFields

		private readonly List<StageFrame> stageFrames = new List<StageFrame>();

		/// <summary>The prefab stage's own light (<see cref="AimStageLight" />); gone with the stage's scene.</summary>
		private DirectionalLight stageLight;

		/// <summary>The stage with unsaved changes asks before it closes; what runs after the answer.</summary>
		private bool openStagePopup;

		private Action pendingAfterStage;

		/// <summary>An object dropped on the project panel that is a prefab instance's root: the user picks original or variant.</summary>
		private GameObject pendingPrefabObject;

		private string pendingPrefabFolder;
		private bool openCreatePrefabPopup;
		private double lastEditTime;

		// The edit whose automatic save failed (NaN: none).
		private double autoSaveFailedEdit = double.NaN;
		private readonly List<Action> deferred = new List<Action>();

		#endregion

		#region PublicMethods

		// ---------------------------------------------------------------- prefab mode

		/// <summary>
		///     Opens a prefab for editing in place of the scene (prefab mode): its objects are a scene of their own, prefabs
		///     nested in it (and a variant's base) are instances. The scene comes back when the stage closes. Opening another
		///     prefab from a stage stacks a stage on it (the stage below is saved first).
		/// </summary>
		public void OpenPrefab(string assetPath)
		{
			if (IsPlaying)
			{
				Debug.LogWarning("[Editor] Exit play mode to edit a prefab.");
				return;
			}

			assetPath = assetPath?.Replace('\\', '/');
			if (string.IsNullOrEmpty(assetPath) || !File.Exists(AssetDatabase.ToAbsolute(assetPath)) || Scene == null)
			{
				return;
			}

			int open = stageFrames.FindIndex(frame => string.Equals(frame.Stage.AssetPath, assetPath, StringComparison.OrdinalIgnoreCase));
			if (open >= 0)
			{
				// Already open further down the breadcrumb: go back to it.
				LeaveStagesAbove(open, null);
				return;
			}

			Edits.Commit();
			if (Stage != null && SceneDirty)
			{
				SavePrefabStage();
			}

			Scene stage;
			try
			{
				stage = SceneSerializer.Load(AssetDatabase.ToAbsolute(assetPath));
			}
			catch (Exception e)
			{
				Debug.LogError($"[Editor] Cannot open the prefab {assetPath}: {e.Message}");
				return;
			}

			stageFrames.Add(new StageFrame
			{
				Stage = new PrefabStage { AssetPath = assetPath, Name = Path.GetFileNameWithoutExtension(assetPath), AutoSave = Stage?.AutoSave ?? EditorPreferences.GetToggle("Prefab.AutoSave", true) },
				Snapshot = SceneSerializer.SaveToBytes(Scene),
				Path = Scene.Path,
				Name = Scene.Name,
				Dirty = SceneDirty,
				Selection = CaptureSelection(),
				Undo = Undo.Take()
			});

			stage.Path = null;
			stage.Name = Path.GetFileNameWithoutExtension(assetPath);
			LELEngine.Audio.AudioSystem.StopAll();
			ReplaceScene(stage, false);
			SceneDirty = false;
			Selected = StageRoot;
			if (Selected != null)
			{
				SceneView.FrameObject(Selected);
			}

			Debug.Log("[Editor] Editing prefab " + assetPath);
		}

		/// <summary>
		///     Writes the edited prefab to its file (prefab mode). False when the file could not be written (read-only,
		///     locked): the stage keeps its changes, and whoever was to close it after the save must not.
		/// </summary>
		public bool SavePrefabStage()
		{
			PrefabStage stage = Stage;
			if (stage == null || Scene == null)
			{
				return true;
			}

			Edits.Commit();
			try
			{
				PrefabUtility.SavePrefabScene(Scene, stage.AssetPath);
			}
			catch (Exception e)
			{
				Debug.LogError($"[Editor] Cannot save the prefab {stage.AssetPath}: {e.Message}");
				return false;
			}

			SceneDirty = false;
			NotifyAssetsChanged();
			if (!stage.AutoSave)
			{
				Debug.Log("[Editor] Saved prefab " + stage.AssetPath);
			}

			return true;
		}

		/// <summary>Closes the top prefab stage (asking about unsaved changes when it does not save automatically).</summary>
		public void ClosePrefabStage()
		{
			ConfirmLeaveStage(ClosePrefabStageNow);
		}

		/// <summary>Closes every prefab stage (back to the scene), then runs <paramref name="continuation" />.</summary>
		public void LeaveAllStages(Action continuation)
		{
			LeaveStagesAbove(-1, continuation);
		}

		/// <summary>Goes back to a level of the breadcrumb: -1 the scene, else the stage at that index.</summary>
		public void GoToStage(int index)
		{
			LeaveStagesAbove(index, null);
		}

		/// <summary>The project panel's current folder (where "Save as Prefab" puts new prefabs).</summary>
		public string ProjectFolder => projectPanel.Folder;

		/// <summary>
		///     Runs an action after every panel of the frame is drawn: operations that reload the scene (prefab apply, prefab
		///     mode) chosen in a menu must not replace the objects a panel is still drawing.
		/// </summary>
		public void Defer(Action action)
		{
			if (action != null)
			{
				deferred.Add(action);
			}
		}

		// ---------------------------------------------------------------- prefab operations (undoable)

		/// <summary>
		///     Creates an instance of a prefab file as one undo step (at the scene view's spawn point or under
		///     <paramref name="parent" />, in front of its child <paramref name="before" />, null: after the last) and selects it.
		/// </summary>
		public GameObject InstantiatePrefab(string assetPath, Transform parent = null, Vector3? position = null, Transform before = null)
		{
			Prefab prefab = Prefab.Load(assetPath);
			if (prefab == null || Scene == null)
			{
				return null;
			}

			if (Stage != null && PrefabCache.DependsOn(assetPath, Stage.AssetPath))
			{
				Debug.LogError($"[Editor] '{prefab.name}' cannot go into the prefab '{Stage.Name}': it contains it (a prefab cannot contain itself).");
				return null;
			}

			parent ??= StageRoot?.transform;
			Transform place = before != null ? ResolvePlace(parent, before, new List<GameObject>(), reason => Debug.LogWarning("[Editor] " + reason)) : null;
			GameObject root = null;
			RecordStructural("Instantiate " + prefab.name, () =>
			{
				root = prefab.Instantiate(Scene, parent);
				if (root != null && parent == null)
				{
					root.transform.position = position ?? SceneView.DefaultSpawnPoint();
				}
				else if (root != null && position.HasValue)
				{
					root.transform.position = position.Value;
				}

				if (root != null && place != null)
				{
					PlaceBefore(root.transform, place);
				}

				Selected = root;
			});
			return root;
		}

		/// <summary>
		///     A prefab or model file's instance for a drag over the Scene view (Unity's drag preview): made outside the undo
		///     history, not selected, the scene not marked changed, in prefab mode under the prefab's root; the drop replaces it
		///     with the real instance (<see cref="InstantiatePrefab" />, <see cref="InstantiateModel" />), anything else destroys
		///     it. Null when the file cannot go into the scene (a prefab into itself, a model that does not import).
		/// </summary>
		internal GameObject InstantiatePreview(string assetPath)
		{
			if (Scene == null || assetPath == null)
			{
				return null;
			}

			Transform parent = StageRoot?.transform;
			try
			{
				if (ModelAssets.IsModelFile(assetPath))
				{
					return ModelAssets.Load(assetPath)?.Instantiate(Scene, parent);
				}

				if (Stage != null && PrefabCache.DependsOn(assetPath, Stage.AssetPath))
				{
					// A prefab cannot contain itself: the drop says so.
					return null;
				}

				return Prefab.Load(assetPath)?.Instantiate(Scene, parent);
			}
			catch (Exception e)
			{
				Debug.LogError($"[Editor] Cannot show {assetPath} in the scene: {e.Message}");
				return null;
			}
		}

		/// <summary>
		///     Saves a scene object (with its descendants) as a prefab in a project folder; the object becomes its instance.
		///     A prefab instance's root asks whether the new prefab is an original or a variant of its prefab
		///     (<paramref name="variant" /> null), as in Unity. Returns the prefab's path; null when none was made (yet: the
		///     question is open).
		/// </summary>
		public string CreatePrefab(GameObject go, string folder, bool? variant = null)
		{
			if (go == null || go.dead || Scene == null)
			{
				return null;
			}

			if (go.prefabInstance != null && go.prefabInstance.Root != go)
			{
				Debug.LogError($"[Editor] '{go.Name}' is part of the prefab instance '{go.prefabInstance.Root?.Name}': unpack it first (or drag its root).");
				return null;
			}

			if (variant == null && PrefabUtility.IsPrefabInstanceRoot(go) && !go.prefabInstance.IsMissing)
			{
				pendingPrefabObject = go;
				pendingPrefabFolder = folder;
				openCreatePrefabPopup = true;
				return null;
			}

			if (Stage != null && go == StageRoot)
			{
				Debug.LogError("[Editor] The edited prefab's root cannot be saved as another prefab here; create a variant of the prefab instead.");
				return null;
			}

			string path = UniqueAssetPath(CombineAsset(folder, SafeFileName(go.Name) + Prefab.Extension));
			bool asVariant = variant == true;
			RecordPrefabFiles((asVariant ? "Create Prefab Variant " : "Create Prefab ") + Path.GetFileNameWithoutExtension(path), new[] { path }, () =>
			{
				// An original: the root unpacked until it is no instance's root. An instance of a variant unpacked once is an
				// instance of the variant's base (its root's origin), and saved so it became a variant of that base. Nested
				// prefabs under the root stay nested.
				while (!asVariant && PrefabUtility.IsPrefabInstanceRoot(go))
				{
					PrefabInstance unpacked = go.prefabInstance;
					PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.OutermostRoot);
					if (go.prefabInstance == unpacked)
					{
						break;
					}
				}

				PrefabUtility.SaveAsPrefabAsset(go, path);
			});
			projectPanel.Ping(path);
			Debug.Log($"[Editor] Created {(asVariant ? "prefab variant" : "prefab")} {path}");
			return path;
		}

		/// <summary>Creates a variant of a prefab file next to it (one undo step).</summary>
		public string CreatePrefabVariant(string baseAssetPath)
		{
			Prefab basePrefab = Prefab.Load(baseAssetPath);
			if (basePrefab == null)
			{
				return null;
			}

			string folder = Path.GetDirectoryName(baseAssetPath)?.Replace('\\', '/') ?? "";
			string path = UniqueAssetPath(CombineAsset(folder, basePrefab.name + " Variant" + Prefab.Extension));
			RecordPrefabFiles("Create Prefab Variant " + Path.GetFileNameWithoutExtension(path), new[] { path }, () => PrefabUtility.CreateVariant(basePrefab, path));
			SelectAsset(path);
			projectPanel.Ping(path);
			return path;
		}

		/// <summary>Creates an empty prefab (a root with a Transform) in a folder.</summary>
		public string CreateEmptyPrefab(string folder, string name)
		{
			string path = UniqueAssetPath(CombineAsset(folder, SafeFileName(name) + Prefab.Extension));
			var scene = new Scene("Prefab");
			GameObject root = scene.CreateGameObject(Path.GetFileNameWithoutExtension(path));
			RecordPrefabFiles("Create Prefab " + root.Name, new[] { path }, () => PrefabUtility.SaveAsPrefabAsset(root, path, false));
			return path;
		}

		/// <summary>
		///     Drops every prefab instance's unused overrides in the open scene (what names a part its prefab lost), one undo
		///     step; logs the number. With none to drop the scene stays as it is: no undo step, not marked changed.
		/// </summary>
		public int RemoveUnusedOverridesInScene()
		{
			int count = 0;
			if (Scene == null)
			{
				return 0;
			}

			foreach (GameObject go in Scene.GameObjects)
			{
				PrefabInstance instance = go.prefabInstance;
				if (instance != null && instance.Root == go)
				{
					count += instance.UnusedModifications.Count;
				}
			}

			if (count == 0)
			{
				Debug.Log("[Prefab] 0 unused overrides removed");
				return 0;
			}

			count = 0;
			RecordStructural("Remove Unused Overrides", () =>
			{
				foreach (GameObject go in new List<GameObject>(Scene.GameObjects))
				{
					count += PrefabUtility.RemoveUnusedOverrides(go);
				}
			});
			Debug.Log($"[Prefab] {count} unused overrides removed");
			return count;
		}

		/// <summary>Breaks an instance's link to its prefab (one undo step).</summary>
		public void UnpackPrefab(GameObject root, PrefabUnpackMode mode)
		{
			if (!PrefabUtility.IsPrefabInstanceRoot(root))
			{
				return;
			}

			RecordStructural((mode == PrefabUnpackMode.Completely ? "Unpack Completely " : "Unpack ") + root.Name, () => PrefabUtility.UnpackPrefabInstance(root, mode));
		}

		/// <summary>
		///     Runs an operation that writes prefab files as one undo step: the files (and their meta files) before and
		///     after, the scene before and after; then the scene is loaded again so every instance shows the files' state.
		/// </summary>
		public void RecordPrefabFiles(string name, IEnumerable<string> prefabPaths, Action operation)
		{
			if (Scene == null)
			{
				return;
			}

			Edits.Commit();
			var record = new PrefabFilesRecord { Name = name, SceneBefore = SceneSerializer.SaveToBytes(Scene), SelectionBefore = CaptureSelection() };
			var files = new List<string>();
			foreach (string path in prefabPaths)
			{
				if (path != null)
				{
					files.Add(path);
					files.Add(path + AssetDatabase.MetaExtension);
				}
			}

			var before = new List<byte[]>();
			foreach (string path in files)
			{
				before.Add(ReadIfExists(path));
			}

			try
			{
				operation();
			}
			catch (Exception e)
			{
				Debug.LogError("[Editor] " + name + " failed: " + e.Message);
				Debug.LogException(e);
			}

			record.SceneAfter = SceneSerializer.SaveToBytes(Scene);
			record.SelectionAfter = CaptureSelection();
			for (int i = 0; i < files.Count; i++)
			{
				record.Files.Add((files[i], before[i], ReadIfExists(files[i])));
			}

			var prefabs = new List<string>(prefabPaths);
			PrefabCache.Invalidate(prefabs);
			RestoreSnapshot(record.SceneAfter, record.SelectionAfter);
			Undo.Push(record);
			NotifyAssetsChanged();
		}

		#endregion

		#region PrivateMethods

		private void RunDeferred()
		{
			if (deferred.Count == 0)
			{
				return;
			}

			var actions = new List<Action>(deferred);
			deferred.Clear();
			foreach (Action action in actions)
			{
				try
				{
					action();
				}
				catch (Exception e)
				{
					Debug.LogException(e);
				}
			}
		}

		private void ClosePrefabStageNow()
		{
			if (stageFrames.Count == 0)
			{
				return;
			}

			StageFrame frame = stageFrames[stageFrames.Count - 1];
			stageFrames.RemoveAt(stageFrames.Count - 1);
			Edits.Cancel();
			LELEngine.Audio.AudioSystem.StopAll();
			Scene restored = SceneSerializer.LoadFromBytes(frame.Snapshot, frame.Name);
			restored.Path = frame.Path;
			restored.Name = frame.Name;
			ReplaceScene(restored, false);
			SceneDirty = frame.Dirty;
			Undo.Restore(frame.Undo);
			RestoreSelection(restored, frame.Selection);
			if (Selected != null)
			{
				hierarchy.Ping(Selected);
			}
		}

		/// <summary>Closes the stages above index <paramref name="keep" /> (-1: all), saving or asking as each one needs.</summary>
		private void LeaveStagesAbove(int keep, Action continuation)
		{
			if (stageFrames.Count - 1 <= keep)
			{
				continuation?.Invoke();
				return;
			}

			ConfirmLeaveStage(() =>
			{
				ClosePrefabStageNow();
				LeaveStagesAbove(keep, continuation);
			});
		}

		/// <summary>Runs <paramref name="continuation" /> once the top stage's changes are saved (automatically, or as the user answers).</summary>
		private void ConfirmLeaveStage(Action continuation)
		{
			if (Stage == null)
			{
				continuation();
				return;
			}

			if (!SceneDirty)
			{
				continuation();
				return;
			}

			// Auto Save leaves once saved; a file that cannot be written asks, as without Auto Save (Don't Save drops the
			// changes, Cancel stays): closed after a failed save, the stage's edits were gone without a word.
			if (Stage.AutoSave && SavePrefabStage())
			{
				continuation();
				return;
			}

			pendingAfterStage = continuation;
			openStagePopup = true;
		}

		/// <summary>Prefab mode, every frame: automatic saving once an edit settles (no button held, nothing being typed).</summary>
		/// <summary>
		///     Lights the prefab stage with a light of its own: a directional light shining along the scene view's view (a
		///     headlight), so the prefab is lit from wherever it is looked at. A stage is a scene of the prefab's objects
		///     alone, with no light; it showed only what glows. The light is hidden, never saved (the prefab's file and the
		///     undo snapshots leave DontSave objects out, and the stage's root is its first saved root) and not editable,
		///     and is made again when an undo replaced the stage's scene. It casts no shadows (they fall behind what it
		///     lights, out of sight), stays out of the GI (it turns with every camera move: the GI would never settle) and
		///     out of volumetric objects (their light transport would be worked out again on every move). Called by the
		///     scene view right before it renders.
		/// </summary>
		internal void AimStageLight(Quaternion viewRotation)
		{
			if (Stage == null || Scene == null)
			{
				return;
			}

			if (stageLight == null || stageLight.IsDestroyed || stageLight.gameObject.scene != Scene)
			{
				GameObject lightObject = Scene.CreateGameObject("Prefab Stage Light");
				lightObject.hideFlags = HideFlags.HideAndDontSave | HideFlags.NotEditable;
				stageLight = lightObject.AddComponent<DirectionalLight>();
				stageLight.CastShadows = false;
				stageLight.AffectsGI = false;
				stageLight.AffectsVolumes = false;
			}

			stageLight.transform.rotation = viewRotation;
		}

		private void UpdatePrefabStage()
		{
			PrefabStage stage = Stage;
			if (stage == null || !stage.AutoSave || !SceneDirty || IsPlaying)
			{
				return;
			}

			ImGuiIOPtr io = ImGui.GetIO();
			// A save that failed is tried again after the next edit, not every frame (an error a frame in the console).
			if (ImGui.IsAnyItemActive() || io.MouseDown[0] || io.MouseDown[1] || Time.timeD - lastEditTime < 0.35 || lastEditTime == autoSaveFailedEdit)
			{
				return;
			}

			if (!SavePrefabStage())
			{
				autoSaveFailedEdit = lastEditTime;
			}
		}

		/// <summary>Prefab files changed outside the editor (git, a text editor): the instances of the scene follow.</summary>
		private void RefreshPrefabsIfChanged()
		{
			List<string> changed = PrefabCache.ReloadChanged();
			if (changed.Count == 0 || Scene == null || IsPlaying)
			{
				return;
			}

			bool used = false;
			foreach (GameObject go in Scene.GameObjects)
			{
				PrefabInstance instance = go.prefabInstance;
				if (instance != null && instance.Root == go)
				{
					foreach (string path in changed)
					{
						if (PrefabCache.DependsOn(instance.PrefabPath, path))
						{
							used = true;
							break;
						}
					}
				}

				if (used)
				{
					break;
				}
			}

			if (used)
			{
				bool dirty = SceneDirty;
				ReloadScene(() => { });
				SceneDirty = dirty;
				Debug.Log("[Editor] Prefabs changed on disk: " + string.Join(", ", changed) + "; their instances were rebuilt");
			}
		}

		private void DrawPrefabModals()
		{
			if (openStagePopup)
			{
				ImGui.OpenPopup("Unsaved prefab");
				openStagePopup = false;
			}

			if (openCreatePrefabPopup)
			{
				ImGui.OpenPopup("Create Prefab");
				openCreatePrefabPopup = false;
			}

			ImGui.SetNextWindowPos(EditorGui.ViewportCenter(), ImGuiCond.Appearing, new NVector2(0.5f, 0.5f));
			if (ImGui.BeginPopupModal("Unsaved prefab", ImGuiWindowFlags.AlwaysAutoResize))
			{
				ImGui.Text($"The prefab '{Stage?.Name}' has unsaved changes.");
				ImGui.Spacing();
				if (EditorGui.Button("Save", new NVector2(110, 0)))
				{
					ImGui.CloseCurrentPopup();
					Action next = pendingAfterStage;
					pendingAfterStage = null;
					// Not saved (the error is in the console): the stage stays open with its changes.
					if (SavePrefabStage())
					{
						next?.Invoke();
					}
				}

				ImGui.SameLine();
				if (EditorGui.Button("Don't save", new NVector2(110, 0)))
				{
					ImGui.CloseCurrentPopup();
					SceneDirty = false;
					Action next = pendingAfterStage;
					pendingAfterStage = null;
					next?.Invoke();
				}

				ImGui.SameLine();
				if (EditorGui.Button("Cancel", new NVector2(110, 0)))
				{
					ImGui.CloseCurrentPopup();
					pendingAfterStage = null;
				}

				ImGui.EndPopup();
			}

			ImGui.SetNextWindowPos(EditorGui.ViewportCenter(), ImGuiCond.Appearing, new NVector2(0.5f, 0.5f));
			if (ImGui.BeginPopupModal("Create Prefab", ImGuiWindowFlags.AlwaysAutoResize))
			{
				GameObject go = pendingPrefabObject;
				if (go == null || go.dead)
				{
					ImGui.CloseCurrentPopup();
				}
				else
				{
					ImGui.Text($"'{go.Name}' is an instance of the prefab '{go.prefabInstance?.Prefab?.name}'.");
					ImGui.Text("Create a new original prefab, or a variant of that prefab?");
					ImGui.Spacing();
					if (EditorGui.Button("Original Prefab", new NVector2(140, 0)))
					{
						ImGui.CloseCurrentPopup();
						string folder = pendingPrefabFolder;
						Defer(() => CreatePrefab(go, folder, false));
						pendingPrefabObject = null;
					}

					TestAnchors.RecordItem("button:OriginalPrefab");

					if (ImGui.IsItemHovered())
					{
						EditorGui.SetTooltip("A prefab of its own: the instance is unpacked first (prefabs nested in it stay nested).");
					}

					ImGui.SameLine();
					if (EditorGui.Button("Prefab Variant", new NVector2(140, 0)))
					{
						ImGui.CloseCurrentPopup();
						string folder = pendingPrefabFolder;
						Defer(() => CreatePrefab(go, folder, true));
						pendingPrefabObject = null;
					}

					TestAnchors.RecordItem("button:PrefabVariant");

					if (ImGui.IsItemHovered())
					{
						EditorGui.SetTooltip("Keeps everything of its prefab and stores only what this instance changes (its overrides).");
					}

					ImGui.SameLine();
					if (EditorGui.Button("Cancel", new NVector2(100, 0)))
					{
						ImGui.CloseCurrentPopup();
						pendingPrefabObject = null;
					}
				}

				ImGui.EndPopup();
			}
		}

		private static byte[] ReadIfExists(string assetPath)
		{
			string file = AssetDatabase.ToAbsolute(assetPath);
			return File.Exists(file) ? File.ReadAllBytes(file) : null;
		}

		private static string CombineAsset(string folder, string file)
		{
			return string.IsNullOrEmpty(folder) ? file : folder.TrimEnd('/') + "/" + file;
		}

		/// <summary>The path, or with " 1", " 2"... before the extension when a file has it.</summary>
		private static string UniqueAssetPath(string assetPath)
		{
			if (!File.Exists(AssetDatabase.ToAbsolute(assetPath)))
			{
				return assetPath;
			}

			string extension = Path.GetExtension(assetPath);
			string stem = assetPath.Substring(0, assetPath.Length - extension.Length);
			for (int i = 1; ; i++)
			{
				string candidate = stem + " " + i + extension;
				if (!File.Exists(AssetDatabase.ToAbsolute(candidate)))
				{
					return candidate;
				}
			}
		}

		private static string SafeFileName(string name)
		{
			foreach (char c in Path.GetInvalidFileNameChars())
			{
				name = name.Replace(c, '_');
			}

			return string.IsNullOrWhiteSpace(name) ? "Prefab" : name.Trim();
		}

		#endregion
	}
}
