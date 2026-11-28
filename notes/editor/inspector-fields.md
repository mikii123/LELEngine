## Inspector fields, drag and drop, polymorphism, ScriptableObjects

- Serialization (`LELEngine/Serialization`): an `Object` slot declared as an interface or `EngineObject`
  (`SerializationUtility.CanHoldReference`) holds an inline instance, a scene reference or a ScriptableObject asset.
  Binary: type id `-2` + uint64 id / `-3` + asset value in place of the Object's type id; JSON: `{"$ref": id}` /
  `{"guid", "path"}`; generic data keeps the Object tag with a `ulong` / `AssetReference` value. `ValueTag.Dictionary`
  (appended to the enum: values are bytes in files) stores count, key tag, value tag per value; JSON writes string /
  enum / integer / bool / char keys as an object, other keys as `[{"key", "value"}]`. Collections may nest
  (`List<List<T>>`, `Dictionary<K, List<T>>`): binary values carry their element tags; the JSON `$types` spec is
  recursive (`Dictionary<Int32,Array<Vector3>>`, `SchemaField.Element` / `Key`) so typeless conversion stays exact.
  `Documents.WriteObject` writes the root inline (`WriteInlineObject`): a ScriptableObject root is not a reference.
- `ScriptableObject` (`LELEngine/Assets`, an `EngineObject`): ".asset" Object documents loaded by
  `ScriptableObjectAssets` (type peeked with `Documents.RootTypeName`, instance cached before its fields are read,
  then Awake / OnEnable; `UnloadAll` on script reload and project close; `ReloadChanged` after outside edits; `Save`
  creates the meta file at once). `AssetDatabase.FindAssets` / `AcceptsFile` filter ".asset" files by stored class;
  interface / EngineObject requests load the file's natural type (`LoadMainAsset`). `Resources.Load` /
  `LoadAll` by path inside any folder named Resources.
- Editor (`LELEngine.Editor/Inspector`): `DragAndDrop` (payloads: hierarchy `LEL_GAMEOBJECT`, project `LEL_ASSET`,
  component headers and object fields `LEL_REFERENCE`; `TryResolve` maps a GameObject to its component of the slot's
  type, interfaces included), `ObjectField` (drop with green / red outline, click pings, double click selects, picker
  with Scene / Assets tabs), `FieldDrawer` (polymorphic fields: `TypeSelector` lists concrete types, [Serializable] not
  required), `CollectionDrawers` (lists: grip reorder, index, remove, count, add, drop to append; dictionaries: table,
  new-key row). Rows decorate any field kind through `InspectorContext.PendingRow` (taken by `BeginLine` / `Header`).
  The hierarchy selects on mouse release (a drag keeps the selection); the inspector has a lock (top right).
- `[ShowIf(member)]` / `[ShowIf(member, value)]` and `[HideIf(...)]` (`Mono/Attributes.cs`, Odin's; 2026-11-08): the
  inspector shows a field only while a field, property or parameterless method of the same object is true or equals
  the value (several: all must hold); `FieldDrawer.IsShown`, checked before the field's headers; a missing member
  shows the field and warns once. `Light`'s `SpotAngle` and `InnerSpot` are `[ShowIf(nameof(Type), LightType.Spot)]`
  (the user's ask: a light shows only its type's settings).
- Sliders (2026-11-09, the user's ask: a slider could only be dragged, the value not typed): `EditorGui.SliderFloat` /
  `SliderInt`, which every slider of the editor goes through (`[Range]` fields, material ranges, VFX slots, Animator and
  Timeline weights, Audio Studio, UI Builder, Project Settings, Preferences, `EditorGUILayout.Slider` / `IntSlider`), draw
  Unity's slider: the slider and a number field beside it (`GetFontSize() x 4.5` wide, 40 % of a narrow item), both in
  the caller's item width, in one ImGui group (so `IsItemActive`, `IsItemDeactivatedAfterEdit`, `Track`'s undo steps and
  `IsItemHovered` see either; the group is the last item). A typed value applies as it is typed and is clamped to the
  slider's range, either way round (Unity's; ImGui's Ctrl+click typing goes past it). A format that is the number alone
  ("%.3f", "%d") shows in the field only: the slider's text is drawn transparent, so its rounding to the format stays; a
  format with words or units ("%.0f px", "weight %.2f", "-inf dB", "default") stays on the slider too, the field showing
  its number ("%.1f"; none: "%.3f"). A visible label ("Alpha") goes after the field. `IsItemDoubleClicked` leaves out a
  double click over the field (it selects text there; the Audio Studio's dB sliders reset on a double click). Not changed:
  the Audio Studio mixer's vertical faders (raw `ImGui.VSliderFloat`, Ctrl+click types) and its knobs. Verified on New
  Frontier: scratchpad `slider/slidertest.ps1` (CLI: the field typed 0.5 and 7 -> 1, one undo step each, `input` on
  slider and field, "abc" refused, Preferences' font sliders keep "17 px") and `slider/realslider.ps1` (SendInput, the
  focused editor: an absolute pointer as Chrome Remote Desktop's and a local cursor click into Side Softness's field,
  Ctrl+A, typed, Enter: 0.4, 0.05; the slider still drags; three undos back to the start). Elements are placed in their
  window: add the window's place from `windows` for screen positions.
- The Transform header's right-click menu (2026-11-08): Reset Position / Reset Rotation / Reset Scale and Reset All
  (local values, one undo step each, `InspectorPanel.ResetTransform`); other components keep Remove Component / Reset.
  Verified with the CLI: `context "header:Transform"`, `click "menu:Reset Position"`, values read back, undo.
- References unfold in place only with `[InlineEditor]` (Odin's; on a list or dictionary it applies to the elements
  through `InspectorContext.InlineElements`), 2026-10-24; without it they are a plain object field. `InlineEditors`
  (`Inspector/InlineEditors.cs`): a ScriptableObject's fields, a scene component's fields (scene undo, override marks),
  a GameObject's components, a `Prefab`'s root components, also on interface / polymorphic fields holding a reference.
  A prefab is edited on a live copy (`PrefabPreview`, its file loaded as a detached scene, reloaded when the file's time
  changes, dropped in `ClearTypeCaches`); `EditTracker` captures it and on commit defers `RecordPrefabFiles` (one undo
  step, the scene reloads). Nested fields record test anchors as `nestedfield:Type.field` (top level stays `field:`).
  Verified on a scratchpad copy of New Frontier: drag in an inline Ship.prefab wrote the file, undo restored it.
- Icons (2026-10-24): `IconKind.Transform` (move arrows), `IconKind.ScriptComponent` (outline page with "< >", project
  scripts' components) and `.cs` files share the outline page drawing with ScriptableObjects (lines); `ReferenceColor`
  colors prefabs, scripts (green) and ScriptableObjects (blue) in object fields and headers from `ColorOf`, so the
  inspector matches the project panel. Project panel rows share one layout (`IconInset` 1, `LabelGap` 5, children's
  icons under the owner's name, the tree's `RenderArrow` on expandable files, tree rows full width and touching like
  the hierarchy's, rename fields as tall as a row with the text in place). `tree:` and `hierarchy:` anchors start at
  the label (full-width rows: a click at +40 px would hit a nested row's arrow).
- Inspector colors (2026-10-24): `[InspectorColor(InspectorColorKind.Physics)]` (theme colors `EditorColor.Component*`,
  Preferences > Theme) or `[InspectorColor(r, g, b)]` (fixed) on a component class gives its header a bar and tint and
  its body a faint background; the engine's components carry it too (`Mono/Attributes.cs`, read in `InspectorPanel`).
  Materials below the components are framed and tinted more strongly (`EditorColor.Material`).
- ImGui's asserts are on in the editor's own panels (only user callbacks run with error recovery): an unbalanced
  Push / Pop aborts the process (`Assertion failed ... "Calling PopStyleColor() too many times!"`, exit code 127).
  Pop by the condition that pushed, not by state the widget in between changed (the inspector lock crashed on its
  first click that way until 2026-10-24). Never `return` between a `BeginChild` and its `EndChild`: the object picker
  closed itself on a double click from inside its list's child window, and ImGui's "Must call EndChild() and not End()!"
  ended the editor (0xC0000409; fixed 2026-11-14: a flag, closed after `EndChild`; reproduced and verified with a real
  SendInput double click, scratchpad `balance/realpicker.ps1`). A scan of the editor found no other such return.
- Test hooks (TestHooks / TestAnchors): `drag=N;from;to|...` (press N, hover N+10, drop N+12), `click=`,
  `doubleclick=`, `rclick=`, `ctrlclick=` (N;anchor|...), anchors `hierarchy:Name`, `project:Folder/File.ext`,
  `project:(empty)`, `component:Type`, `field:Type.field[@fraction]` (`anchor@fx,fy`: that point of any anchor's rectangle,
  `sceneview@0.5,0.5` the view's centre; plain anchors press 40 px in on their first line), `row:Label/i[/row]`, `button:AddEntry`,
  `button:InspectorLock` (the real lock button; `lockinspector=N` locks without clicking), `materialfield:Name` (a
  material's [KeywordEnum] combo, closed, or [Toggle] checkbox), `materialoption:Name/i` (option i of the open combo);
  `logfield=N;Object;Component.field|...`, `pingasset=N;path|...`, `lockinspector=N`, `undo=N|M`, `redo=`,
  `expandinspector=1`, `inspectorscroll=N;px`, `screenshotframe=a,b,c` (folder/fNNNN). Each hook name holds one
  value (repeat with `|`), and `Start-Process` splits arguments at spaces: no spaces in anchors.
- Verified 2026-10-20 with a probe project (scratchpad `Probe`: interface / abstract / EngineObject fields,
  dictionaries, nested lists, ScriptableObjects, Resources): batch `-executeMethod ProbeTests.Setup` / `Verify`
  (JSON, typeless JSON <-> binary, snapshot, duplicate remap), a game build and the player's log, scripted drags.
