## Deterministic documents, Force Reserialize All Assets (2026-11-18)

- The user's report: saves produced empty changes, elements swapped or only line breaks changed, on different machines.
  Found in New Frontier's history (semantic diff of the user's commits): (1) 1078 files written by other tools (Unity
  converters, agents' edits) with one-line objects (`{ "guid": ..., "path": ... }`), `+` escapes, no `$types`,
  another entry order; the editor's first save of each rewrote it; (2) the `$types` table in the order the writer met the
  types, so adding or moving one object reordered it (CapsuleModel.prefab, 23d3795); (3) one reorder-only file:
  ProjectSettings.asset's `LOD` before `GI` (3f33bb4), not what the engine writes now (not explained; .NET 10's
  GetFields gave declaration order in every probe, including after GetField / GetMember lookups).
- The JSON writer (`JsonDocumentWriter`, the only one) now writes the same bytes for the same contents anywhere:
  `NewLine = "\n"` (was Environment.NewLine: CRLF on Windows, LF elsewhere), `$types` sorted by type name (ordinal),
  dictionaries' entries sorted by key (`SortEntries`: text keys (strings, chars, enums by name) ordinal, numbers by
  value, bools; reference keys keep their order), fields in declaration order (`SerializationUtility.Collect` sorts by
  `MetadataToken`; reflection promises no order). Binary documents (snapshots, builds) are unchanged.
- Assets > Force Reserialize All Assets (`AssetReserializer`, `EditorApplication.Reserialize.cs`; also Assets > Refresh =
  `ImportChangesNow`): asks first, then every document of Assets (Documents.Extensions, hidden folders left out) and
  ProjectSettings.asset, in ordinal order, ~40 ms of them a frame (menu bar status "Reserializing N / M: file"; `IsBusy`,
  play waits): read fresh from the file with the live types (never the loaded copy: windows may hold unsaved edits),
  written as the editor writes it (scenes `SaveToBytes`, prefabs `SavePrefabToBytes` of the one root as prefab mode,
  other documents `ReadObject` + `WriteObject` with the asset named after its file as every Save does), and the file
  written only when the bytes differ. Left alone and listed: types not loaded (missing scripts), a prefab without one
  root, the VFX graph / the Audio Studio's audio open with unsaved changes (the audio's `ProjectSettings/Audio.lelaudio`
  is reserialized with ProjectSettings.asset, by its full path). Not in play or prefab mode. The open scene's file is
  read from disk too (its unsaved changes stay in the editor) and taken as the editor's own write (`sceneFileBase`,
  `sceneStamp`), so it neither reloads nor merges; the other assets reload in place through the watcher afterwards.
  Images are read from their headers only: `TextureImportBatch.BeginOnDemand` (an on-demand batch's textures read their
  file when their texels are first asked for; a later load meeting one adopts it into its own batch, `Adopt`).
- Verified on a copy of New Frontier (scratchpad `reser/` of session 0ec30c68: `run.ps1`, `openscene.ps1`, `jsoncmp/` = a
  semantic JSON diff; Planets.scene left out of the copy): 4454 files, 79 s, 2249 written (1669 with content changes for
  git, the rest CRLF -> LF only), peak 2.9 GB; the semantic diff shows only normalisation (key order, escapes, entry order
  by hierarchy) and what the editor adds (missing `$types`, shader GUIDs, fields classes gained, a VFX setting, the
  always-written root overrides of nested prefabs), nothing lost. Run again in a new process: 0 written; again with
  `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 DOTNET_PROCESSOR_COUNT=2`: 0 written. Flight open with an unsaved rename: 20
  files written, no reload or merge, the rename kept. NF's 510 tests pass on the reserialized copy.
