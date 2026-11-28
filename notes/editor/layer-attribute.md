## [Layer]: one layer in an int field (2026-11-27)

- The user's ask: a game's generators drew their collider layer as a number (an int with [Range(0, 31)]); it should be
  picked as everywhere else. `LayerAttribute` (`Mono/Attributes.cs`) on an int field: `FieldDrawer.DrawLeaf` draws it
  with the editor's one layer picker, in collections and nested objects too (the field's `FieldInfo`). A `LayerMask`
  field stays the multi-layer dropdown.
- One picker everywhere (the user's follow-up: "replace it everywhere"): `EditorGui.LayerCombo(label, current, mixed,
  out picked)`: the layers by name (slots 0..7 only when named or chosen), "—" for mixed values, Add Layer... (Project
  Settings > Layers). The object header's Layer (one object and several) and [Layer] fields draw it; the prefab
  overrides list shows a layer override by its name ("Layer = Level", was the number). No other inspector field holds a
  single layer as an int (the engine's other `Layer` ints are texture layers, navmesh tile layers, GPU event depths).
  Seen in a batch editor's Inspector screenshot (header "Default", a generator's Layer "Level"); a list element and
  the overrides list not opened (batch mode clicks nothing).
