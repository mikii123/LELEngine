## Dropping prefabs and models into the Scene view; where new objects go (2026-12-18)

- The user's ask: an asset dragged into the Scene view loads at once and shows under the mouse as soon as the drag
  comes over the view (Unity's drag preview).
- `SceneViewPanel.UpdateDragPreview`: the view's image accepts the Project panel's payload before delivery; for a prefab
  or a model the first frame over the view makes its instance (`EditorApplication.InstantiatePreview`: no undo step,
  not selected, the scene not marked changed, in prefab mode under the prefab's root, a prefab into itself refused), and
  every mouse move puts it at `DropPoint`: the surface under the mouse (`Pick` leaves the preview and what is under it
  out, else it climbed towards the camera over its own surface), else the ground plane y = 0, else along the ray at the
  view's focus depth, then the editor scripts' placement. The drag's tooltip and the target's frame are left out for
  these (the object shows itself). The drop destroys the preview first and makes the real instance where it stood with
  `InstantiatePrefab` / `InstantiateModel` (one undo step whose scene before has no preview; a model now goes where the
  mouse points too, it went to the spawn point before); leaving the view, dropping elsewhere, cancelling, the view
  hidden or closed: `EndDragPreview` destroys it. Materials and scenes drop as before.
- `ObjectPlacement` (public, editor scripts): a class deriving from it is made at each script load and asked for every
  new object the Scene view places, with the ray (the mouse's for drops and the preview, the view's middle for the
  GameObject menu and files dropped into the Hierarchy: `DefaultSpawnPoint`) and the editor's own point; the first that
  returns true decides (`EditorExtensions.PlaceNewObject`). Not for objects made under a parent nor for copies.
- Verified in the GUI editor on New Frontier with real mouse input (scratchpad `gui/` of session 371535107490; the game's
  placement on the game plane): the preview appeared in the Hierarchy and the view while held, followed the mouse
  ((362, 0, 62) -> (232, 0, -577)), the drop left one instance there, selected, undo removed it and redo brought it back;
  a drag released over the Project panel left nothing and the scene unchanged; with the game's placement off the
  preview sat on another asteroid's surface; captures of the view at two mouse places. In batch: the GameObject menu's
  object at the game plane along the view's middle with the placement on, 6 units before the camera with it off.
