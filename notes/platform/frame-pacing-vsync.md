## Frame pacing and vsync (2026-11-12)

- A game reported "stuttering". Measured (a probe recording every frame's wall interval, `Time.deltaTime`, GC, and how
  far the camera moved; scratchpad `stutter/` of session 7fcb5476): each frame advanced the game by the time of the
  frame before, measured when the update started, so with the CPU's noise in it. Under vsync at 60 Hz (the editor) the
  display showed frames evenly while `deltaTime` went from 13.6 to 20.2 ms: a camera at 78 m/s moved 0.9 m in one
  frame and 1.8 m in the next (camera step vs its median: p99 27 %, max 37 %). The player had vsync off: 160 fps on a
  60 Hz display, so the frames the display picked were 12 to 19 ms of game time apart. No GC or allocation spikes.
- `Window.NextDeltaTime` (engine): the interval between the last two presents (`MarkPresented` after the deferred
  `SwapBuffers`; under vsync it returns at the refresh) made even by `FramePacing` (`Mono/FramePacing.cs`): the median
  of the last 8 intervals, snapped to a whole number of refresh periods under vsync when that median is within 6 % of
  one (the refresh rate from GLFW's video mode of the monitor under the window's middle, looked at every 120 frames);
  the time this takes away is owed and paid back at 10 % a frame, at most a tenth of the step, and only past half a
  step (the measurements' own noise stays unpaid: a present 23.4 ms then the next 13.4 ms at 60 Hz). The first 8
  frames (start, after a stall) and stalls over 0.25 s pass as measured. `Window.PaceFrames = false` gives the old
  measured `e.Time`. `Present()` (the splash screen) is no frame of the loop and records no present.
- First version snapped each interval on its own (20 % tolerance): where the swap does not wait for the refresh (this
  machine's remote desktop virtual display, frames of 36 ms) it snapped 36 to 33.3 and the paid-back debt made the
  steps uneven again; then a mean of 8 (one loading frame raised 8 steps). Hence median + snap of the median.
- The editor's play mode ticks the scenes with `Time.deltaTime` (it passed the raw `e.Time`, unscaled, while scripts
  read the scaled `Time.deltaTime`).
- `GraphicsSettings.VSync` (Project Settings > Graphics > Display, default on): the player sets `host.VSync` from it
  before its loop (`[Player] VSync on` in Player.log); `vsync=0|1` on the player's command line overrides. The editor
  always had vsync on.
- Results (780M, 60 Hz virtual display): editor `deltaTime` p1..p99 16.62..16.80 ms, camera step max 3.4 %; built
  game, vsync on: `deltaTime` 16.667 every frame after the start, camera step max 2.2 % (the plane's own speed
  change); vsync off: 5.8..6.9 ms, max 17 %. Tests: `FramePacingTests` in the game project (noisy vsync, a missed
  refresh caught up without a step over 1.1 periods, 36 ms frames not forced onto 33.3, no vsync, 60 -> 30 fps, a
  stall). Seen once, not explained: bursts of 40..110 ms frames in the editor with GPU and swap normal (the CPU, other
  processes on the machine?); a second run had none. A probe for that: a thread sleeping 1 ms and recording its
  oversleep, which tells a machine-wide stall from the game's.
- Those `FramePacingTests` were never committed anywhere (looked for in both repositories' histories, 2026-12-14); the
  ones of the section below replace them.

## A compositor's ticks, the display's own rate (2026-12-14)

- Found in a user's play sessions on Vulkan (a 74.97 Hz monitor beside a 240 Hz one, `notes/device/dxgi-presentation.md`):
  the swaps came back on the compositor's 240 Hz ticks, 12.5, 12.5, 12.5, 12.5, 16.7 ms. The median of 8 was 12.5 ms,
  6.25 % off the refresh, just outside the 6 % snap: the steps went 12.5..14.3 ms and the debt was paid back in bursts
  while the display showed one frame a refresh. And where the snap held, it snapped to GLFW's whole hertz (13.333 ms
  for a 13.339 ms refresh): the debt grew 0.006 ms a frame, crossed half a step every ~16 s and from then on was paid
  as a single 5 % step every 1.6 s.
- `FramePacing` now: the rate is the mean of the last 16 intervals (`History`), those beyond 2.5 times the newest 8's
  median left out (`Band`: a hitch and the quick presents after it; two tick lengths in turn, 1:2 at most, are both
  in); under vsync a rate within 6 % of a whole number of refreshes locks onto it (`Locked`, `Refreshes`; it holds
  while within 10 %, `LockTolerance`), and the step is that many periods of the display as measured
  (`MeasuredRefreshPeriod`: the rate over the refreshes, followed over 2 s, within 1 % of the system's; only from a
  history whose intervals are all 0.4..1.8 steps, so a lost refresh is not taken for a slower display; the same share
  every frame: weighed by the interval, the long ticks of a compositor, which raise the mean as they come in, counted
  more and measured the refresh 0.1 % long, found by the tests); otherwise the rate. When the newest 8 intervals' mean
  is 15 % or more off the history's, the rate changed (half the rate) and it is theirs (`RateChange`: the history's
  older intervals held the steps back for a dozen frames, 104 ms owed, against 57 now, as the old median's). A step
  within 25 % of the new value goes over to it over 0.25 s (`StepSettle`: taking or losing a lock), a bigger change is
  taken at once (`JumpShare`: smoothed over 0.25 s of 4 ms frames, another monitor ran the game half a second ahead).
  A display change (`RefreshPeriod` another) starts the history again. The debt is
  smoothed (an eighth a frame) and only what is past half a step is paid back, a tenth of it a frame (at most a tenth
  of the step): a compositor's ticks (a tick early or late in turn) never pay anything, a lost refresh is paid back
  smoothly to the dead band. The play sessions' `refresh_hz` is the measured period.
- Tests (`NewFrontier/Assets/Tests/Core/FramePacingTests.cs`, made presents, deterministic): 20 s of a 74.97 Hz
  display on 240 Hz ticks give steps of its refresh within 0.1 %; a minute of 74.97 Hz named 75 within 0.02 % (no
  kicks); a lost refresh paid back at most 6 % a step, 1 % a frame of change, the measured refresh unchanged; a stall
  passed on and the next 7 as measured; 36 ms frames under vsync at 60 Hz taken as 36; without vsync the mean rate,
  smooth; half the rate followed within 8 frames (within 10 % of two refreshes), never past two refreshes and the
  payback's tenth nor below one, locked onto two within 2 s; another monitor measured anew.

## Refreshes lost in runs: the game slowing down and speeding up (2026-12-19)

- The user's report (DESKTOP-MIKI: one 3440x1440 monitor at 94.99 Hz, i9-11900K, RTX 3080 Ti, Vulkan through DXGI
  paced by the monitor's blank, super sampling 1.78; the editor's play mode, a game's heaviest scene): "gierka zwalnia
  i przyspiesza ... w jednostajnym tempie", "tak jakby coś z tym timingiem który robiliśmy ostatnio do własnego
  swapchaina było nie tak".
- What that machine's play sessions showed (fetched from the portal, `notes/profiling/play-sessions.md`): in the heavy
  scene (8e748d15) 491 of 2917 frames (16.8 %) took two refreshes, in runs (0 to 32 of 48 frames); the frame's CPU
  side (`frame_ms` - `swap_ms`) was 9.06 ms of a 10.527 ms refresh (render 6.45, update 1.7), and a frame whose CPU
  side reached about 10.3 ms lost its refresh. Lighter scenes of the same evening: 5.7 % (6.06 ms, ae1ce855), 0.3 %
  (4.19 ms, 479c1462). `delta_ms` went 9.47..18.88 ms while the screen showed frames for 10.53 or 21.05,
  `pacing_debt_ms` up to 40.
- Two causes. The presentation's: a frame that missed the blank by a hair waited for a whole further one; fixed in
  `VBlankWaiter` ("A late frame does not wait for another blank" in `notes/device/dxgi-presentation.md`), which takes
  most lost refreshes away. The pacing's, below: what it made of the ones that are lost.
- The pacing with refreshes lost in runs: two of 16 moved the mean past the lock's hold (10 %), so the step left the
  refresh and crept after the mean (`StepSettle`, a quarter of a second) while the frames took twice as long: the
  game at half its speed for 0.2..0.4 s, up to 40 ms owed; the debt was smoothed over eight frames and paid a tenth
  of it a frame, at most a tenth of a step, so it was still being paid, on top of a step that was still long, well
  after the run had ended, and then the other way (steps down to 9.47 ms). A slow loop around a quantity that changes
  in a few frames: waves of 0.5..1 s.
- A replay of the sessions (scratchpad tool of session 264349077095: frames.csv's `present_ms` through the committed
  `FramePacing` and the changed one): row i's `present_ms` gives row i + 1's `delta_ms` (reproduced within 0.006 ms
  mean), and that frame is on screen for row i + 2's `present_ms`: a step is made from an interval two frames old
  (the swap is deferred into the next frame, `Window.PresentPendingFrame`), so what a lost refresh takes can only be
  made up two frames after it. The heavy scene, before / after / with the last interval as the step (what a pacing
  can know at best): the game's clock off the display's 17.4 / 7.8 / 5.6 ms rms; the game's speed over 24 frames
  0.83..1.22 / 0.91..1.10 / 0.94..1.08 (sd 0.072 / 0.031 / 0.023), over 96 frames sd 0.021 / 0.0074 / 0.0058. The
  two lighter ones: 23.0 -> 6.6 and 8.5 -> 3.7 ms rms. The last interval as the step is a jump of a whole refresh
  after every lost one (17 % of the frames); the changed pacing's steps are over 1.6 refreshes in 4.9 %.
- `FramePacing` now:
  - On the display's own clock (`OnTheDisplaysClock`: every one of the newest 8 intervals a whole number of measured
    refreshes within 3 %, `WholeTolerance`, and more than half of them the same number) the step is that number of
    refreshes at once, whatever the mean says: the others are refreshes lost, owed. An even turn of one and two
    refreshes has no usual number and a compositor's ticks are not whole refreshes: the mean's, as before.
  - The debt: a third of what is owed past half a step is paid every frame (`Payback`), not smoothed, not capped
    (the smoothed debt, `MaxPayback` and `DebtSmoothing` are gone). One lost refresh: the next step a third of a
    refresh longer at most (17 % from no debt), then 22 %, 15 %, 10 %, a refresh again within ten frames, half a step
    left owed (the dead band, where a compositor's ticks play). A frame cannot go back: at most its own step is
    taken off it.
  - The mean's lock: taken within 3 % of a whole number of refreshes, held within 5 % (were 6 and 10: one lost
    refresh in 16 kept the lock, which the display's clock does now). A compositor's ticks move the mean by 1.5 % at
    most; a late frame and the short one after it cancel. Frames that always take a few percent longer than a
    refresh, presented as they come since the same day, are a rate of their own: followed evenly (TestGame, 60 Hz,
    frames of 18.2 ms: steps' sd 0.09 ms against the intervals' 0.66; locked with a refresh paid back every frame it
    was 0.39). Between 3 and 5 % over (17.3 ms) the lock comes and goes: sd 0.21 ms, left.
- Tried on the replay and dropped: only paying at once what is owed past one step (10.6 ms rms: the step still crept
  after the mean); that with the lock held (6.7..7.6, but a jump after 13 % of the frames); half of what is past one
  step each frame with the slow payback under it (8.6); a quarter of the excess (8.6..10.2).
- Tests (`FramePacingTests`, in the game project): a lost refresh made up for within ten frames, no step
  more than a third of a refresh longer; runs of lost refreshes at 94.991 Hz (every third frame, then two of three,
  calm between): the clock within 3 refreshes, 24 frames within 10 % of the display's time, a refresh a step again
  16 frames after the last lost one (the committed pacing: 3.6 refreshes, 0.82..1.2, 74 frames); a frame 1.5 ms late
  and the short one after it: every step the refresh within 0.1 %; frames of 18.2 ms at 60 Hz: 18.2 ms steps, even,
  not locked; half the rate: no step more than a third of a refresh past two. The game's 982 tests pass.
- Played on the desktop the same night (session a93a4e70; "On the desktop itself" in
  `notes/device/dxgi-presentation.md`): the waves are gone from the data (steps 10.53 ms in 97 % of the frames, the
  debt -6..15 ms), small hitches still seen, read as the screen's side of late presents, not measured.
- Not checked: OpenGL's swaps and Vulkan
  swapchains without the blank's pacing, whose lost refreshes are whole ones (the display's clock path, covered by
  the replay of the sessions recorded before the presentation's fix, not run).
