## SceneAsset: a field referencing a scene (2026-12-12)

- The ask: a game's data named its scenes by a path string; a field should reference the scene file instead (as Unity's
  SceneAsset), so a renamed or moved scene is still found.
- `LELEngine/Assets/SceneAsset.cs`: a `.scene` file as an asset (`IAsset`), registered for the extension
  (`AssetDatabase.RegisterAssetType`; the loader gives null for a file that does not exist). It holds the path only
  (`AssetPath`, `Name`): nothing of the scene is read; one object per path. A field of the type serializes as any asset
  (guid and path), the inspector draws it as an asset field (a scene dragged from the Project panel, the picker), the
  automation's `set` takes its path. Load the scene by its `AssetPath`.
- What registering `.scene` touches: `GetAssetType` of a scene file is `SceneAsset` now (it was null). The Project
  panel opens scenes before asking it (`OpenAsset`), a prefab's preload of its references loads a SceneAsset for a
  scene field (no reading), `BuildDependencies` follows a referenced scene as a dependency (the scenes a game names are
  build scenes anyway).
- Verified in a batch editor on a game project: two ScriptableObjects' scene fields set through the automation, their
  files holding guid and path, `get` printing them, a missing scene's path refused; the game's jump tests pass on it.
  Not checked: the inspector's drag and drop of a scene (the asset field's general path), a built player loading a
  reference (the guid's path, else the path hint).

## Scene overlays (SceneOverlay, 2026-12-12)

- The ask (the same game): the Scene view should show a scene's data that no object holds (a game's star system: its
  reach and middle). Gizmos are the selected object's components' only (the editor rule); this is an overlay of the
  scene's state, as the navmesh's.
- `LELEngine.Editor/Extensions/SceneOverlay.cs`: an editor script class deriving from it (a public constructor without
  parameters) is made at every script load (`EditorExtensions.OnDomainLoaded`, dropped at unload) and asked by
  `SceneViewPanel.DrawGizmos` every frame the view renders, whatever is selected (`DrawSceneOverlays`, guarded as the
  other callbacks): `OnSceneGUI(Scene)` queues lines through `DebugDraw`. The view renders on demand: an overlay whose
  data changes shows it at the next render.
