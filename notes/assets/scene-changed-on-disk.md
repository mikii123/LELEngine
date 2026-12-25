## Scene changed on disk: reload, merge, conflicts (2026-10-31)

- The user's ask: like Unity, the editor follows the open scene's file changed outside it; when the outside changes
  do not collide with the unsaved ones it merges them on its own, else a popup lets the user decide.
- `LELEngine/Serialization/SceneMerge.cs` (public, no types loaded): `SceneMerge.Merge(mineBase, mine, theirsBase,
  theirs, resolve, instanceObjects)` on `SceneDocument`s. The editor's changes are mineBase -> mine (both written from
  live scenes by the same scripts, so a field the scripts gained or lost is no change), the file's are theirsBase ->
  theirs (both file bytes); the result is theirs with the editor's changes on top. Granularity: scene name; settings
  and component data property by property, nested `SerializedNode`s of the same class recursively (a property one side
  lacks compares as the class default, `GenericValues.DefaultProperty`); lists, dictionaries, references and assets
  are one value; GameObject name / active / parent / layer / hide flags; components by id (added, removed, order);
  prefab instances: prefab, parent, each `PropertyModification` (by target + `FullPath`), removed objects / components
  as sets, added components like components; entries by id (added on either side kept; a deletion takes its subtree,
  and a change inside a subtree the other side deleted is ONE conflict "deleted" for the whole subtree); sibling
  order (`MergeOrder`: mine's order when only mine reordered, both reordered differently = conflict; keys only one
  side has go after the key they follow there). Entries are written parents first (`Arrange`: each under the entry
  that owns its parent: an object entry, or the prefab instance holding that object, found through
  `instanceObjects` (default: `PrefabCache` ids combined with `PrefabIds.Combine`), fallback the last instance before
  it). Conflicts (`SceneMergeConflict`: Key, object, component, What, Mine, Theirs) go to `resolve` (null: the file's
  value) and are listed; `MineKept` = 0 means the result is the file.
- `SetSiblingIndex` does nothing on a root object (root order is the scene's object order): test sibling order
  under a parent.
- Editor (`EditorApplication.SceneMerge.cs`): `sceneFileBase` = the file bytes last read (`OpenSceneNow` reads the
  bytes itself) or written (`SaveSceneTo` reads them back). `CheckSceneOnDisk` (after an asset refresh; the edit
  scene's path also in play and prefab mode) notes a new `FileStamp`; `ReloadSceneIfChangedOnDisk` waits for play
  mode, prefab mode, `Scripts.IsIdle` and a pending merge, skips identical bytes, reloads a clean scene
  (`ReloadSceneFromDisk`), else merges: mineBase = `NormalizedScene(sceneFileBase)` (a temporary scene loaded and
  written by the current scripts, then `Unload()`: no callbacks, nothing was awake), mine = `SaveToBytes(Scene)`. No
  conflicts: `ApplyMerge` (loads the merged document as binary, or the file itself when `MineKept` = 0; one
  `SceneSnapshotRecord` "Merge Changes From Disk", so undo gives back the scene as it was; dirty when `MineKept` > 0;
  the file read becomes the base). Conflicts: `pendingMerge` + "Scene changed on disk" popup (`DrawSceneMergeModal`:
  table Object / Value / Here / On disk / Keep with `radio:Here` / `radio:Disk` per row, Keep all mine / from disk,
  Merge, Reload from disk, Keep mine (the file's bytes become the base, the scene stays dirty)). Batch mode has nobody
  to ask: conflicts keep the editor's values and are logged as warnings.
- Script reloads (`ReloadSceneAround`): an edit scene with a file is rebuilt from the file (`RebuildFromFile`) instead
  of the in-memory snapshot: clean = the file; dirty = the same merge, mineBase normalized by the OLD scripts before
  the swap (mine is the snapshot, also old scripts), so the unsaved changes are measured consistently and everything
  else comes from the file read by the new scripts. Fixes: a field renamed in the scene file and then in the script
  (the file reloaded first with the old scripts dropped it; the snapshot carried the loss over the reload).
  Conflicts at that point (the file changed too) load the snapshot and open the popup.
- Verified: batch probe (scratchpad `MergeProbe`, `-executeMethod MergeProbe.Run`, 31 checks: fields, nested
  objects, conflicts and resolutions, lists, transform and header, references, objects added on both sides,
  deletions, delete / change conflicts both ways with subtrees, reparenting, parent conflict, child order with and
  without conflict, components added / removed / removal conflict, a prefab instance's overrides from both sides, an
  object added under an instance's child, an override conflict, an instance reparented). GUI editor (CLI `set`, the
  file edited by PowerShell, `get`, `click radio:Disk`, `click button:Merge`, `undo` / `redo`): auto-merge keeping
  the scene dirty, the popup, the editor's own saves not merging, a field renamed in the file then in the script
  (clean: 5 kept, was 1 before; dirty: kept with the unsaved change), a change on disk during play merged after Stop.
  Not verified: the prefab-mode wait, batch-mode conflicts.
- Fixed 2026-12-25 (nightly review): when the open scene's file could not be read at the moment of the reload (its
  writer still held it open past the watcher's half second), `ReloadSceneIfChangedOnDisk` gave up and waited for the
  next write, but `CheckSceneOnDisk` had taken the new file's stamp already: with no further write the change was lost
  and the editor's next save went over it. The read is tried again every half second while the file is there.
