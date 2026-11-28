## Navigation areas: names and costs, cylinder modifier volumes (2026-11-27)

- The ask (a game: a costly band round a station so ships passing by keep off those manoeuvring at it): Project
  Settings > Navigation > Areas (Unity's Areas tab): `NavigationSettings.Areas`, `NavMeshAreaDefinition` Index (3..31,
  `NavMeshArea.FirstUserArea`), Name, Cost; `NavigationSettings.Apply` makes them live (`NavMesh.AreaNames`,
  `SetAreaCost`; undefined areas back to "User n", cost 1), called by `ProjectSettings.Use`, the undo of a project
  settings edit and the Navigation window (each draw, cheap). Edited in Window > Navigation (Add / Remove; Walkable 1,
  Jump 2, Not Walkable none are the engine's).
- `[NavArea]` (`Navigation/NavMeshData.cs`) on an int field: the inspector picks the area by name with its cost, then
  Add Area... (opens Window > Navigation). On `NavMeshModifier.area`, `NavMeshModifierVolume.area`,
  `NavMeshSurface.defaultArea`, `SceneNavigationSettings.DefaultArea`.
- `NavMeshModifierVolume.shape`: Box (as before) or Capsule, an upright cylinder of `radius` (x the larger of X / Z
  scale) and the box's height. A scene's Physics Colliders bake takes a volume's outline through the plane whatever its
  height (as bake obstacles). Areas are marked after the erosion and only on walkable cells: holes stay holes.
- Verified (a game's `SceneNavigationTests.PathsGoRoundACostlyAreaShipsCanStillFlyInto`: a cylinder of radius 12, the
  path across straight through at cost 1, round it at cost 5, no corner inside, a path into its middle complete).
