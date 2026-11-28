## Surface cache atlas full: asked once a frame for nothing, no line per object (2026-11-20)

- Found with the measurement above: a Lumen scene of 4,096 GI objects had 136 ms of CPU work a frame in a built game
  (330 ms in a batch editor), all in `LumenScene.Update` (the frame trace named `Render > GlobalSDF`, the pass that
  calls it first). The 1024 x 1024 surface cache atlas holds the cards of 2,485 of its objects; for each of the other
  1,600 `SurfaceCacheAtlas.GetOrAllocate` ran again every frame: made its cards, took the room of those that still
  fitted for nothing, and wrote "[SurfaceCache] Atlas full, object without cards" with `Console.WriteLine` (881,914
  lines, 43 MB, in one run of about 550 frames; 85 to 200 microseconds per such object and frame). The distance field
  itself did nothing in those frames (static field built, nothing dynamic).
- Now: the six card sizes are worked out first (`CardSize`) and tried on a copy of the shelf state: all six fit or
  nothing is taken or made (an object without cards costs a few sums a frame, and nothing is kept per such object:
  spawned and destroyed ones leave nothing behind). One warning per atlas says how many objects fitted and what to
  change (Surface Cache Atlas Size, Texels Per Meter, Contributes To GI). An object without cards gives the GI no
  bounced light, as before. Mixed sizes fare better than before: a large object that does not fit no longer takes
  the room smaller ones after it could use.
- `LumenScene` allocates nothing per object in a frame: its `SceneObject`s are pooled (slot i of every frame is the
  same instance; unused ones let go of their renderer) and the object table's rows are one array that only grows
  (it was a `List.ToArray()` of 1 MB a frame); the buffer is sized to the array, so it is re-specified as rarely.
- Measured after (780M, the same scene, a built game): CPU work 11.4-11.5 ms a frame (136), GPU 16.7-17.2 ms (39.5),
  2 KB allocated a frame (1,825), 58 frames a second (7); `LumenScene.Update` 3.8-4.1 ms for the 4,098 objects in a
  batch editor (330). The frame at number 60 against the old engine's: mean 0.073-0.076 of 255, as two runs of the
  same build differ (0.067-0.069; this scene's frames are not repeatable to the bit). The static batching probe as
  before (15 of 15, pictures with and without batches within 1 of 255 after the first play), New Frontier's 510
  tests pass and Flight plays in a batch editor without errors or warnings (its log never had the line: its scene
  has no surface cache).
- Not done: cards are still never given back while a scene lives (a destroyed renderer's six cards stay taken until
  `Renderer.InvalidateSceneCaches`), so a long session that makes and destroys many GI objects ends with a full
  atlas and new objects without cards; it no longer costs frame time. What is left per object and frame in
  `LumenScene.Update` (about a microsecond: transforms, the inverse matrix, the material's colours looked up by
  name) is paid for static objects too.
