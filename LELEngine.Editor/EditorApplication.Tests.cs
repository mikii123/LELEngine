using LELEngine.Serialization;

namespace LELEngine.Editor
{
	internal sealed partial class EditorApplication
	{
		// A test run: the edit scene as it was when the run started (Unity's Test Runner runs edit mode tests without the
		// open scenes too). Null: no scene to give back.
		private byte[] testsSnapshot;
		private string testsScenePath;
		private bool testsSceneDirty;
		private ulong[] testsSelection;
		private bool testsLeftScene;
		private bool testsSceneBack;

		/// <summary>
		///     A test run starts: the edit scene is kept as bytes (its path, unsaved changes and selection with it) and every
		///     scene unloads, an empty one in its place, so the tests see nothing of what was open (an open scene's navmeshes,
		///     colliders, lights and cameras answered their queries). <see cref="GiveSceneBackAfterTests" /> loads it again.
		/// </summary>
		internal void LeaveSceneForTests()
		{
			if (testsLeftScene)
			{
				return;
			}

			Edits.Commit();
			Scene scene = Scene;
			testsSnapshot = scene != null ? SceneSerializer.SaveToBytes(scene) : null;
			testsScenePath = scene?.Path;
			testsSceneDirty = SceneDirty;
			testsSelection = CaptureSelection();
			testsLeftScene = true;
			testsSceneBack = false;
			Selected = null;
			ReplaceScene(new Scene("Tests"), false);
		}

		/// <summary>
		///     The run ended: the edit scene comes back at the next editor frame (a run ended by a script reload must not
		///     have it loaded under the old scripts, nor the reload's own snapshot of the empty scene put back over it).
		/// </summary>
		internal void GiveSceneBackAfterTests()
		{
			if (testsLeftScene)
			{
				testsSceneBack = true;
			}
		}

		/// <summary>The project closes during a run: there is no scene to give back.</summary>
		internal void ForgetSceneLeftForTests()
		{
			testsLeftScene = false;
			testsSceneBack = false;
			testsSnapshot = null;
			testsSelection = null;
		}

		// Every editor frame: the scene given back once its run has ended.
		private void UpdateSceneLeftForTests()
		{
			if (!testsSceneBack || Tests.IsRunning)
			{
				return;
			}

			byte[] snapshot = testsSnapshot;
			ulong[] selection = testsSelection;
			ForgetSceneLeftForTests();
			Scene scene = snapshot != null ? SceneSerializer.LoadFromBytes(snapshot) : new Scene("Untitled");
			scene.Path = testsScenePath;
			ReplaceScene(scene, false);
			RestoreSelection(scene, selection);
			SceneDirty = testsSceneDirty;
		}
	}
}
