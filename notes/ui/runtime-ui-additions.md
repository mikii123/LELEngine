## UI and runtime additions for New Frontier's station UI (2026-10-29)

Added while porting NF's UI Toolkit screens (station hub, equipment, market, popups, pause and main menu) onto
`LELEngine.UIElements`; verified with the port's probe (a virtual gamepad driving the panel, screenshots, a render
texture read back), see the port's `PORTING.md` "UI".
- `Time.timeScale` (clamped at 0) scales `deltaTime` / `time`; `Time.unscaledDeltaTime` / `unscaledTime` do not
  (`Window.OnUpdateFrame`; `ResetTime` resets all). `Application.isPlaying` / `Application.Quit()` (closes the game
  window; logs in the editor). `Screen` (`Mono/Screen.cs`): `width` / `height` / `size`, `fullScreen` (window state),
  `currentResolution`, `resolutions` (the primary monitor's video modes), `SetResolution(w, h, fullscreen)`.
- Panel navigation from code: `IPanel.SendNavigationMove(direction)`, `SendNavigationSubmit()`,
  `SendNavigationCancel()` dispatch the same events the keyboard path makes (`Panel.Input.cs`: target = the focused
  element or the tree), so a gamepad's d-pad / A / B drive focus like arrows / Enter / Esc. `FocusController.IgnoreEvent(evt)`
  marks a navigation event handled: `PanelRootElement` then leaves the focus ring alone (a spatial navigation of the
  game's own, or a popup swallowing the move).
- Painter2D (`UI/Rendering/MeshGenerationContext.cs`) rewritten: sub paths (`MoveTo` starts one), `LineTo`,
  `BezierCurveTo`, `QuadraticCurveTo`, `Arc`, `ClosePath`; `Fill(FillRule)` ear-clips each sub path with a 1 px feather
  for anti-aliasing; `Stroke()` honours `lineCap` (Butt / Round / Square), `lineJoin` (Miter / Bevel / Round),
  `miterLimit`, feathered sides; `antialiasing` switches the feathers off.
- SVG as UI textures: `UI/Vector/SvgRasterizer.cs` (`internal`, `Rasterize(svgText, name)` -> `ImageData`): rect
  (rx) / circle / ellipse / line / polyline / polygon / path (M L H V C S Q T A Z, relative and absolute), groups with
  transforms (matrix / translate / scale / rotate / skew), solid fills and strokes, linear / radial gradients (stops,
  href inheritance, objectBoundingBox / userSpaceOnUse), opacities, caps / joins, fill rules; scanline coverage with
  4 sub-scanlines; raster scale clamp(256 / longest side, 1, 8), at most 1024 px; straight-alpha RGBA. Hooked by
  `UIAssets.TextureExtensions` (".svg") and `TextureAssets.LoadForUI`. Not covered: text, clip paths, filters, masks.
- Asset fields of type `Texture` and `Texture2D` also accept SVG files. They use the same
  top-down texture and reload cache as a UI url. The editor rasterizes their thumbnails on
  the thumbnail worker. Keep SVG out of `TextureAssets.ImageExtensions` so it ships as source
  and skips bitmap import, sprite sheets, cubemaps and volume baking.
- Background images in `UIRenderer` follow `Texture2D.bottomUp`. Imported images and their
  baked forms start at the bottom, UI images and runtime pixel buffers start at the top.
  Supply artwork in its normal orientation in either case.
- Cameras rendering into textures: `Camera.targetTexture` (a `RenderTexture`, not serialized) and
  `Camera.backgroundColor` (alpha 0 = transparent). `Renderer.RenderFrame` first renders every enabled camera with a
  target through a child `TargetRenderer` of its own (`AddTargetTexturePasses`: shadows, opaque, transparent, post
  process; no sky, GI, VFX or UI; the camera's culling mask), `Framebuffer.AttachColor(RenderTexture)` (borrowed:
  never resized or deleted with the framebuffer), `RenderSettings.PreserveAlpha` (tonemap uniform `KeepAlpha`: the
  output keeps the scene colour's alpha, 0 where only the clear colour is) and `RenderSettings.KeepClearColor` (the
  scene's `EnvironmentSettings.BackgroundColor` is applied to every renderer's settings each frame by
  `SceneSettings.ApplyTo`; this keeps the camera's own). `SceneManager.MainCamera` skips cameras with a target. The
  child renderers are released when their camera goes, is disabled or loses its texture, and in `Dispose`.
- Render textures in the UI: `Background.FromRenderTexture(rt)` / `StyleBackground(RenderTexture)`;
  `Background.renderTexture`, `IsEmpty`, `FromReference`. Inline styles store the texture or render texture as the
  value's reference (`InlineStyle.backgroundImage`, `StyleApplier.BackgroundImage`), the renderer draws them flipped
  vertically (`UIRenderer.AddBackgroundImage` with `flipV`, `ResolveTexture` takes the handle). A view binding a
  camera's texture must bind again when the texture is created later (NF's `ShipPreviewRig.TextureChanged`).
- Fixes found by the port: `TypeRegistry.Register / Unregister` clear `UxmlRegistry` (tags of a game assembly loaded
  after the first UXML parse resolved to "unknown element"); `FlexLayout.ComputeNode` lays out the children of a text
  element (`requiresMeasure`) and takes the larger of the text and the children (a Button's glyph and label were never
  placed); `TransformUpdater` marks display: none subtrees (`VisualElement.hiddenByDisplay`: world opacity 0, render
  data dirty) so the renderer stops drawing them from their last transforms, and recomputes the whole subtree when
  shown again; `UIRenderer.UpdateMeshes` iterates a snapshot (elements added during a repaint threw "Collection was
  modified").
- `BaseVisualElementPanel.SettleLayout` (2026-11-02): what `GeometryChangedEvent` callbacks change (an element placing
  itself by its new size) is laid out in the same `Update` / `ValidateLayout`, up to `MaxLayoutPasses` (5, Unity's limit;
  past it the rest waits for the next frame and the panel warns once). Before, it waited for the next frame, which drew
  the state in between: NF's tooltip one frame out of place wherever its side depends on its size. Layout getters do not
  validate during `Update`, so test this through the geometry events per `Update` (they read nothing lazily), not `layout`.
  The warning names the elements whose geometry events ran in the last pass (2026-11-26: it named none, so a report
  could not tell which callback): `Parent > Type#name.classes (x, y, w x h -> x, y, w x h)`, eight at most. The list
  lives only while the layout settles (emptied on the way out: it must not hold a scene's elements).
- Layout quirk kept (Yoga's): measuring a column container of known width, a child with `flex-basis: 0` counts as
  its basis plus padding, not its min-height, so the container measures short and the child overflows at layout
  time. NF's settings fields give the dropdown input `flex-basis: auto`.
- `FlexLayout.ResolveFlexibleLength` (fixed 2026-10-31) returned a line's free space with every child frozen at its
  min / max counted twice (the first pass's delta and again the second pass's): a centred row whose growing child
  stopped at `max-width` shifted left by that child's growth. Seen on NF's SHIP page on wide screens (the hangar capped
  at 540 px pushed the weapon slot over the ship list). Now Yoga's `original - distributed`; only justify-content and
  auto margins read it.
- Wrapped lines aligned within their line (fixed 2026-12-08): a wrapping row (`flex-wrap: wrap`, `align-items:
  center`) whose height is given (a row of word labels that a column parent sizes to two lines) had its items
  aligned in step 7 against the whole container's height (as Yoga does there), and step 8 kept that offset in every
  line: the words started half the spare room low and the last line ran out of the box. Step 8 now aligns centred and
  end-aligned items within their own line (Yoga's step 8). A row with an undefined height never showed it (step 7
  aligns against the line itself then). Checked with a two-line text in a column of known width: 9 px low before, at
  the top after; a game's whole UI suite passes.
- Scene documents: objects must follow their parent in the file (`[Scene] 'X': parent N not found ... kept at the
  root` otherwise); hand-written objects go after the parent's entry.
- Drop down lists (`GenericDropdownMenu`, 2026-11-19, the user's report: "a click on the drop down takes the same click
  as choosing an entry"): the list opens on the field's press and an item acts on a release; the list went above the
  field when it ran past the panel's bottom, but only 24 px up (fields are 32 px in NF's theme), so it lay over the
  field and the opening click's release chose the item under the pointer. Now an item acts only after a press inside
  the list (`pressedInside`: the opening press, even dragged onto an item, chooses nothing), and the list is placed once
  at its first size: below the field, else above it by its real height when it fits, else on the roomier side, kept in
  the panel. Verified in NF's main menu (play mode, clicks through `BaseVisualElementPanel.ProcessPointerDown / Up` from
  a CLI `exec` probe): both settings fields open without choosing; a 30-entry test field at the panel's bottom opened
  above it, its opening press released over an item chose nothing, a click on an item chose it and closed the list.
- USS transitions of `display` and `visibility` (2026-11-19, the user's ask: menu views fading through each other, "if the
  UI system has a sensible animation system use it, else extend it"; it had CSS transitions for every interpolable
  property, with delays, easings and the Run / Start / End / Cancel events, but no keyword could take part).
  `StyleAnimationKind.Discrete` (`AnimValue.e`, the enum value), CSS's `transition-behavior: allow-discrete`: while the
  transition runs the shown keyword wins (flex over none, visible over hidden), so an element going to `display: none`
  stays in the layout until the end and one coming appears at the start, after its delay; on the raw progress, not
  eased. Only when transition-property names them (never through `all`, so existing `all` transitions are unchanged).
  The usual fade through: `transition-property: opacity, display` with the duration as the delay on the shown state and
  no delay on the hidden one (`opacity: 0; display: none`): toggling one class fades the old view out, swaps them in the
  layout and fades the new one in. New Frontier's main menu / settings do this (`Screens/MainMenu/MainMenu.uss`,
  `MainMenuScreen.SetSettings`; focus on `TransitionEndEvent` of opacity). Verified in the GUI editor (a probe sampling
  `resolvedStyle` each frame): out 0-150 ms in, both `none` at 150, in 150-300 ms, focus moved at the end, both ways.
  Batch editors update a runtime panel only when its view renders (a screenshot): per-frame UI checks need the GUI editor.
- A scheduled item resumed after it ended (2026-12-07, the user's ask after it was found and worked around in NF's
  station screen): `VisualElementScheduler.Update` drops the items that ended (a single run, `Until`, `ForDuration`)
  from their element's list, and `Resume()` only set the item's flags and registered the element again: the item read
  as active and never ran. Seen on a plate's blend ticker (`schedule.Execute(...).Every(0).Until(...)`, resumed for
  every change of its look): only the first blend was redrawn to its end, a card kept its lit look after the pointer
  left it. `ScheduledItem.Resume` now puts the item back into its element's list when it is not there (an item still
  listed, resumed from a callback of the same update, is only marked active again). NF's
  `StationScreenTests.APlateBlendsEveryChangeOfItsLookToTheEnd` covers it (four changes of one plate in a row, each
  blended to the look asked for), and its plates went back to one ticker resumed per blend.
- A scroller's thumb that never settled (2026-12-07, the user's report "non-stop layout warning", found in a remote play
  session: "The layout did not settle in 5 passes ... unity-dragger (1, 110, 6 x 907 -> 1, 110, 6 x 906)", once, on a
  wheel event; the panel warns once, the passes went on). `BaseSlider.UpdateDragger` set a scroller thumb's length from
  the track (a fraction of a unit) and placed it from the thumb's rounded layout length; the pixel grid rounds that
  length one way or the other by where the thumb starts, so the new place rounded it the other way, the thumb moved
  again: 5 passes in every update for as long as the list stayed scrolled there. Now the place comes from the unrounded
  length (the one just set, else the last layout's before rounding: `layoutNode.lastLayoutWidth / Height`), and the
  pointer paths read the same length, so a drag stays the inverse of the placement. NF's
  `ScrollBarTests.AThumbSettlesInTheLayoutPassThatMovedIt` (its thin bars, three list lengths, ten places a tenth of a
  unit apart, the whole range scrolled: 1,140 cases) failed on its first list (1140.7 long, scrolled 69.81) with the thumb still moving a frame later
  (5 geometry events in that update); now at most one in the update of the scroll, none after.
- Smooth scrolling (2026-12-07, the user's ask: "smooth scroll in the engine's UI if it is missing"; a wheel notch
  jumped the view). `ScrollView.smoothScrolling` (UXML `smooth-scrolling`, off by default) with `smoothScrollTime`
  (`smooth-scroll-time`, 0.16 s): wheel notches, `ScrollTo(child)` and the new `ScrollToOffset(offset)` glide to their
  place. The glide is a critically damped spring solved exactly over the time since its last step (`Glide`, a scheduled
  item `Every(0)` while it lasts, on the panel's clock `timeMs`), so it takes the same path at any frame rate, moves in
  the update of the frame the notch came in (it starts from the panel's last update), never overshoots, and ends within
  0.25 units at under 4 units/s, snapped to its target. A notch during a glide adds to where it goes
  (`targetScrollOffset`; `isGliding`); new content clamps the target. Dragging or paging a scroll bar and setting
  `scrollOffset` stay immediate and end a glide (the scrollers' changes the view makes itself, a glide's steps and the
  clamps to new content, are told apart by `ownChange`). Without it a notch jumps as before (`OnWheel` now clamps first:
  at the end the wheel goes on to what is under the view, as before). NF's `SmoothScrollTests` (a notch gliding from
  its frame and arriving exactly, the same path at 7, 16-17, 33 ms and uneven frames, notches adding up and held to the
  content, the bar and code taking over, the jump without it).
- Texture table started over (nightly fix, 2026-12-20): texture ids travel in 8 bits of the vertices, so after 255
  distinct textures, font pages and render textures over a panel's life `UIRenderer.GetTextureId` starts its table over.
  Only the mesh being built got its new id; every other cached mesh kept ids that then named other textures (or white).
  Now every element with a mesh is built again in that frame (`textureTableReset`). Not run on a GPU.
- Transition events that change the tree (nightly fix, 2026-12-20): `TransitionStartEvent` and `TransitionEndEvent` are
  sent at once from `TransitionRunner.Update`, so a callback that removes its element (a fade out, then
  `RemoveFromHierarchy`) ran `Cancel` inside the loop: the next property read past the cleared list (an exception that
  skipped the panel's layout that frame) or `animating.RemoveAt(e)` took another element out, which froze mid-transition.
  The loop now checks after each event that the element's transitions are still the ones it walks and removes the
  element from the list by identity.
- Hover of removed elements (nightly fix, 2026-12-20): removing the hovered element (a click handler, a list rebuilt)
  set the panel's `hoveredElement` to null, so the next hover update had no chain to leave: its ancestors kept
  `:hover` and got no `PointerLeaveEvent` (and a second enter later). The nearest ancestor still in the panel now takes
  its place (`Panel.OnElementDetached`), and an element that leaves a panel loses its own Hover state (`SetPanel`).
- A document's theme after a disable (nightly fix, 2026-12-20): disabling a `UIDocument` disposes its panel, but its
  record of the theme sheet it had applied stayed, so the new panel of the next enable never got
  `panelSettings.themeStyleSheet` (the default theme had its own check and survived). `DisposePanel` forgets both.
- A callback unregistered and registered again inside a dispatch (nightly fix, 2026-12-20): `Unregister` during a
  dispatch only marks the functor, and `Register`'s duplicate check counted the marked one, so the new registration was
  dropped and the callback removed for good when the dispatch ended. Marked functors no longer count as registered.

## Text fields: an empty field's caret (2026-12-20)

- An empty text measured no height, so a field's editable `TextElement` shrank to nothing in the middle of its input and
  the caret, drawn from the line's top, hung from the middle down past the field (visible with fonts larger than the
  input's 24 px `min-height`). `TextElement.measuresEmptyAsLine` (internal, set by `TextField.TextInput`) measures an
  empty text one line high; `TextGenerator`'s empty path aligns its one caret position like a line of text
  (`AlignX` / `AlignY`, shared with the regular path). Checked in a batch editor: a focused empty 20 px field, caret
  centred to within a pixel; typed text and a masked password unchanged.

## USS keyframes

An element can run one named animation on the panel clock. An example that repeats every
two seconds with a short delay follows.

```css
@keyframes pulse {
    from, to { opacity: 0; }
    50% { opacity: 1; scale: 1.2; }
}
.indicator { animation: pulse 2s linear 100ms infinite; }
```

- The longhands are `animation-name`, `animation-duration`, `animation-timing-function`,
  `animation-delay` and `animation-iteration-count`. The defaults are no animation, zero
  duration, ease, zero delay and one iteration. Negative delays start part way through.
  A finite animation returns to the ordinary style when it ends.
- The last matching definition in the element's sheet chain wins, including imports.
  `KeyframeAnimation` resolves variables and shorthands into separate stops for each
  interpolable property on style resolution. Missing endpoints use the underlying value.
  The panel samples those stops through the existing easing and interpolation functions.
  A running transition on the same property takes precedence. Transforms and opacity
  leave layout and geometry alone.
- The panel requests continuous updates only while work remains. Detaching an element or
  setting `display: none` on it or an ancestor stops the animation. Showing it starts again.
  Changing a variable keeps the current time. Reparsing the sheet replaces its keyframes.
  Runtime panel checks cover shared definitions, independent base values, delays, sparse
  keyframes, variable changes, finite and infinite iteration, hiding and removal.
- A zero duration (nightly fix, 2026-12-28): `animation: pulse` without a time, or `animation-duration: 0s`, divided the
  elapsed time by zero in `KeyframeAnimation.Sample`. Its first sample, at its own start (0 / 0), set every animated
  property to NaN for a frame. A zero duration now ends the animation at once, as CSS does: the ordinary style shows.

## Geometry after a visibility change

`UIRenderer.GenerateMesh` skips a hidden element and releases its previous mesh on repaint.
When inherited visibility becomes visible, `StyleDiff.Compute` must request a repaint alongside
the transform update. Unchanged children can otherwise reappear without text or images.
Checked in a batch panel with a label repainted under a hidden parent. Revealing the parent
alone left the label without a mesh before the fix and rebuilt it afterwards.

An element hidden with `display: none` can still acquire children. When a temporary layout
measures them between two draws, they already have meshes or nonzero sizes. `HideSubtree`
must follow dirty descendant paths even if the parent is already hidden, and consume the
transform flags along those paths. Otherwise later inserts can stop propagating early and
leave new elements at the origin with full opacity. Changing display also invalidates the
transform for a parent whose own rectangle remains zero while children overflow it.

## Large animated panels

- `InlineStyle.Changed` marks the element alone for local properties such as opacity, transform and
  width. The existing layout and world transform passes propagate their effects. A class, sheet or
  inherited change upgrades any pending local request to a full subtree walk. A child declaring
  explicit `inherit` for a normally local property needs its parent's value too. Keep those cascades
  out of the cache keyed by inherited style. Display changes must still start or stop animations
  below a hidden parent, so track named animations even while they are hidden.
- `StyleResolver.MatchSimple` records state dependencies after matching type, name and classes,
  including unsuccessful pseudo tests and ancestors used by child and descendant selectors.
  Reset those bits only when resolving the whole subtree. This avoids restyling a large list when
  the pointer crosses an unrelated ancestor.
- A cached flex subtree keeps its rounded child coordinates if its absolute unrounded origin has
  stayed fixed. Revisit children after a layout pass or a fractional shift of that origin.
- Set `VisualElement.inert` to take an entire group out of picking and focus while it slides or
  fades. Its styled enabled state stays intact. A hidden ancestor blocks keyboard focus.
  Setting inline display to Flex and focusing a child in the same callback still works.
- A camera with `retainTargetRenderer` keeps its renderer and passes while disabled. The default
  still releases them. `Renderer.RequestTargetRender` draws a texture camera once before the next
  screen view and coalesces requests with a regular draw. Clear or replace the target to drop the
  retained output. Renderer disposal and scene invalidation clear the requests and resources.
