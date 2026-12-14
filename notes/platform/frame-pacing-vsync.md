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
