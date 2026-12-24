## Physics 2D gizmos in the scene view (2026-11-02)

- `Inspector/Physics2DGizmos.cs` (one instance in `SceneViewPanel`). The user's rule: the selected object draws the gizmo
  of a physics component only while it is expanded in the inspector (as in Unity), and those gizmos edit the component.
  Only the selection's own components: children are not in the inspector, so they draw nothing (they did before).
  Disabled components draw nothing. `InspectorPanel.IsExpanded` / `EditorApplication.IsExpandedInInspector`: the
  panel records each header's state by component id as it draws it (not during a `WindowCapture`, whose fresh ImGui context
  starts every header open), so the answer survives a hidden or closed inspector; never drawn = expanded.
- The same rule for every gizmo (2026-11-29, the user: "a folded component in the inspector must not draw its gizmo;
  fix it everywhere", after the navigation volumes drew for the whole scene, folded or not). Checked in
  `SceneViewPanel.DrawGizmos`: lights, directional lights, volumetric objects, camera shake sources (already did),
  visual effects' bounds (`VisualEffectInspector.DrawGizmos` now takes the editor and checks it), editor scripts'
  `OnSceneGUI` (`EditorExtensions.DrawSceneGUI` skips folded components: a game's custom editors need no check of
  their own), and the navigation components (`NavMeshDebug.DrawComponent`: agents while the crowd moves them,
  obstacles, bake obstacles, modifier and bounds volumes, a surface's bounds) for the selection's enabled, expanded
  components. With Show Navigation the view draws only the navmesh itself (`NavMeshDebug.DrawSurfaces`), an overlay of
  the scene's state, not a gizmo; before, it drew every agent, obstacle and volume in the scene. The Scene view's Nav
  checkbox off draws nothing of the navigation at all, its components' gizmos neither (the user, same day: "it should
  switch the navigation off completely, the gizmos in the scene too"). A game's in-game debug
  (`NavMesh.DrawDebug`) still draws everything (`NavMeshDebug.DrawAll`: no inspector there). Not checked: folding by
  hand in the GUI editor (batch editors cannot click a header).
- Everything draws on the view window's ImGui draw list, not `DebugDraw`: `DebugDraw` is depth tested (outlines hid inside
  meshes) and only reaches the screen with a new render. `DrawCapture` calls `Draw` too, so layout captures show them.
- Outlines are what the physics builds, not the scaled field values: keep them in step with the colliders' `BuildShapes`
  (`MinExtent`, a circle's radius times the larger scale, a capsule computed in world units, so both stay true shapes
  under a non-uniform scale; the edge radius as a dim contour around the box or the lines). `ShapeSpace` is the physics'
  own space: `PlaneBasis.PlanarPose` (no owner: a body's frame changes nothing in the world) and the placement of
  `Physics2DMath.Place`, so a tilted object's shape lies flat in the simulation plane at the object's height, scaled by
  its axes projected on the plane, never in the object's own plane (the first version did that, 2026-11-02: New Frontier's
  asteroids, rotated in 3D with scale (x, y, z) different per axis, drew tilted up to 87 degrees and up to 39% too large
  against r x max(projected X, projected Z), which Box2D's bounds match on all 60). Back by ray / plane intersection, no
  matrix inversion; an edge-on plane or a non-number gives no point, so nothing bad reaches a field.
- Handles: box 4 sides + 4 corners, capsule 4 sides (the opposite side stays: size and offset change, only on the axes the
  handle moves; Alt: around the center; a capsule's long side stops at its width, where the physics would stop it),
  circle 4 radius handles (the center stays), polygon / edge points (a press on a line adds a point and drags it, Ctrl +
  click removes one down to 3 / 2), a diamond at the center of every shape moves the offset. Values are computed from
  the state at the press every frame (`Drag`), so Alt can change during a drag. Joints only show their anchors.
- With the transform gizmo: `Update` runs before `ImGuizmo.Manipulate` and puts one `InvisibleButton` under the mouse when
  a handle is hot: ImGuizmo's `CanActivate` refuses over a hovered item, so a handle on one of its axes takes the press
  and no grey "disabled" gizmo flickers (`ImGuizmo.Enable(false)` would). Exceptions: the diamond and the new-point spot give
  way where `ImGuizmo.IsOver()` (object moves come first; the diamond at the pivot, offset 0, needs Alt). A hot handle
  blocks the click pick; wheel, middle and right mouse work over handles.
- Undo: `Edits.Begin` at the press (again every frame: an undo during the drag ended the edit), `RequestCommit` at the release:
  one step per drag, also for add + drag. During a drag `EditorApplication.MarkEdited` (dirty, prefab stage's "edit settles"
  clock, no new render: collider values show nowhere in the image, and heavy scenes stay smooth); `MarkDirty` at the end
  (`PrefabInspector.OverridesOf` caches by `SceneVersion`).
- `SceneViewPanel.ApplyWorldMatrix` ignores a non-finite matrix: losing the OS window's focus during a transform gizmo drag
  sets ImGui's mouse to -FLT_MAX (`ClearInputMouse`), ImGuizmo's ray and result become NaN and they used to land in
  the Transform (position, rotation, scale; seen once by accident, then every time with `focuslost=`).
- Test hooks: `ldrag=N;anchor;dx,dy|...` (the left button by pixels from where the anchor was at N, press N + 1, release N + 11),
  `altdrag=` (Alt held), `focuslost=N|M`; anchors `gizmo:BoxCollider2D/Right`, `/Top`, `/TopLeft`, `/Center`, `/Point2`,
  `/Line1` (middle of a line). Local +X is on the left of a camera looking along +Z (`Right` is on screen left).
- Verified (scratchpad `GizmoProbe` of session 69059cbb: `GizmoSetup.Run` builds a row of objects, the camera in
  `Library/EditorState.json`): logged values of every handle against the pixels moved, undo after each; a side handle on
  the gizmo's axis leaves the Transform alone, the diamond at the pivot moves the object, with Alt the offset; rotated 30
  degrees + scale (2, 0.5), mirrored, non-uniform circle and capsule, two colliders on one object; collapse / expand one of
  them (click, CLI `click "header:Box Collider 2 D"`); click on a handle keeps the selection, elsewhere picks; wheel and pan
  over handles; project with the XZ plane and a tilted camera; play mode (`collider.bounds` of the live shapes follows,
  stop restores); prefab instance (overrides logged, undo) and prefab stage (Auto Save wrote the file, the instance followed);
  a script reload with the Scene tab hidden (old assembly unloaded); `screenshot Scene` with and without a size;
  New Frontier's `PelicanHull` read only (camera almost on the shape: lines cut at the near plane). Not checked by a
  run: the red colour of a point while Ctrl is held and a hover without a press (no hook holds Ctrl alone).
- Against the physics (scratchpad `GizmoXZ/Assets/Editor/GizmoCheck.cs`, batch `-executeMethod`, XZ plane, a copy of New Frontier's
  Flight scene and 300 random objects: rotations in 3D, scales per axis, negative ones, tilted parents, static and kinematic
  bodies): the real handle positions (`AddHandles` through reflection) in play mode, a step of 0.03 outwards must be outside
  `collider.OverlapPoint`, inwards inside (edges: `ClosestPoint`), and rays must find the same local point: 1706 points and
  3412 rays, none wrong. The first version's formula on the asteroids as a control: 60 of 60 wrong.
- Fixed 2026-12-24 (nightly review): `EditorExtensions.DrawSceneGUI` checked only that a component is expanded, so an
  editor script's `OnSceneGUI` still drew (and edited) a disabled or destroyed component's gizmo; it now skips those as
  the built-in drawers do.
