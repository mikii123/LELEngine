## Timeline (Unity's Timeline with Audio Studio's logic; 2026-11-02)

- The user's ask: "just Unity's Timeline, extended with what FMOD / Audio Studio has: transitions, regions, markers,
  parameters"; each animated object a channel, any object of the scene (not only children), identified not by name;
  during playback only the properties with keys are overridden; recording, values exposed by custom scripts too. Their
  correction while it was built: not a whole FMOD-style window, no deck, no snapshots; a plain editor panel.
- Runtime in `LELEngine/Animation`: `TimelineAsset.cs` (".timeline", JSON in the project, binary in builds, same cache /
  stamps / `ApplyBytes` as clips: `TimelineChannel` (name, color, mute, solo, clips), `TimelineClip` (a clip placed:
  `start`, `length`, `startOffset` = trim, `speed`, `loop`, `fadeIn` / `fadeOut`, `conditions`), parameters, markers; the
  markers, parameters, conditions, fades and `BeatGrid` are the audio model's classes (`AudioMarker` etc.: pure data,
  nothing of sound)), `Timeline.cs` (the component: `asset`, `playOnAwake`, `updateMode`, `ignoreTimeScale`, `speed`,
  `endBehaviour` Hold / Restore / Loop, `Play` / `Stop(fade)` / `KeyOff` / `SetParameter` / `SetBinding`, events and
  `ITimelineReceiver`), `TimelinePlayer.cs` (the playback, also the editor's preview). `AnimationSystem` ticks timelines
  after the scene's animators, so they override them.
- Identity: `GameObject.Id` (random 64 bits, in the scene file, stays through renames and reparenting) was there
  already; scene references are written by it. `TimelineBinding` (on the component, not the asset: an asset knows no
  scene): `channel` id + `target` reference (`{"$ref": id}`: copies of a subtree, prefabs and undo work as for every
  reference) + `targetId` / `targetName` as plain values (`OnBeforeSerialize`), so a lost reference (another loaded scene,
  a deletion undone) is found again (`ResolveTarget`, `SceneManager.FindObjectById`, new) and a missing one still has a
  name. A clip's own bindings keep their paths: a timeline-recorded clip has path "" (the channel's object itself); an
  existing .anim with child paths still works by name below the channel's object. An object has one channel (the window
  refuses a second; two channels on one object work, later wins, but their base values mix).
- Playback (`TimelinePlayer`): a port of `EventPlayback`'s cursor to ticks (48000 per second): `Step` stops at every
  boundary (`NextBoundary`, `HandleBoundary`), loops first, then transitions, pending quantized transitions, clips ending,
  clips starting, sustain points. Loop regions (conditions, `MaxLoops` = jumps per pass), transition markers and
  regions (conditions, probability, quantization on the tempo markers' grid, `Crossfade`: old voices release while new
  ones attack), destination markers (`MarkerReached`), sustain points (`KeyOff`; clips keep playing), jump to End. A
  `Voice` per pass of a clip. Not ported on purpose (the user's "no deck etc."): transition timelines (`Crossfade`
  instead), parameter sheets, automation curves, playlists, scatterers, nested timelines, AHDSR, effects, buses, snapshots.
- What is written (`ChannelRuntime`, one `PoseLayout` per channel; `ClipSampler.Sample` got an `under` argument: a channel
  without keys, only x of a position or y of an Euler rotation, samples as the value underneath):
  - base value = what the property holds without the timeline. `RefreshBase` each frame: current != last written means
    someone else wrote it: that is the base now and the property is free again (`written` and the hold cleared).
  - `Write`: playing clips averaged by weight, over the underlying value (hold, else base) as far as they cover it
    (`cover` = sum of weights, at least 1 is theirs alone). A property never played is never written. Writes read back
    (setters that clamp or normalize do not look like outside changes).
  - Hold: a clip ending without a fade out leaves its last value (`CaptureHeld`); `ResolveHeld` recomputes it after every
    jump, so the pose at a position does not depend on how the cursor got there (a loop back, a seek).
  - Overlap: partly overlapping clips crossfade (`TimelineChannel.GetFades`), but only between each other: the end of
    the first is a share (`OverlapShare`), not a fade to the base, so a property only the first has keys for stays at its
    key and then holds (the first version faded it back to the base: a ship flew back to its start); one only the second
    has fades in. An explicit fade out does go back to the base. `Restore` / Stop in the editor put back the base values
    of what was written. A live edit rebuilds (`EnsureCurrent` by asset + clip versions + targets), carrying base values
    over by channel and slot; what no clip animates any more goes back at once.
- `[Animatable]` (`Mono/Attributes.cs`, also a display name): private, unserialized or hidden fields and properties
  exposed to animation (`AnimationBinder.CollectExposed`, `ResolveMember` finds marked private properties). Public and
  serialized values were exposed already.
- Editor in `LELEngine.Editor/Animation`: `TimelineWindow` partials (IEditorPanel "Timeline", Window > Timeline, double
  click a .timeline, or select an object with a Timeline; Project panel: Create Timeline; no asset: "Create Timeline"
  makes component and asset): `TimelineWindow.cs` (host / document, toolbar, parameters as sliders, preview), `.Canvas.cs`
  (ruler, logic lane drawn with `StudioUi`'s shapes, channel headers S / M / R + object field + activity bar, clips with
  curves and key ticks, expanded rows of keyed properties with draggable diamonds, all mouse input), `.Edit.cs` (popups on
  right or double click instead of a deck: `DrawMarkerPopup`, `DrawClipPopup`, `DrawParameterPopup`; every other
  command). `TimelineDocument` (+ `TimelineRecord`: one undo step holds the asset, the clips keyed and the component's
  bindings), `TimelineComponentInspector`. Edit mode: any playhead move starts a preview (`TimelinePlayer.Preview`: no
  events), Stop restores; the scene save restores around the write (`BeforeSceneWrite`), play mode ends it first. Play
  mode: the window follows `host.Player`. The timeline and the clips keyed are written when an edit ends; the bindings
  live in the scene, saved with it. The host is found again by id after play mode, undo and reloads; a script reload
  clears the cache and loads the document again (`OnDomainUnloading`). Files changed on disk: `ReloadChanged`.
- Record (`TimelineRecorder`): watches the armed channels' objects: active, transform, serialized fields of every
  component, [Animatable] members (`GetAnimatableProperties(component, false)`: no C# properties, mostly the same values
  again), whatever the clips already key. Paused (and the game not running: there scripts change everything): a value
  that differs from the last pose becomes a key at the playhead, into the clip under it or a new `<Timeline> Clips/<Object>
  Recorded.anim`; a property new to the clip also gets its old value at the clip's start; the object is put back at
  once, so the base stays its own value and Stop restores. `Resync` after a seek: a pose written by the window is no
  change. Playing: the armed channels stop writing (`SetCapture`), `Persistent` keeps the player past the content, keys
  at the frame rate at the real tick times only while a value changes, `Simplify` thins them when it ends (line within
  0.2 % of the range), edit mode restores the objects. Works in play mode: the recording lands in the asset and stays.
- Verified (2026-11-02, probes in two throwaway projects): batch `-executeMethod
  TimelineProbe.Run`, 121 checks (keyed properties only, a script's writes before / during / after, partial channels,
  fades, overlaps, loops, transitions, quantization, crossfade, sustain, clip conditions, trim / speed / loop, seeks,
  end behaviours, [Animatable], events and markers, live edits, discrete kinds, rotations, mute / solo, identity,
  JSON / binary round trips, scene reload, a copied subtree). GUI editor with `exec` probes injecting `ImGui.GetIO()`
  mouse events: scrub, move / trim / fade / reassign clips, regions, popups, keys, parameters, playback through loop /
  transition / sustain, Stop restoring, recording paused and playing, undo of all of it, scene save without preview values
  (57 checks); play mode (13: play on awake, binding in the game's copy, markers, recording a script in the game,
  back in edit mode); hierarchy and project drops, a file changed on disk (9); scrubbing while recording, [Animatable]
  recorded, the logic menu (11); deleted object + undo, rename + reparent, the clip's file after a recording, Create Timeline (12). A built game
  (`-build`): binary .timeline and clips shipped, loop / transition / sustain and markers in `Player.log`. A real game
  project's 462 tests pass and the window opens in it. Canvases are not elements: test with injected mouse events and reflection on the window's fields. Play
  mode reloads the scripts: a probe's types go stale there (`AddComponent("Name")`, not `AddComponent<T>`).
- Known limits: a Timeline inside a prefab instance shows `targetId` / `targetName` as overrides (hidden fields, harmless);
  undoing a recording leaves the new .anim file behind (unused).
- A handler that swaps the asset (nightly fix, 2026-12-21): `Timeline.Tick` read `player.IsPlaying` after `Advance`, whose
  markers' and animation events' handlers may set `asset` (the player dropped) or destroy the timeline: a
  NullReferenceException logged by `UpdateTimelines`, or the new asset's player taken for the one that ended. Only the
  player that was advanced ends its playback there.
