## Scene navigation: agent types, bakes from 2D colliders, bake obstacles (2026-11-27)

- The ask (a top-down game on the 2D physics): a navmesh workflow with no objects switched on and off for a bake and
  no object made to be the ground; the 2D colliders are the obstacles; one bake makes a navmesh per agent width; and
  obstacles only the bake sees (a cut where agents must not go, without a collider).
- Agent types are project settings (`ProjectSettings.Navigation`, `Navigation/NavigationSettings.cs`: `NavMeshAgentType`
  Id, Name, `Build` (`NavMeshBuildSettings`: radius, height, climb, slope, voxels, tiles)). A scene's navigation is a
  scene setting (`SceneSettings.Navigation`, `Navigation/SceneNavigation.cs`: `SceneNavigationSettings` Geometry,
  Include Layers, Agent Types (empty: all), Auto Bounds + Padding or Center / Size, Default Area, NavMesh). No object
  holds the navmeshes: the bake writes them into an asset next to the scene (`SceneNavMeshAsset`, a ScriptableObject,
  "Scenes/Flight/NavMesh.asset" for "Scenes/Flight.scene", Unity's place; the scene names it, so undo snapshots of the
  scene settings carry a reference, not megabytes, and builds ship it as the scene's dependency, binary), one
  `SceneNavMesh` per agent type (its data and the surface space's turn in the world).
- The scene's own folder, always (2026-12-18, a user's report: a scene copied in the file manager named its original's
  navmesh, and its bakes overwrote the original's): a bake writes only into the scene's own folder
  (`EditorApplication.SceneDataFolder`: "Levels/Mine" for "Levels/Mine.scene"). An asset the scene names elsewhere is
  another scene's: the bake makes (or takes) "Mine/NavMesh.asset" and the scene names that from then on (save it); Clear
  Scene NavMeshes on such a scene only stops naming it, the other scene's file stays as it is. A renamed or moved scene
  takes its folder along (`notes/assets/project-panel-moves.md`), so its navmesh stays its own.
- Registration: `SceneNavigation.Sync(scene)` keeps the scene's navmeshes in the world as its settings name them
  (`NavMesh.World.AddSurface(null, ...)`: a surface without a component); `Scene.StartLifecycle` calls it before the
  components start (agents look in OnEnable), every navigation step and the Scene view's draw call it (a bake, an undo,
  the asset read again), `Scene.Unload` takes them out (`Unregister`). Edit mode too: the Scene view shows them.
- Geometry Render Meshes: the renderers as a `NavMeshSurface` collects them (layers, `NavMeshModifier`). Physics
  Colliders: the ground is the simulation plane over the bounds (two triangles in the surface's space, which is the
  plane's frame: x and z its axes, y off it; identity for XZ); every enabled, non-trigger `Collider2D` on an included
  layer whose object has no rigidbody or a static one (`Moves`: dynamic and kinematic bodies are left out, as are
  NavMesh Agents and Obstacles) is an obstacle. Shapes come from `Collider2D.GetWorldShapes` (new: the shapes in world
  plane coordinates simulated or not, chains as ordered segments, thick edges as capsules), each a convex footprint
  (hull, rounded by its radius: `Navigation/NavMeshShapes.cs`) widened by 0.71 voxel so it covers every voxel it
  touches (the builder marks a voxel by its centre). Joined segments: a capsule each, and a closed run that goes
  counter-clockwise (an outline facing out, Box2D's solid side) is filled by ear clipping; open chains and clockwise
  loops (walls keeping things in) stay walls. `NavMeshModifier`: Ignore From Build leaves the object out; Override Area
  other than Not Walkable makes its colliders an area (exact) instead of an obstacle. A trigger counts only with an
  override: Not Walkable cuts it out like an obstacle (a zone agents keep out of: a landing zone that docks whatever
  enters it), another area marks it.
- Obstacles in the builder: `NavMeshAreaVolume.Obstacle` (new): marked not walkable before the erosion by the agent's
  radius, so agents keep their radius off it as off solid geometry; area volumes stay after it (exact).
- `NavMeshBakeObstacle` (new component, Navigation colour): box or upright cylinder (center, size, radius, height),
  Affected Agent Type (-1 all). Only bakes see it: the scene's (with Physics Colliders its footprint cuts the plane
  whatever its height; it also extends Auto Bounds) and `NavMeshSurface`'s. No collider, nothing at runtime. Drawn in
  the Scene view with the navmesh (`NavMeshDebug.DrawBakeObstacles`, orange). GameObject > Navigation > NavMesh Bake
  Obstacle.
- Editor: Window > Navigation (`Panels/NavigationPanel.cs`): Agent Types (project; add / remove, ids assigned), Bake
  (the scene's settings, a tick per agent type), Bake / Clear, what each navmesh came to, Scene View Shows (one agent
  type or all: `NavMeshDebug.AgentTypeFilter`; navmeshes of several agents overlap). Actions Edit > Navigation > Bake
  Scene NavMeshes / Clear Scene NavMeshes (CLI `action`); `EditorApplication.BakeSceneNavigation` throws while playing
  or for a scene without a file. Clear empties the asset (the file stays). The bake is not undoable (Unity's isn't);
  naming a new asset is a scene edit.
- Fixed on the way: the world linked boundary edges of tiles of any two surfaces, whatever their agent types, so
  navmeshes of two agent types over the same ground were linked wherever their edges met within the link tolerance and
  a large agent's path walked over the small agent's navmesh (seen: a path 2.7 units from a rock with radius 10).
  `NavMeshWorld.ConnectEdge` links within one agent type only.
- Verified (a game's tests, New Frontier `Tests/Core/SceneNavigationTests`: box, circle, capsule, polygon, a closed
  outline filled, a clockwise pen left open, an open wall, a barrier with a gap 4 wide, a dynamic body, a trigger, an
  ignored object, an area collider, a bake obstacle; two agents of radius 1 and 3: middles cut, 0.4 off not walkable,
  2.5 off walkable, 400 random points at least radius - 0.5 from every obstacle, the small agent through the gap, the
  large one not, round the wall's end, the navmeshes gone with the setting). On a level of 196 static colliders (1736
  shapes, 3246 obstacle pieces), radius 3 / voxel 1: 529 tiles in ~300 ms, radius 10: 49 tiles in ~37 ms; random points
  at least 3.3 / 8.9 from every collider, paths at least 2.9 / 8.4 (the polygons' edge error), path queries ~0.1-0.2 ms.
  Not checked: the Navigation window by hand in the GUI editor (built and drawn through the CLI's actions only), a
  scene on the XY plane, Render Meshes bakes beyond the code shared with `NavMeshSurface`.

## Bake obstacle shapes, agent types picked by name (2026-11-29)

- The user: the bake obstacle's "Capsule" was a cylinder, not a capsule; add a horizontal capsule; and check every
  setting, they did not work for the cylinder. What was wrong: the cylinder was made at least as tall as it was wide
  (a `NavMeshObstacle`'s rule), its footprint was the segment between its ends' middles rounded by its radius (a
  stadium: round where a cylinder turned on its side has square corners), the Scene view drew it upright whatever the
  object's rotation, and the inspector showed every field for every shape (Size did nothing for it, Radius / Height
  nothing for the box).
- `NavMeshBakeObstacle.shape` and `NavMeshModifierVolume.shape` are a `NavMeshVolumeShape`
  (`Navigation/NavMeshVolumeShape.cs`): Cylinder (0: along the object's Y, Radius scaled by the larger of X / Z, Height
  by Y, flat ends), Box (1), Capsule (2, new: along the object's X, Radius scaled by the larger of Y / Z, Length by X
  with the round ends included; shorter than twice the radius it is a sphere). Each turns and scales with its object.
  Both components share the geometry (`NavMeshVolumeGeometry`: `Cylinder`, `Capsule`, `Footprint`): the box's eight
  corners; the cylinder's two end circles (segments from the tolerance, 16..128, on a circle 1/cos(pi/n) larger so
  the polygon holds it) seen along the surface's up (upright a circle, lying down a rectangle); the capsule the
  segment between its ends' middles rounded by its radius (exact turned any way). An obstacle widens the outline by
  the voxels' cover, a modifier volume's area is exact. The inspector shows only the shape's settings (`[ShowIf]` /
  `[HideIf]`); the Scene view draws each as it stands (`NavMeshDebug.DrawShape`: turned cylinder rings, the capsule's
  outline in its two planes): bake obstacles orange, modifier volumes in their area's colour (new: they drew nothing),
  only for the selected object's expanded components (the gizmo rule, `notes/physics/gizmos-2d.md`). GameObject > Navigation > NavMesh Bake Obstacle sets Radius 5, Height 4, Length 20
  beside the box's 10 x 4 x 10. The modifier volume's cylinder took its height from Size Y, and its box was only its
  bottom face's four corners: under an object turned on its side (a gate's root lying on its side) that face stood
  upright, a line seen from above, and the box marked nothing (the user: "the modifier volume's box does not work at
  all"); now the outline of all eight corners. It has an Affected Agent Type now (scene bakes and
  `NavMeshSurface` skip it for the others; `TryGetLocalVolume` replaces `ToLocalVolume`).
- Saved data: enums are read by name, so a file's "Capsule" of the old enum (a cylinder) would read as the new
  horizontal capsule. A game had one modifier volume saved (a station's cylinder): its file was changed to "Cylinder"
  with Height = its old Size Y, and its types table. `NavMeshObstacle` keeps Unity's "Capsule" for its upright
  cylinder (carving while the game runs; not changed).
- `[NavAgentType]` / `[NavAgentType("All Agent Types")]` (`Navigation/NavMeshData.cs`, drawn by
  `FieldDrawer.DrawNavAgentType`): an int agent type id picked by name from the project's agent types (with -1 under the
  label when given; an id the project lacks shows as "Agent 7"; Add Agent Type... opens Window > Navigation). On
  `NavMeshAgent.agentTypeId`, `NavMeshSurface.agentTypeId`, the affected agent type of `NavMeshModifier` and
  `NavMeshBakeObstacle`.
- Verified: a game's test (`SceneNavigationTests.BakeObstaclesCutTheirShapeAsEverySettingSays`: a box turned a quarter
  round Y, an upright cylinder with its center off the object's and the object scaled, a cylinder lying down with
  square corners, a capsule along X (walkable where a box's corner would be), a capsule turned along Z, an obstacle for
  the large agent only: 24 points on / off the small agent's navmesh as each setting says;
  `ModifierVolumesMarkTheirShapeAsEverySettingSays`: the same shapes marking an area, a volume for the large agent
  only, a box under a parent turned on its side, 18 points); in a game's level, baked in memory by a temporary probe: a
  box under its stargate's root (turned on its side), a box of size 1 scaled 30 by its transform (Not Walkable: cut) and
  one turned 45 degrees round Y, each marking just its outline; the inspector captured in a batch editor for each shape (only its settings shown) and a
  modifier's "All Agent Types"; the game's station volume read as Cylinder 160 x 20 and its level baked again (polygons
  2,011 / 565 against 2,009 / 564 before). A radius-10 agent's navmesh lies 1.67 over the plane, so the tests sample
  within 3. Not checked: the Scene view's drawing (no view of it captured), the GUI editor by hand.

## NavMesh Bounds Volume: a reach set by hand that grows with the level (2026-11-29)

- The ask: a level's navmesh stopped short of a gate made of renderers only (no collider, so Auto Bounds never saw
  it), and its reach should be settable without setting the bounds again each time the level grows.
- Why the baked area is a rectangle: Auto Bounds are one box along the surface's axes over everything the bake reads
  (the colliders' or the renderers' footprints and the bake obstacles), widened by Padding; with Physics Colliders the
  ground is the plane over that whole box, tiled. Whatever stands outside it, or has no collider, is out of the navmesh.
- `NavMeshBoundsVolume` (new component, Navigation colour; Unreal's NavMesh Bounds Volume; GameObject > Navigation >
  NavMesh Bounds Volume): a box (Center, Size; local, so it turns and scales with its object; added in the editor,
  Reset fits it to the meshes of the object and its children). With Auto Bounds the scene's bake wraps what the scene
  holds widened by Padding and then every enabled volume as it stands (no padding on it: the box is the reach asked
  for); still one box over all, so everything between is baked too. Layers do not apply; with Auto Bounds off the box
  of Center / Size alone is baked. A volume inside a prefab brings its reach wherever the prefab is placed. Only the
  scene's bake reads it (a `NavMeshSurface` keeps its own collection), nothing at runtime. Its gizmo is green (the
  selection's, while expanded: `notes/physics/gizmos-2d.md`). A scene with volumes and no colliders bakes over the volumes.
- Window > Navigation shows the area baked under the asset's path (its size and its x / z range in the surface's space).
- Verified: a game's test (`SceneNavigationTests.AutoBoundsReachEveryBoundsVolumeAsItStands`: a rock in the middle, a
  volume 80 away; without it the volume's middle is off the navmesh, with it the middle, its inside and the space
  between are on it and nothing past its edge, paths of both agents reach it, scaling its object scales the box); a level
  baked with one volume ~430 past its colliders' box: radius 3 / voxel 1 799 tiles (was 610) in 235 ms, radius 10 77
  tiles in 26 ms; both navmeshes reach the volume's corners and stop past it. A radius-10 agent's navmesh lies 1.67 over
  the plane (its voxel height): `SamplePosition` with a radius of 1 misses it. Not checked: the GUI editor by hand (the
  menu item, the drawing, the panel's line), Reset's fit.

## Bounds Shape Outline: the ground wraps what the scene holds; the baked reach kept (2026-12-13)

- The ask (a game's: whatever enters a level from outside should arrive a set distance off its outermost obstacles,
  not at a fixed radius round its middle; "something like a navmesh, only occupancy": the obstacles gathered, an outline
  drawn round them, the arrival that far off its edge; and if the navmesh itself can be generated exactly so and still
  work as before, arrivals land straight on the navigation). The engine stays the navmesh's owner and offers it as a
  bake setting; the game only reads the result.
- `SceneNavigationSettings.BoundsShape` (`NavMeshBoundsShape`, after Auto Bounds; Window > Navigation shows it with Auto
  Bounds and Physics Colliders): Box (default, as before: one box along the surface's axes, the ground fills it) or
  Outline: the convex hull of every footprint the bake reads as what the scene holds (the colliders' obstacle and area
  footprints and the bake obstacles, as Auto Bounds wrap; not the modifier volumes) widened by Padding with round corners
  (`NavMeshShapes.Rounded`, chords within half a voxel of the arcs), then the hull of that and every enabled NavMesh
  Bounds Volume's eight corners as they stand (`NavMeshBoundsVolume.AddCorners`). The ground is that polygon (a fan of
  triangles facing up, `Fan`) and the baked box its bounds: cells outside it have no span, so the erosion takes them
  as walls and the walkable edge lies the agent's radius inside the outline, as at the box's edge. Render Meshes bake a
  box whatever the setting. Per agent type (a bake obstacle for one type widens only that type's outline).
- The outline is convex on purpose: one connected region whatever lies where (an outline following the obstacles, the
  occupancy widened by Padding, splits apart clusters further apart than twice the padding into islands with no path
  between them, and leaves holes in wide clearings).
- `SceneNavMesh.Reach` (and `SceneNavMeshBakeResult.Reach`): the outline of the ground baked, counter-clockwise, (x, z)
  of the surface's space (on the simulation plane its coordinates, as a `Rigidbody2D`'s position): the box's four
  corners, or the outline. Saved in the navmesh asset with each agent type's navmesh (`EditorApplication.BakeSceneNavigation`);
  a navmesh baked before has none (null) until it is baked again. A game reads it from
  `scene.Settings.Navigation.NavMesh.Find(agentTypeId).Reach`, also from a scene loaded and not activated
  (`SceneLoadOperation.Scene`). Window > Navigation adds "an outline of N corners" to the baked area's line.
- Verified: a game's test (`SceneNavigationTests.AnOutlineBakesTheGroundRoundWhatTheSceneHoldsWidenedByPadding`: three
  rocks in a triangle; the box's corner walkable with Box and not with Outline; points 8 off the rocks walkable, 13-14
  off not, for the small agent; the large agent's radius kept off the outline; every outline corner Padding (plus the
  rocks' voxel cover) off the nearest rock, counter-clockwise; paths across; a bounds volume 100 off wrapped as it stands,
  nothing past it); the other navigation tests unchanged. A game's two levels baked with it through the CLI (Window >
  Navigation's Bounds Shape shown with Physics Colliders only, set by `input`): 1,647 polygons in 453 tiles for radius
  3 over a 1,228 x 1,060 outline of 105 corners in 334 ms, 527 in 50 for radius 10; their Scene views captured from
  above (the Scene view's camera has no command: set through `Library/EditorState.json` before the editor starts): the
  navmesh is the rounded outline, both agents' edges inside it. Not checked: the GUI editor by hand, Render Meshes with
  the setting (a box by design). Window > Navigation's Scene View Shows options are not automation elements (its
  combo's selectables), so a capture shows every agent type.

## Carving obstacles: part of the level for a bake, carved before a playing scene's first frame (2026-12-16)

- The ask (a game's): objects of a level that come and go while it runs (things mined out and coming back) must still
  count in the baked reach (Bounds Shape Outline: arrivals land on its edge), but not as baked cuts: they carve their
  holes while the scene runs and leave them when they go.
- A scene bake reads every enabled carving `NavMeshObstacle` on an included layer (`SceneNavigation.CollectCarvingObstacles`)
  as part of what the scene holds: its footprint (box corners, the upright cylinder as 32 sides 1/cos(pi/32) larger,
  widened by the voxels' cover as the colliders' footprints are) joins Auto Bounds' box and the Outline's hull; nothing
  of it is cut. Colliders on the obstacle's own object were already left out of bakes (agents and obstacles); colliders
  elsewhere (a parent holding the colliders, a child the model with the obstacle) need a `NavMeshModifier` with Ignore
  From Build, or they are cut as well as carved.
- A playing scene's start carves its obstacles before the first frame (`Scene.StartLifecycle` after every Awake /
  OnEnable -> `NavMesh.SettleCarving` -> `NavMeshCarver.Settle`): blocking, every tile due rebuilt in one parallel job
  (one snapshot of the shapes) and swapped in, so Start calls, paths, samples and placements see the holes. An obstacle
  that has not moved since it registered (`NeverMoved`) counts as standing still there whatever Carve Only Stationary
  says. Edit mode carves as before, over frames. With the hitch profiler on it logs "navigation: carving settled N ms
  (T tiles rebuilt round O obstacles)".
- `NavMeshObstacleShape.Colliders` (new, after Box): the footprint of the enabled solid 2D colliders on the obstacle's
  object exactly as a scene bake cuts them (`SceneNavigation.Footprint`: polygons, circles, capsules, edges, a closed
  counter-clockwise outline filled), read when it begins to carve (`CarvedFootprint`, world plane coordinates; moves are
  measured by its reach from the pivot), carved as convex polygons widened by the agent's radius
  (`CarveShape.IsPolygon`, `HeightfieldLayer.MarkConvexArea`), `FootprintDepth` 10 off the plane either side. A collider
  changed while it carves is not followed until the obstacle moves or its fields change. The inspector shows each
  shape's fields only. Not used by any game asset yet.
- `NavMeshObstacle.Reset` fits the meshes of the object and its children (a LOD group's levels), as a bounds volume's
  does; it read only a mesh on the object itself (none on a LOD group's root).
- `NavMeshCarver.MarkSurface` marks the tiles of the hole carved (`CarvedMin` / `CarvedMax`), not of the shape as it is now.
- Verified: a game's test (`SceneNavigationTests.ACarvingObstacleStandsInTheOutlineUncutAndCarvesBeforeAPlayingScenesFirstFrame`:
  a box obstacle on a rock's child, the rock's collider ignored: baked uncut, the outline 8 past the box walkable and 14
  past not; a playing scene with the same navmeshes and only the obstacle, Carve Only Stationary on: carved at its
  start, the agent's radius kept off, the hole closed after the obstacle is switched off); the game's suite (949).
  Measured on a game's two levels in a batch editor's play mode (780M machine, 16 threads): 190 box obstacles, 59 tiles
  in 19-31 ms; 600 obstacles, 183 tiles in 75-99 ms (before one job for all: 38-62 and 114-124 ms in jobs of 32 tiles).
  Their outlines baked with the obstacles in place of the colliders lie within 1-2 units of the colliders' outlines.
  Not checked: the GUI editor by hand, the Colliders shape in a level.
- The carver wrote obstacles' transforms (fixed 2026-12-16): every job snapshot each carving box / cylinder obstacle at
  its carved pose by setting its transform's world `position` / `rotation` there and back. Each set goes through the
  parent's inverse, so the local values took float noise at every job (in edit mode too, the carver running there):
  objects under a parent far from the origin drifted most (4e-4 a save cycle at about (-1850, 0, -2700)), and a scene
  saved after them held the drift. The shape is now taken once where the obstacle begins to carve (`CarvedCenter`,
  `CarvedAxisX` / `Z`, `CarvedHalfExtents`, `CarvedRadius`, as the Colliders footprint already was) and the transform is
  never written. A game's test (`SceneNavigationTests.CarvingNeverWritesAnObstaclesTransform`: a box obstacle under a
  turned parent at (-1850, 0, -2716), six rebuilds by another obstacle switched on and off): its local position and
  rotation exactly as set; with the old snapshot it fails (-0.5837222 became -0.58358765). Two levels opened, played,
  carved in edit mode and saved: their files unchanged to the byte.
- A plane bake's navmesh floated a cell height over its ground, and carving missed it (fixed 2026-12-17; a game's
  report: one of a level's two navmeshes visibly lifted, most obstacles not carving it). The bake's bounds start one cell
  under the plane, so the ground lies exactly on a cell boundary; the rasterizer took a span floor(bottom)..ceil(top) at
  least a cell high grown upwards (Recast's ismin + 1), so a flat ground on a boundary got a span one cell above it:
  the floor at 1 for a radius-6 agent (cells 2 x 1), 2.5 for a radius-15 one (5 x 2.5). Obstacles in the plane whose
  top stayed under that floor carved nothing. Now a span's top is the surface's top (ceil) and a span is grown
  downwards (`Heightfield`: ismin = min(floor, ismax - 1)): both navmeshes lie on the plane. (A first attempt that day
  only let the carve markers take the floor's cell under it; reverted.) A game's test
  (`SceneNavigationTests.AFlatObstacleInThePlaneCarvesEveryAgentsNavMesh`: both navmeshes at y 0, a box 0.4 high carving
  both); a game's level baked again and played in a batch editor: both navmeshes at y 0, every carving rock cut in both.

## The navigation step once a frame for the scenes loaded together (2026-12-17)

- `Scene.UpdateScenes` called `NavMesh.Update` once per loaded scene, and each call stepped the shared carver and crowd
  (`NavMesh.Carver`, `NavMesh.Crowd`: one for every scene) with the frame's time: with a DontDestroyOnLoad scene or an
  additive scene loaded, agents moved twice (or N times) as far a frame and carving obstacles became stationary that much
  sooner. Now `NavMesh.Update(scenes, dt)` syncs every started scene's baked navmeshes (`SceneNavigation.Sync`), then
  steps surfaces, carving and the crowd once (the crowd when any of them plays); nothing runs while no scene has started,
  as before. One scene loaded: unchanged. Checked by reading and the build only (no game run).
- A switched-off NavMeshObstacle (or agent) no longer keeps its object's colliders out of a scene bake (2026-12-17):
  only one that is on carves, so only that one stands in for them (`SceneNavigation.IsAgentOrObstacle`).

## Prebaked obstacle layouts and background linking (2026-12-24)

- `SceneNavigation.Build` keeps the original walkable tiles and compressed layers. For each layer touched
  by enabled carving obstacles, `NavMeshCarver.BakeInitialCarves` writes alternate polygons and the exact
  surface-local shape inputs into `NavMeshData.InitialCarves`. A null polygon tile represents full coverage.
  The original format remains readable. Rebuild the scene navigation to add the optional data.
- `ShapesFor` projects boxes, cylinders and collider footprints the same way for both paths. Registration
  order may differ. The carver matches the actual inputs including duplicates and polygon vertices before
  using a cached result. No shapes restores the base. Changed sets use the usual parallel tile jobs.
- A background single-scene load links the base and, if present, the initial layout in isolated worlds.
  They share baked polygons but temporarily hold separate runtime tile and edge lists. The base joins
  before Awake so an agent sees the usual floor. Once components are enabled, the alternate world may
  replace it only if the base was installed into an empty world, its version still matches and the bake,
  agent types and rotations still match. Every prelinked cut is checked even if its obstacle never registered.
  Surface changes during callbacks and additive loads use ordinary registration and per-tile matching.
  `TakePrepared` assigns fresh salts and updates references on links, preserving the live world object
  held by queries and the crowd. Unloaded tiles cannot receive late carver results. Since 2026-12-26 (nightly review)
  a tile whose polygons are the ones it replaces (same surface data and transform at the slot, same tile data) keeps
  the old tile's salt: the cuts' handoff after OnEnable gave every tile a fresh one, so every agent's corridor went
  stale until the crowd's first update (`agent.Raycast` answered "no wall", `agent.Move` did nothing in that frame's
  Start and Update), not only the agents on cut tiles.
- The hitch profiler separates background linking, base registration and settling (including the second
  handoff). It reports checked tiles, reused cuts and actual rebuild requests. The older count labelled
  every dirty tile as rebuilt even when the tile went straight back to its base.
- The alternate world replaces the base only when an enabled obstacle that carves is registered
  (`Prepared.UseInitialCuts`, nightly review 2026-12-26): obstacles that only steer avoidance register with the carver
  too, and with only those the handoff was made for `Settle` to put every cut tile back to its base (and every agent's
  polygon reference went stale with the fresh salts for nothing).
