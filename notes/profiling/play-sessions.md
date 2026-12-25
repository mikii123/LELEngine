## Play session recording (PlaySessionRecorder, 2026-11-26)

- The user's ask: every play mode session written to a file on a thread of its own (the debug overlay's numbers, the
  logs, more that could help), kept in Library for X days, whether to record and how long set in the editor's
  preferences; so a problem seen once and hard to reproduce can be looked at afterwards. And (their remark while it was
  built) every log line says which frame it came from, to be read against the frames' CSV.
- `LELEngine.Editor/PlaySessions`: `PlaySessionRecorder` (main thread, `EditorApplication.Sessions`), `PlaySessionWriter`
  (a thread per session: `Add` only queues, it writes four times a second, so a crash loses at most 250 ms; numbers
  formatted into buffers, events through one `Utf8JsonWriter` into an `ArrayBufferWriter`: little garbage, which would
  stop the game's thread too), `PlaySessionStore` (folders, retention, listing), `PlaySessionRecords` (the row struct,
  the event classes). Folder per session: `Library/PlaySessions/yyyy-MM-dd_HH-mm-ss <Scene>/`:
  - `frames.csv`: a row per frame of the game (playing, or a Step: `state` step; paused frames have none). The
    overlay's sample (`GameViewStats.Newest`, `Taken`: frame, game update, Game view render CPU / GPU, allocated,
    collections) and the views' statistics (draw calls, indirect, triangles, opaque / transparent / culled renderers,
    GPU instances, lights; empty when the Game view did not render: batch mode renders it only for captures), the Scene
    view's render, the swap's wait (`Time.swapMs`), the process's allocations, GC pause, methods JIT-compiled and their
    time (all threads), `Time.deltaTime` / `timeScale`, four times a second the scenes' objects, updating components,
    2D bodies, particles, heap, working set, thread pool threads and queue; the main camera's position, the mouse.
  - `events.jsonl`: an object per line, `t` (seconds), `row` (the frames.csv row of the frame it happened in: the row
    that frame gets when it ends; row 0 is the frame that entered play mode, so the script reload, the scene's load and
    its Awake / Start are in it), `frame` (`Time.frameCount`), `kind`: `log` (every console entry from `ConsoleLog.EntryAdded`,
    game and editor, type, source; warnings / errors / exceptions with their whole stack, plain ones with the first
    line, `at`; a console write whose stack lines came after it is raised again with the same `id`: keep the last),
    `input` (keys and mouse buttons down / up, wheel, the input system's actions that changed, "Player/Action" with
    several players; read in `SampleInput` before `Input.EndFrame` into buffers that do not allocate), `state` (paused,
    resumed, step, scripts reloaded, editor in front / in the background, ended), `scene`, `view` (the Game view's
    size changed), `gpu` (its passes once a second), `hitch` (over `FrameProfiler.ThresholdMs` and `SpikeFactor` x the
    median of the 32 before), `hitchReport` (the hitch profiler's report, `FrameProfiler.HitchReported`), `controller`,
    `crash` (an exception nobody caught: written at once, the session ended "crashed").
  - `session.json`: written at the start with `"ended": null` (where it ran: project and its git branch / commit read
    from `.git` files, the game scripts' assembly MVID, the editor's version, build time and git state, process id and
    start, command line, automated / batch, Reload Scripts On Play, Maximize On Play, overlay, Always Refresh, machine,
    CPU, memory, GPU API / vendor / renderer / driver, super sampling, fixed and maximum delta time); at the end again
    with `ended`, `endReason` (stopped, the project closed, the editor closed, crashed: ..., writing failed) and
    `summary` (frames, game frames, paused seconds, frame / update / GPU ms average, p50, p95, p99, max, hitches, the ten
    worst rows, messages per type, first error and exception, scenes, peak heap and process, collections and their
    pause, MB allocated, JIT methods).
- Hooks: `LeaveEditScene` begins (it holds the edit scene anyway; `EnterPlayMode`'s own frame must not, for the script
  reload's leak check), `ExitPlayMode` ends, `RenderViews` / `FrameWithoutUI` give each frame's row after the overlay's
  sample, `Update` / `Step` sample the input, `TogglePause`, `Step`, `ReloadSceneAround` note; `CloseProject` and
  `Dispose` end it with their reason, `Dispose` waits up to 3 s for the writers. `AppDomain.UnhandledException` /
  `ProcessExit` end and flush too.
- Preferences > Play Sessions (`PlaySessionPreferences`; since 2026-12-21 the project's own, in its
  `UserSettings/Preferences.json`, a session's upload keeping its project's server: `notes/editor/user-settings.md`;
  preferences.json for every project before): Record (on), Hitch reports (on: the
  recorder switches `FrameProfiler` on for the session alone, with `FrameProfiler.WritesReports` off so the reports go
  into the session and not into the console line by line; LEL_HITCH from outside is left alone; `Configure("0")` now
  closes the open frame and ends the stall thread), Keep for (days, 1..90 on the slider, 365 in the file), Size limit (MB,
  2048, 0 none). Below: the project's sessions (started, scene, length, average and worst frame, hitches, errors,
  how it ended, Show in Explorer), Open Folder, Refresh, Delete All (asks). Changed days or size apply at the next project
  open or session end, never while the slider moves. Automated runs record only with `preferencesfile=` (as they save no
  other preference). Test hook `preferences=N;PlaySessions`.
- Retention (`PlaySessionStore.Maintain`, a worker thread, at project open and after each session): sessions older than
  the days go, then the oldest while all exceed the size; a folder being written is never touched. Sessions an editor
  never ended (`"ended": null` and no live process with that id and start time) get `"interrupted": true`, the reason and
  `lastRow` / `lastFrameSeconds` from frames.csv's last whole line: a crash shows in the list (red) and says where to look.
- Verified (780M, New Frontier's Flight, batch editor with `preferencesfile=` and CLI): a 16 s session with keys (W ->
  Move Vertical 1, Space -> Thrust), pause, two steps, a Game screenshot: 109 rows (2 `step`), 268 logs each with its row,
  6 hitches, the profiler's report of row 1 (389 ms: Start 149 ms, Prefab.Instantiate x57, Physics2D step) in that row,
  the summary; a fake session 25 days old deleted at the next open; the editor killed mid-play, its session marked
  interrupted at row 219, 7.44 s on the next start; 0 hitch lines in the console; the Preferences section in a layout
  capture. Not checked: the GUI editor by hand (the section's buttons, Delete All's question), a real managed crash, the
  recorder's cost per frame (not measured).
- Seen in the first recording: `Time.maximumDeltaTime` clamped only the fixed steps' accumulator (`Scene.cs`), not
  `Time.deltaTime`: the first frame after entering play mode gave the scripts a 3.7 s delta (the load) while physics
  got 0.1 s of it. Now `Window.OnUpdateFrame` caps the scaled step (the user's go-ahead, as in Unity): `deltaTime` and
  `Time.time`'s advance are at most `maximumDeltaTimeD` (0.1), the same as the fixed steps, so Update and physics stay
  together and a stalled frame slows the game for that frame instead of making it jump; `unscaledDeltaTime` keeps the
  real interval. Players and the editor alike (TestGame's `fixeddt` and the test kit's own steps are not affected).
  Verified: a recorded session's rows after entering play mode show 100 ms where they showed 3730 ms, none over; the
  game's 581 tests pass. A game that sets `timeScale` above 1 with slow frames is capped too (New Frontier sets only 0
  and 1).
- Found on the way (the user saw it): a batch editor with `-logFile` and a console window of its own (started without
  a parent console, e.g. PowerShell's `Start-Process`) ended every run with an unhandled `ObjectDisposedException`:
  `BatchMode.Run` closed the log file while `Console.Out` was still the tee over it, and `ConsoleHost.Release` wrote
  "Press any key to close." through it (WER events 1000 / 1026, nothing in the log file). `Run` now gives the console
  back its own writers (and `Debug.Output`) before closing the file. Then such an editor started with its window hidden
  (`Start-Process -WindowStyle Hidden`) waited for ever for "any key" in a console nobody sees: `ConsoleHost.Release`
  waits only when its console window is visible (`IsWindowVisible`). Verified: `-runTests -logFile` started hidden
  exits by itself (code 0, 11 s), no crash event. Start agents' batch editors hidden: a console window of its own
  shows on the user's screen otherwise.
- That was not enough (2026-12-14, the user: two editors hung although both sessions had closed them): agents started
  `LELEngine.Editor.exe -batchmode -listen` with `Start-Process` and no `-WindowStyle Hidden`, so each had a visible
  console of its own; `quit` ended the work (`[Batch] Done` in the log) and the process then waited for "any key" for
  ever. Now `ConsoleHost.Release` waits only for a person: a console made for the process (`AllocConsole`) whose parent
  is the desktop's shell (Explorer: a shortcut, a double click; `StartedFromDesktop`, the parent's id from
  `NtQueryInformationProcess`, a reused id refused by its start time), checked when the console is made, and visible.
  Anything a script, an agent or a tool starts never waits, hidden or not. Verified: a `-listen` editor started with
  `Start-Process` (its own console, minimized) exits at once on `quit` from the CLI; `-help` the same; `-help` from a
  shortcut opened through Explorer still waits for a key.

### More per frame: the display's side, the fixed steps, the game's own values (2026-12-08)

- The user's ask, after a session where a game was seen stuttering at half its speed while every number recorded was
  even: record more, also for other causes, as it is hard to reproduce; and nothing of it may cost a built game.
- frames.csv has 24 more columns at the end (readers take columns by their names; the server's three files are the
  same): `game_time`, `fixed_steps` and `fixed_alpha` (`Time.fixedSteps`, `Time.fixedInterpolation`, set by
  `Scene.UpdateScenes`), `teleports` (bodies put somewhere without the simulation this frame: `Rigidbody2D.Teleports`,
  counted in `Teleported`); `present_ms` (between the last two swaps as measured: `Window.LastPresentInterval`;
  `delta_ms` is that made even), `refresh_hz` and `pacing_debt_ms` (the frame pacing's; since 2026-12-14 the refresh
  as it measures it, `FramePacing.MeasuredRefreshPeriod`); `scan_line` / `scan_vblank`
  (where the window's monitor was scanning when the frame's swap returned: `Window.Presented`, a hook the recorder
  sets, reads `D3DKMTGetScanLine` at once, ~11 µs), `compositor_hz`, `compositor_frames` (frames DWM composed since the
  row before), `compositor_phase` (where in DWM's refresh the swap returned, 0..1: `DwmGetCompositionTimingInfo`, no
  window, the compositor's own); `start_ms`, `fixed_ms`, `physics_ms`, `update_cb_ms`, `late_update_cb_ms`,
  `editor_ui_ms` (the hitch profiler's parts of the frame so far: `FrameProfiler.PartMilliseconds`; the recorder has
  the profiler on unless Hitch reports is off) and `stall_ms` (how late its 1 ms sleeper woke since the frame started:
  the machine held up; `FrameProfiler.StallMilliseconds`); `cpu_process_pct` (of every core) and `cpu_system_pct`
  (`GetSystemTimes` / `GetProcessTimes`), `vram_mb` / `vram_budget_mb` (VMA's device local heaps:
  `VulkanDevice.DeviceMemory`), four times a second; `probes`: the game's values, "name=x y;name=x" (`FrameProbes`).
  The Windows reads are `DisplayTiming` (`LELEngine.Editor/PlaySessions`); elsewhere the columns stay empty.
- `FrameProbes` (engine, `Mono/FrameProbes.cs`): `Set(name, float | Vector2 | Vector3)`, up to 32 a frame, a name set
  twice keeps the last; `Recording` is true only while the editor records, so a game calls it every frame and it
  returns at once. Queued with the frame's row under one lock (`PlaySessionWriter.Add(frame, values)`), so the
  writer's drain never parts a row from its values.
- events.jsonl: `display` when the session starts and whenever it changed (looked at once a second through a hash of
  it; names read only then): every monitor (name, place, size, Hz, primary), the window's monitor and its GDI device,
  the window's place, size and state, focus, vsync, the compositor's rate; since 2026-12-14 `presentation`, how the
  frames reach the screen (`DeviceCapabilities.Presentation`: on Vulkan through DXGI or a Vulkan swapchain and why,
  after the monitor's blank or not: `notes/device/dxgi-presentation.md`). The scan line follows the monitor under the
  window's middle (`Window.MonitorAtCentre`, also the frame pacing's refresh).
- session.json: `settings.vsync`, `settings.framesInFlight`; the summary `presentMs` (statistics), `fixedSteps` (frames
  with 0, 1, 2, 3+ steps), `teleports`, `worstStallMs`, `peakVramMB`, `displayChanges`; the files' description names
  the new columns.
- A built game: what runs there are two stores a frame in `Scene.UpdateScenes`, an increment per teleport, a null check
  of `Window.Presented` after each swap and the game's `FrameProbes.Recording` check; the rest is the editor's and only
  while it records. Not measured in a running game (reasoned from the code).
- Verified: the engine, the editor and the game's scripts build (0 errors); the writer alone (through reflection,
  scratchpad harness): 5 rows with values, a display event, the end, every row 63 fields as the header, names with
  forbidden characters written with '_', NaN as "nan", the summary's new numbers; `DwmGetCompositionTimingInfo`'s
  struct (292 bytes, pack 1) and `D3DKMTGetScanLine` on both monitors of WORKSTATION offline (74.97 Hz with 1492 lines,
  240 Hz). Not checked: a recorded play session in the editor (the user plays it), the GUI's columns in a real stutter.
- Found with it on WORKSTATION: DWM composes at 240 Hz (the second monitor) while the editor's is 74.97 Hz, which GLFW
  reports as 75 (the pacing snaps to 13.333 ms against 13.339 real: its debt pays the 0.006 ms back).

### What the display showed of the presents (2026-12-19)

- The user's ask, after a session whose swaps and steps were even while small hitches were still seen: the
  swapchain's statistics in the sessions, "z minimalnym narzutem na performance". A swap's return says when a frame
  was handed over, not whether the screen showed it: a frame handed over late can be shown a refresh later, or never
  when the next one overtakes it (`notes/device/dxgi-presentation.md`, "A late frame does not wait for another blank").
- Engine: `GraphicsContext.TryGetPresentStatistics(out PresentStatistics)` (`Windowing/WindowSystem.cs`; false by
  default), on Vulkan from the window's DXGI swapchain (`DxgiPresenter.TryGetStatistics`:
  `IDXGISwapChain::GetFrameStatistics` and `GetLastPresentCount`, places 16 and 17 of the interface's table): the
  number of the last present made, of the newest present the display has shown, the display's refresh count at the
  one that was first shown at, the refresh count and time of the blank the system last timed. Nothing calls it but
  what records: a built game never does.
- frames.csv, five columns before `probes` (68 in all): `present_id`, `shown_id`, `shown_refresh`, `sync_refresh`,
  `sync_ms` (how long before the swap's return that blank was: how late in its refresh the frame was handed over).
  Read in `FillClockAndDisplay`, the frame's render after the swap, once a frame with a new present: read right after
  the swap (at the blank, where the system counts too) the count of shown presents went up by 0 and by 2 in turn on
  a calm run. From a row to the next: `shown_id` up by 1 with `shown_refresh` up by 2 is a frame shown twice,
  `shown_id` up by 2 with `shown_refresh` up by 1 a frame never shown.
- session.json's summary, `shown` (only when statistics were read): `presents`, `refreshesCounted` (the display
  counts refreshes at all), then `refreshesRepeated` and `presentsNeverShown`, `shownPerFrame` (frames in which the
  shown count went up by 0, 1, 2, 3+), `breaks` (the counts started again: another swapchain). Summed up on the
  writer's thread.
- The cost, measured (780M, TestGame's `pacinglog=`, which writes the same numbers and the read's time): 3.3 µs
  median, 10 µs at the 95th percentile, 44 µs at most, once a frame while a session records.
- Verified on the 780M: TestGame visible, calm and with `busy=13,17`: the ids two or three presents apart (the
  display is that far behind the last present); a GUI editor started with `focus=0` and `preferencesfile=`, 5 s of
  play through the CLI: 68 fields a row, the ids in every row, the summary's `shown`. The game's tests not run again
  (no game code changed).
- Not known yet: this machine's display is a virtual one and reports no refresh counts (`shown_refresh`,
  `sync_refresh` 0, the sync time 0: `refreshesCounted` false), so the repeated and never shown counts were never
  seen with real numbers; whether a real monitor's are right is for the first session from one (the desktop, 95 Hz).
  If they are 0 there too, only `shown_id` against `present_id` is left, which the place of the read blurs.
- They are real on the desktop's monitor (2026-12-25, 94.99 Hz). 54,000 presents of heavy sessions, handed over at any
  moment of the refresh: from 0 to 4 ms after the blank 82..97 % were shown at the next refresh, at 7 ms about half,
  past 9.5 ms under a tenth. So frames in time are far from the late edge. The early one, the end of the blank they
  are handed over in, no count here shows ("The mechanism" in `notes/device/dxgi-presentation.md`).
- `compositor_frames` says nothing about the screen (2026-12-25): the count goes up by one per call of
  `DwmGetCompositionTimingInfo`, not per frame composed (25 calls in 2.5 s on an idle desktop: 26). Its 2 once a second,
  in every session, is `CheckDisplay`'s own second call. The column is still written.

### What the monitor scans out (2026-12-25)

- For a stutter that is seen while every number above is even. Windows' own display events, recorded without
  administrator rights (the account is in Performance Log Users): `logman start NAME -ets -pf providers.txt -o x.etl`,
  `logman stop NAME -ets`, `tracerpt x.etl -o x.csv -of CSV -y`. A second is about 5 MB. The PresentMon that comes with
  NVIDIA FrameView ends at once without elevation.
- The providers' file, a line each (GUID, keywords, level): DxgKrnl `{802ec45a-1e99-4b83-9920-87c98277ba9d} 0x1 4`,
  Dwm-Core `{9e9bba3c-2e38-40cb-99f4-9e8281425164} 0x12000F 5`, Win32k `{8c416c79-d49b-4f01-a467-e56d3aa8234c} 0x1000 5`.
- What to read: DxgKrnl 273 (VSyncDPCMultiPlane) at every refresh, the present id on each plane: the id of the refresh
  before is the same picture shown again. 259 the flips (plane, rectangle, present id), 266 frames flipped past the
  compositor (`PresentCount`: independent flip, an overlay plane), Dwm-Core 196 the frame of a swapchain the compositor
  used, 24 and 172 frames it calls late itself. 181 is the start of the blank, 386 each flip as the driver gets it: its
  last field is the interval target, 1 to wait for the next refresh, 0 to be latched at once.
- Seen on the desktop: the driver puts single windows on an overlay plane of their own (multiplane overlay, plane 1),
  other windows on the compositor's plane 0.

### Play session server, remote sessions for agents (2026-11-28)

- The user's ask: the play sessions sent to the portal's debug tracing, set up in the editor, so an AI agent driving an
  editor through the CLI has access to remote play sessions. The server is the lelware portal module `NewFrontier`
  (private modules repo), route `api/newfrontier/play-sessions`, the same access keys as the library cache
  (`NewFrontier:Keys`); it puts each session's console messages into the project's debug tracing.
- `session.json` has `"id"` (a GUID, `SessionHeader.Id`); a session recorded before has a stable id made from machine,
  start and pid (`PlaySessionServer.IdOf`). Listings carry `Id` and `SentTo` (the address in the folder's `server.json`).
- Preferences > Play Sessions > Server (`PlaySessionPreferences.Upload / ServerUrl / AccessKey`): Upload sessions,
  Address (`https://host/api/{project}/play-sessions`), Access key (password field, Show), "Use the cache server's
  project and key" (shown when the cache server's address ends in /library-cache: the last segment swapped, its key),
  this session's sent / waiting / failures and the last error; the sessions table's Sent column (tooltip: address, id).
- `PlaySessionServer` (`LELEngine.Editor/PlaySessions`): `Send(folder, force)` = `POST {url}` `{id, session}`, then each
  of session.json / events.jsonl / frames.csv gzipped `PUT {url}/{id}/files/{name}.gz` (`X-Content-SHA256`), then
  `POST {url}/{id}/complete` (the server traces the messages once per session) and the folder's `server.json`
  (`{url, id, sent, traceEntries}`). Not a session still recording, nor one sent to that address, unless forced.
  `OfferPending` (from `PlaySessionRecorder.MaintainLater`'s worker, after `Maintain`: at project open and after each
  session) queues every session of the last KeepDays not sent to the current address that ended or was marked
  interrupted, or that this editor's writer is finishing (the sender's thread waits up to 120 s for it); a session
  another editor records now is left. Unreachable: one warning, the queue dropped (the next offer queues it again), not
  sent for 60 s; 401: one warning, nothing sent until the preferences change. Reads: `List`, `Describe`, `Fetch` (into
  `<project>/Library/RemoteSessions/<id>/`, each file's hash checked, unpacked: the layout of a local session).
- The queue dropped when the server is unreachable takes its folders out of the set of queued ones too (fixed
  2026-12-18): before, they stayed in it, so every later offer skipped them and they were never sent until the editor
  restarted (the one being sent left the set; the others waiting behind it did not).
- CLI (`AutomationCommands`, help text): `sessions [N] [--errors] [--remote [--machine M] [--scene S]]` (a line each:
  start, id, scene, length, frames, average / worst frame, hitches, errors, warnings, machine, how it ended; local ones
  also their folder and "sent"), `session <id|folder|latest> [--remote]` (its line, files, whole session.json; local:
  its folder), `session fetch <id>`, `session upload <id|folder|latest|all> [--force]`. HTTP runs on a worker
  (`Task.Run`), the editor keeps drawing. Read-only commands (no `NotifySceneChanged`).
- Sessions played on other devices can be downloaded from the portal through the automation (the user's note,
  2026-11-28): every machine whose editor uploads to the same project's address lands there, so an agent on this
  machine finds them with `sessions --remote --machine M` (or `--errors`, `--scene S`), reads one with
  `session <id> --remote` and fetches it with `session fetch <id>` into `Library/RemoteSessions/<id>/`, where it reads
  as a local session (session.json, events.jsonl, frames.csv). The way to look into a hitch or an error the user hit on
  another machine (the Intel laptop) without asking for files.
- How another machine's sessions were fetched (2026-12-19, the user: "pobierz playsessions z mojego desktopa"): a
  batch editor on the game's project folder (the one with Project.json, not the repository's root), hidden, with
  `-listen` and `preferencesfile=` naming a copy of `%APPDATA%\LELEngine\Editor\preferences.json` (an automated
  editor reads no preferences otherwise, so it has no server address or key; a copy, as the editor writes the file it
  is given); then `sessions 40 --remote` (the machines' names are in the lines: the desktop is DESKTOP-MIKI, 95 Hz;
  WORKSTATION the two monitors), `session fetch <id>` for each, `quit --discard`. What to read first in frames.csv
  for a pacing report: `present_ms` against the refresh (`refresh_hz`), `delta_ms`, `pacing_debt_ms`, and
  `frame_ms` - `swap_ms` (the frame's CPU side against the refresh).
- Verified 2026-11-28 (Debug editor, batch `-listen` with `preferencesfile=`) against the module in a test host (real
  `ProjectStorageService`, throwaway Postgres + Silo, a recording fake `IDebugTraceService`): play, `exec` of a script
  logging a warning, an error and an exception, stop: sent by itself; `sessions --remote`, `session <id> --remote`,
  `session fetch` (the three files byte-identical to the local ones), `session upload latest` ("sent already"),
  `--force` (sent again, no duplicate traces: 9 = 8 messages + the summary, levels Log / Warning / Error / Exception with
  stacks, row / frame / source; context machine, "LELEngine Editor", OS, version, session id); the editor killed in
  play mode: the next start marked the session interrupted and sent it (Error summary, 100 frames, the 2 errors counted
  from its events); keys: none 401, read-only 403 on POST, bad id / file name 400. The Preferences section in a layout
  capture. Not checked: the real portal's `DebugTraceService` with these batches, Cloudflare in front, a long session's
  sizes.
