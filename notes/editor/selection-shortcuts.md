## The selection's shortcuts and duplicating assets (2026-12-18)

- The user's asks: "dodaj też duplikację sceny przez ctrl + d w edytorze. pamiętaj żeby to robił w prawidłowy sposób",
  then "bez folderu danych. niech się samo stworzy przy edycji sceny", "duplikacja to musi działać dla każdego obiektu",
  and the rule: "jeśli mam zaznaczony obiekt, który wyświetla się w inspectorze, to jak wcisnę jeden z globalnych
  skrótów, to powinien się odpalać na tym obiekcie który jest wyświetlany w inspectorze, obojętnie gdzie jest focus.
  te globalne skróty delete, duplicate copy".
- `EditorApplication.HandleShortcuts`: Delete, Ctrl+D, Ctrl+C and Ctrl+V act on what the inspector shows, wherever the
  keyboard's focus is: the selected objects, else the selected project files. Not while a text field has the keyboard,
  nor while a popup or a menu is open (their own keys: the delete dialog's Delete confirms, the curve and gradient
  editors delete their keys). The graph windows (VFX, Animator, Animation, Timeline) keep their own for their own
  selection. Before, Delete worked only with the hierarchy or the Scene view focused and Ctrl+D only on objects.
  - Delete (`DeleteInspected`): the objects (one undo step), else the files through the Project panel's dialog.
  - Ctrl+D (`DuplicateSelected`): the objects as before, else the files (`DuplicateSelectedAssets`).
  - Ctrl+C / Ctrl+V (`CopySelected`, `Paste`; new, the editor had no copy of objects): objects as a document, pasted
    into the edited scene under the first one's parent when it is in that scene (else at the top; a prefab's under its
    root), one undo step, selected; files pasted into the folder the Project panel shows by their names ("Name 1" when
    taken). Edit > Copy / Paste / Duplicate / Delete do the same.
  - A folder picked in the Project panel is not shown in the inspector: its Delete and Ctrl+D (and the tree's on the
    shown folder) are the panel's own, only while the inspector shows nothing. Picking a folder clears an object
    selection, as picking a file does (Unity's one selection).
- `EditorApplication.DuplicateAsset` / `DuplicateAssets`: any file or folder copied next to it as "Name 1" ("Name 2", ...,
  as Unity), every copied file with a GUID of its own and the original's import settings (the meta copied with a new
  GUID; a model's extracted material and texture GUIDs in its meta are references, as Unity's remap: the copy uses the
  original's materials). A scene is copied alone, without its folder (`SceneDataFolder`): the copy names what the
  original named (its navmesh) until it is edited, and a bake writes into its own folder, never into one it names
  elsewhere (`BakeSceneNavigation`); its name is one whose folder is free too, so it never takes over a folder left
  there. The Project panel: Ctrl+D, and Duplicate in the file rows', folder rows' and tree's context menus. The
  automation's `duplicate-asset` goes through it (a target path as before).
- Verified in the GUI editor through the CLI: Ctrl+D on a ScriptableObject, a material, a prefab, a model (no new
  material extracted), a texture and a scene, each once with a new GUID; a folder from its context menu; a copied scene
  baked: its own "Kestrel 1/NavMesh.asset" made and named, the original's untouched. The copies deleted after. Found on
  the way: the automation's `click` on a hierarchy row does not select it, and its `key --window W` names the OS window,
  not a panel (the keys go to the focused one): with the focus rule the earlier code had, a test duplicated a picked
  folder (Data) instead of an object; the rule above does not depend on the focus.
