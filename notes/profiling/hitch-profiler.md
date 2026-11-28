## Hitch profiler (FrameProfiler, 2026-11-19)

- `LELEngine/Mono/FrameProfiler.cs` (public, static): where a frame's CPU time went and what was done for the first
  time in it. Off unless asked for: `LEL_HITCH=1` (or a threshold in ms, default 25; a frame is a hitch when it is
  over that and over 1.7 x the median of the last 32), `LEL_HITCH_EVENTS=1` (every event as it happens, also outside
  frames and on worker threads), `LEL_FRAME_TRACE=file.csv` (a line per frame), `LEL_HITCH_LOG=file` (reports and
  events there: a console line costs a call stack in the hosts' logs, which would be measured), `LEL_HITCH_JIT=1` (a
  line per method the runtime compiles, with its thread and tier, stamped with the profiler's clock: which code ran
  for the first time in a hitch). `Configure(...)` sets the same from code.
- Frames: the hosts call `BeginFrame` / `EndFrame` (`GameHost`, the editor's `MainWindow`); scopes
  (`using (FrameProfiler.Begin("name"))`, the main thread's, free when off) are marked in the hosts, `Scene.UpdateScenes`
  (phases, each lifecycle callback kind, the physics step, the lists' rebuild), `Renderer` (every pass),
  `Prefab.Instantiate`; waits that are no work (`AddWait`: the swap, the wait for frames queued before a resize) are
  taken out. Events (`Event` / `EventSince(Timestamp, ...)`, any thread): asset loads over 0.2 ms with who asked (a
  load, or "the running game": a first use in a frame), shader programs (source read, binary cache hit, compile
  submitted, waited for, binary saved), textures (header / file read, decode, import waits, uploads), meshes, models,
  materials, prefabs (file resolved, instantiation data built), instantiations, scene reads and starts, distance
  fields, effect graphs, the clouds' programs, callbacks over 1 ms. Texts built with formatting are behind
  `if (started != 0)`: nothing is built when the profiler is off.
- A hitch report: the scope tree, the frame's events with their sum, the GPU passes (timer queries, a few frames
  old), the JIT's methods and time on this thread and on every thread, GC counts and pause, bytes allocated, and when
  a thread that only sleeps 1 ms at a time woke much later than usual, a line saying the process was held up from
  outside. `Write(text)` adds a line to its log (a test's marks), `ResetStatistics` / `WorstFrameMs` / `HitchCount`
  measure a stretch.
- The player's `exec=Namespace.Type.Method` (test hook, `Program.InstallTestHooks`): calls a static method of the
  game's scripts in the game loop's first frame (a scripted scenario of a built game).
