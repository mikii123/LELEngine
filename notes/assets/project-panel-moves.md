## Project panel, asset moves, model import (2026-10-22)

- `AssetDatabase.MoveAsset(from, to)` renames / moves a file (with its meta) or a folder (case-only renames through a
  temporary name), rebuilds the index and calls `InternalStorage.AssetMoved`, which re-keys every path-keyed cache
  (materials, shaders, textures and sprites, models and meshes, prefabs and resolved prefabs, ScriptableObjects, physics
  materials, audio clips and projects, UI sheets / documents / fonts, VFX graphs) and sets the loaded objects'
  `AssetPath` (setters made internal): loaded assets keep their identity and save to the new path. `MovedPath` maps a
  path. `EditorApplication.MoveAsset` also moves the scene path, prefab stages, the selection, the inspector lock,
  Project.json scene lists and the project settings' input configuration path; not in play mode.
- A scene is named by its file (2026-12-18, the user: a scene renamed in the Project panel went on showing its old name,
  "dlaczego scena trzyma w środku swoją nazwę? ... niech używa nazwy pliku"): `Scene.Name` is the file's name from
  `Path` (renamed or moved with it at once, the hierarchy's header too); only a scene with no file has its own
  ("Untitled", one built in code). Scene files keep no "name" any more (`SceneSerializer`'s JSON writer, `WriteDocument`
  and the merge of a file changed on disk leave it out); a file from before keeps its until it is saved, read only when
  nothing else names the scene. A build's binary scene still has the slot (the format), filled with the file's name. A
  prefab's "name" is its root object's and stays. Verified in the GUI editor: a copy of a scene whose file said
  "Kestrel" opened as "NameTest", showed "NameTestRenamed" as soon as it was renamed, saved without a name.
- A scene takes its own folder along (2026-12-18): renaming or moving "Mine.scene" moves "Mine/" next to it (its navmesh,
  what tools made for the scene: `SceneDataFolder`) to the new name's folder, unless that one is there already (a
  warning; the scene moves anyway). One log line names both. Editor scripts move assets the same way through
  `EditorUtility.MoveAsset` (the editor following, as the panel's rename does).
- Delete (2026-11-21; before, assets could only be deleted outside the editor): `AssetDatabase.DeleteAsset(path)` sends
  a file with its meta, or a folder, to the Recycle Bin (`RecycleBin`: shell `SHFileOperationW` with FOF_ALLOWUNDO;
  deleted for good off Windows, `DeletesToRecycleBin`) and rebuilds the index; loaded copies stay loaded, as after a
  delete outside the editor. `EditorApplication.DeleteAssets(paths)` refuses play mode, the open scene and prefabs open
  in a stage (or a folder holding them), clears the selection and drops the deleted paths from Project.json's start /
  build scenes and the project settings' input configuration. `ProjectPanel`: Delete in the context
  menus (file rows, "Delete N Files" on a multi-selection; folder rows; tree) and the Del key (tree: the shown folder;
  list: the picked folder or the selected files), then the "Delete assets" dialog (Enter / Delete confirms, Escape /
  Cancel). The panel's row clicks honour automation's `--ctrl` / `--shift` (`UIAutomation.InvokedCtrl`), as the
  hierarchy's do. Verified on a probe project through the CLI (`context`, `click "menu:Delete"`, `click
  "button:Delete"`, `key Delete` + `key Enter`, `delete-asset`): files, metas and folders in the Recycle Bin, the open
  scene's folder refused.
- `ProjectPanel`: folder tree with folder icons (open / closed), the shown folder's parents opened, a breadcrumb above the list (it never scrolls); the
  file list shows folders first as rows (click selects, double click opens, context menu Open / Rename / Show in Explorer),
  files with icons per kind (`EditorIcons.KindOfFile` / `ColorOf`: folder, scene, script, shader, material, texture (its
  thumbnail), model, audio clip / project, VFX, UXML, USS, font, physics material, input configuration, text, prefab /
  variant, ScriptableObject). Rename: F2 or the context menu, inline field where it started (tree or list), Enter / click
  away commits after the panel is drawn, Escape cancels. A click on empty space (here or in the hierarchy) clears the
  selection and the inspector (`ClearSelection`); the panel follows the editor's selection (a GameObject selected
  elsewhere clears the file highlight).
- Unity-like expansion (`DrawFileRow`, recursive, pixel indent): a model file has an arrow (anchor `expand:<path>`), and
  only such rows have room for it (the user's call: other files line up with the folders); expanded, it
  shows its companion files (an OBJ's material library from its `mtllib` lines and the material and texture assets of
  its import (`ModelImporter.ExtractedGuids`), same folder; listed only there, not on their own: `listedCompanions`) as
  full rows and its
  meshes as sub-asset rows (anchor `project:<model>/<mesh>`; a click
  selects the model, a drag carries `DragItem.FromFile(model, mesh)` on to a Mesh field). Renaming a companion .mtl
  rewrites the OBJ's `mtllib` line. A pinged or selected companion opens its owner. Shift ranges and multi-file drags
  use the rows as drawn last frame (`shownRows`).
- Models import completely as soon as they are in the project: `ModelAssets.ImportOutdated` (new / changed file,
  settings or importer; with `verifyMaterials` also an import whose extracted material files (of materials a mesh
  uses) are gone) runs when a
  project opens (editor and batch mode) and after every asset refresh (watcher); a loaded model that reimported is
  replaced by reloading the scene. Model import settings: `importMaterials` (Materials header) chooses extracted
  material assets or the default material.
- The inspector draws the materials of the selected object's renderers below its components (full material editors, as
  Unity); engine and runtime materials are shown disabled.

## Files dropped from Explorer are imported (2026-12-19)

- The user's report: drag and drop import of assets does not work. It was never there: GLFW registers every window for
  dropped files (so Explorer showed its copy cursor) and `NativeWindow.FileDrop` was raised, but nothing listened.
- `ImGuiController` takes the drops of every window of its context (`DroppedFiles`, for the one frame whose mouse is put
  where they were dropped; `TakeDroppedFiles`), so a Project window taken out of the dock works too.
  `FileDropEventArgs.Position` is new. `ProjectPanel.AcceptDrop`: on a folder (tree, breadcrumb, list row) into that
  folder, anywhere else in the panel into the folder shown. Dropped on any other window: nothing but a console warning
  saying where to drop. Nothing lights up under the mouse while the drag is still over the editor: GLFW tells only the drop.
- `EditorApplication.ImportFiles(files, folder)` copies files and folders, then imports them at once (`ImportAssetsNow`:
  Explorer is still in front then, and the watcher's import waits for the editor to come back to the front; scripts
  still build only then), selects them and pings the last. Nothing is overwritten: a taken name gives "Name 1". Metas:
  the engine's own come along (from a folder, or dropped with their file) and keep their GUID unless the project has it;
  another program's (Unity's YAML, unreadable here: the asset would have stayed without a GUID) are left out. Hidden
  files and names starting with "." inside a folder are left out. A folder into itself is refused; a file already in
  that very folder is only selected. Works in play mode.
- Verified on a scratch project with `WM_DROPFILES` posted to the editor's window (the message Explorer's drop sends): a
  hidden editor (a list row, a tree folder, the empty space, the Scene view; an OBJ with its library, images, a name
  with Polish letters, a folder with foreign and own metas, dropped twice) and a visible one, the Project window docked
  and in a window of its own. Not checked: a drag by hand from Explorer, play mode, another DPI than 100 %, Linux / macOS.
