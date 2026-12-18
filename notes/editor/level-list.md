## Lists in levels: LevelList (2026-11-23)

- Since 2026-12-18 (a game's editor tool asked for "a fuzzy search as Add Component has"): public, for editor scripts'
  own lists (the game's Player Inventory window lists its items with it); the search is fuzzy (`Score`: every word's
  letters in order, any case, anywhere in the name or its level, the name counting double; whole and at the start most,
  then letters together and at word starts, less for what is skipped; `Matches` sorts best first, cached per search),
  Add Component's and the shader drop-down's too; an item may have a text colour (`Item.Color`) and a text the search
  reads instead of its name (`Item.Search`: "Railgun (Uncommon)" searched as "Railgun", the note's letters matching
  nothing). Verified in the GUI editor: "rlgn" gives Railgun first, "fire trig" the two Fire Triggers only.

- The user's ask: drop-downs and popups listing scripts or shaders split themselves into levels, scripts by namespace,
  shaders by folder. `LevelList` (`LELEngine.Editor/LevelList.cs`): items with levels (`OfTypes`: the namespace's parts;
  `OfPaths`: the folder's parts, the file's name as the label), drawn as foldable tree nodes (`Draw`: groups first with
  their item count at the row's end, then the level's own items, both in name order; the groups holding the selected
  item open when the window appears) or as sub-menus (`DrawMenu`). A search (`SearchField`, the caller keeps the text)
  shows the matches flat with their level beside them. The levels split themselves: a level holding only one other
  level is one row ("FORGE3D/Planets/Shaders", "LELEngine.Physics"), the levels every item shares are left out (audio
  projects all under one folder list flat). `BeginArea`: a child as tall as what is open, up to a height, then it
  scrolls (`ImGuiChildFlags.AutoResizeY` + size constraints).
- Used by: Add Component (it also opens under its button now, not at the mouse), the material's Shader drop-down (with a
  search), `TypeSelector.Popup` (polymorphic fields; `TypeSelector.Levels(baseType)`), Create > All ScriptableObject
  Classes and the animator's Add Behaviour (sub-menus), the animator's script conditions, Project Settings' Add Shader
  (with a search), the UI Builder's Add existing style sheet (the audio settings' Audio Project picker is gone: the
  audio is part of every project, `notes/audio/audio-studio.md`).
- Automation: an item inside a closed group is no element until its group is open (`click tree:NewFrontier`,
  `click tree:Ships`), or type into the search (`input input:filter wreck`) and click the match. Leaves keep the
  type's or file's name (`item:WreckFracture`, `item:Shader/FogSheet.shader`), not the full path.
- Verified in the GUI editor on New Frontier (CLI clicks, screenshots, quit with `--discard`, the project unchanged): Add
  Component (LELEngine 32, NewFrontier 60 with Combat, Core, EditorTools, ..., Ships 12; global-namespace components at
  the top; "wreck" gives the four Wreck components with NewFrontier.Ships beside them), the FogOrange material's Shader
  (Engine 8, FORGE3D/Planets/Shaders 13, Shaders 4 opened by itself with FogSheet.shader selected). The other lists were
  built only, not looked at.
