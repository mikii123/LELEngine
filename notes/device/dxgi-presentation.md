## Vulkan windows presented through DXGI (2026-12-14)

- The user's report: on Vulkan a steady hitch of a few frames every ~3 s ("jeb, jeb, jeb, jeb" and a pause), never on
  OpenGL; WORKSTATION, a 2560x1440 monitor at 74.97 Hz with a 1920x1080 one at 240 Hz beside it, the editor maximized
  on the 75 Hz one. Then, after the first fix was only the frame pacing's: "miałeś zrobić porządnego fixa na to,
  rozwiązaniem nr 2, swapchain".
- What the play sessions showed (`notes/profiling/play-sessions.md`, frames.csv's present_ms / scan_line /
  scan_vblank): on OpenGL the swap returned in the 75 Hz monitor's vertical blank every frame (lines 13..46 of 1492,
  13.33 ms +-0.1). On Vulkan (FIFO, a window under DWM) it returned on the compositor's 240 Hz ticks anywhere in the
  scan (lines 300..800): 12.5, 12.5, 12.5, 12.5, 16.7 ms, a four-frame cycle every 159/164 frames (2.12..2.19 s, to
  the hundredth, every Vulkan session on that monitor since 2026-12-08 at least): where the 240 Hz grid slips a tick
  against the 74.97 Hz refresh. Nothing on the CPU was slow then (no hitch after the start in a 42 s session). The
  frame pacing made it worse: the median of the intervals, 12.5 ms, was 6.25 % off the refresh, just outside its snap,
  so the game's steps went 12.5..14.3 ms (`notes/platform/frame-pacing-vsync.md`, fixed the same day). Why OpenGL
  followed the window's monitor is a guess, not checked: NVIDIA's driver can present OpenGL and Vulkan through DXGI
  ("Vulkan/OpenGL present method: Prefer layered on DXGI swapchain"), and OpenGL's swap there behaves as if it did.
- `Graphics/Vulkan/DxgiPresenter.cs`: a window's frames through a DXGI flip-model swapchain (FLIP_DISCARD, 3 buffers,
  B8G8R8A8, frame latency waitable object, ALLOW_TEARING where the system has it) of a Direct3D 11.1 device on the same
  GPU (`IDXGIFactory4::EnumAdapterByLuid` with the Vulkan device's LUID). Three textures shared with Vulkan
  (`D3D11_RESOURCE_MISC_SHARED | SHARED_NTHANDLE`, imported as `VkImage`s of their own dedicated memory,
  `VK_EXTERNAL_MEMORY_HANDLE_TYPE_D3D11_TEXTURE_BIT`); two `ID3D11Fence`s shared as timeline semaphores
  (`D3D12_FENCE_BIT`): Vulkan signals one when it has written a slot, Direct3D the other when it has copied one out.
  A frame (`VulkanContext.PresentThroughDxgi`): the slot taken from `VK_QUEUE_FAMILY_EXTERNAL` (its contents not
  kept), the back buffer blitted into it upside down as into a swapchain image, given back to the external family in
  GENERAL; the submission waits on Direct3D's fence for the slot's last copy and signals Vulkan's; then Direct3D waits
  on the GPU for that value, `CopyResource`s the slot into the swapchain's buffer, signals, `Present(1, 0)` (vsync) or
  `Present(0, ALLOW_TEARING)`, and under vsync the swap returns from the waitable object: at the window's monitor's
  refresh, as OpenGL's. Without vsync it does not wait there (it waited for the compositor's refresh now and then: a
  12 ms frame and a 1 ms one instead of two of 6.5, measured), the device's frames ahead hold the CPU back.
- `DxgiInterop.cs`: the system functions and the COM methods by their place in the interface's table, checked against
  Wine's IDL of every interface method by method (d3d11*.idl, dxgi*.idl); no package. The binding lacks two Vulkan
  structures (`VkImportSemaphoreWin32HandleInfoKHR`, `VkMemoryDedicatedAllocateInfo`): declared in the presenter.
- The device (`VulkanDeviceWin32Interop.cs`) asks for VK_KHR_external_memory_win32 and VK_KHR_external_semaphore_win32
  on Windows when the GPU can import a Direct3D fence as a timeline semaphore and a Direct3D 11 texture as an image of
  the window's format, and keeps the LUID. `VulkanDevice.Submit` takes the values of timeline semaphores (a timeline
  waited for is not taken back into the device's binary semaphores).
- Chosen at a window's first frame with a size (`VulkanContext.DecidePresent`); the log says once a process which way
  windows present and why not DXGI ("[Vulkan] Windows present through DXGI flip-model swapchains ..."). A window
  presents through its Vulkan swapchain when anything is missing (not Windows, the extensions, the imports, the LUID,
  a Direct3D 11.4 device for the fences, a failing call) and from the next frame on when a DXGI present fails.
- A resize's slots failing in a Vulkan call (`vkCreateImage`, `vkAllocateMemory`, `vkBindImageMemory` of
  `ImportTexture`, which throw `InvalidOperationException` through `VulkanDevice.Check`) falls back to the Vulkan
  swapchain too (2026-12-15): `PresentThroughDxgi` caught only `DxgiPresentException` there, so the exception left the
  frame, and the presenter kept the new size with its slots gone (a later frame blitted into a null image).
  `LEL_VULKAN_PRESENT=swapchain` asks for the Vulkan swapchain, `LEL_VULKAN_DISABLE=dxgi` makes a device without the
  interop. The same on every GPU on Windows: the reason is the window's presentation through the compositor, not a
  vendor.
- A size change: both GPUs' work finished (`device.Finish`, Direct3D's fence), the slots made again,
  `ResizeBuffers`. The window's keys stay the engine's (`MakeWindowAssociation`: no Alt+Enter of DXGI's).
- Verified on the 780M (one 60 Hz virtual display), TestGame `graphics=vulkan`: DXGI chosen, the Khronos validation
  layer silent over 6 s, the screen as on the Vulkan swapchain (a desktop capture of each: same orientation and
  colours), the window resized twice from outside while it ran (900x500, 1500x900: filled, no fallback). Frame times,
  vsync off, 15 s runs alternated (mean / p99 / GPU ms): DXGI 6.47 / 7.64 / 6.02 and 6.72 / 7.78 / 6.28, Vulkan
  swapchain 6.45 / 8.47 / 6.10 and 6.50 / 8.46 / 6.15. Under vsync both 16.667 ms mean; the CPU frame intervals' spread
  0.57..1.29 ms with DXGI, 0.45..0.68 with the swapchain on that display (the frame trace's interval, not the swap's
  return).
- Not checked: WORKSTATION's two monitors (what it is for: present_ms even and scan_vblank 1 in a session there),
  NVIDIA and Intel drivers, F12's fullscreen, the editor's own windows (each its presenter), a device lost.

### DXGI alone did not do it: presents after the monitor's blank (2026-12-14, later)

- The user on WORKSTATION with the above: "jest dokładnie tak samo, a nawet szarpnięcia są bardziej zauważalne".
  Their sessions (e9eeacf2, 77feb6eb; editor a21dda8): the swaps still on the 240 Hz ticks, the four-frame cycle
  every 2.12..2.19 s as before; the frame pacing doing what it was made for (every step 13.337 ms, the refresh
  measured 74.97..74.98 Hz, the debt within +-3 ms). Read: the hitch is on the screen's side, and even steps made it
  stand out (the uneven ones had blurred it). Whether DXGI ran there the session could not say (the log line comes
  before play): now the sessions' `display` event has `presentation` (`DeviceCapabilities.Presentation`: which way,
  why not DXGI, paced or not).
- So a window's presents through the compositor follow its clock either way (a flip-model swapchain in a window is
  composed too: its sync interval is the compositor's). OpenGL's swap there returns in the 75 Hz monitor's blank. Now
  under vsync a Vulkan window presents right after the blank of its own monitor (`VBlankWaiter`:
  `IDXGIOutput::WaitForVBlank` of the output whose HMONITOR is the window's, every adapter's, found again when the
  window moves; Chromium paces its frames on the same call): DXGI's present with sync interval 0 after Direct3D's copy
  is on its way (`DxgiPresenter.Submit`, then `Show`), the Vulkan swapchain's `vkQueuePresentKHR` after the wait.
  The frame then reaches the compositor at the same place of every refresh, with most of it left to be composed in
  time. A monitor whose output is not found (or a failing wait) leaves the presents to the swapchain from then on
  (logged); `LEL_VULKAN_VBLANK=0` turns it off. Since 2026-12-19 a frame that is ready after its blank does not wait
  for another ("A late frame does not wait for another blank", below).
- On the 780M (one 60 Hz virtual display), TestGame vsync on: both ways found the output and waited (the log), means
  16.67..16.72 ms. Still not checked: the Vulkan swapchain's way with the wait on two monitors (WORKSTATION ran DXGI),
  NVIDIA's and Intel's other GPUs, a monitor that sleeps while the wait runs (`WaitForVBlank` has no timeout).
- Verified on WORKSTATION (the user: "chyba fixed"; session f75906cb, editor e45c860, 49 s, the editor maximized on
  the 74.97 Hz monitor beside the 240 Hz one; `presentation`: DXGI, under vsync right after the blank): no 240 Hz
  pattern any more, the swaps returning in the 75 Hz monitor's blank (scan_vblank 1, lines 10..38, as OpenGL's),
  present_ms 13.22..13.39, every step 13.339 ms on the measured 74.97 Hz; one frame a refresh in 3507 of 3509 (the
  start, and one 36.6 ms frame at 9.5 s, a JIT of 21.6 ms, paid back by at most 0.29 ms over 0.19 s).
- Found on the way: the first version (a21dda8) waited on the swapchain's waitable object after every vsync'd
  present, 1 s at most; a window nobody sees (a batch editor's, hidden) has no frames taken off its queue, so every
  frame waited the whole second: the game's 866 tests took 405 s. Now no wait after a present DXGI calls occluded,
  100 ms at most otherwise: 22 s, and 21.7 s with `LEL_VULKAN_VBLANK=0` (the DXGI-paced way).

### A late frame does not wait for another blank (2026-12-19)

- The user's report from another machine (DESKTOP-MIKI, one monitor at 94.99 Hz): the game slows down and speeds up,
  "tak jakby coś z tym timingiem który robiliśmy ostatnio do własnego swapchaina było nie tak". Its sessions: one
  frame in six took two refreshes in the heaviest scene, in runs, with the frame's CPU side at 9.06 ms of a 10.527 ms
  refresh; `swap_ms` 0.5..2.9 ms on the frames in time, 9.9..10.7 ms on the others. The frame pacing's part of it:
  "Refreshes lost in runs" in `notes/platform/frame-pacing-vsync.md`.
- Why: `VBlankWaiter.Wait` called `IDXGIOutput::WaitForVBlank` when the frame was ready, which returns at the next
  blank whenever it is called: a frame ready 0.1 ms after its blank waited the whole refresh. A swap that queues
  frames (OpenGL's, a FIFO swapchain) takes such a frame for the next refresh and lets the CPU go on; here the loop
  had no slack at all, and the same frames on a slower display (WORKSTATION's 74.97 Hz, 13.3 ms) never showed it.
- Now the blanks are counted by a thread of the waiter's own ("Vertical blanks", highest priority: it only waits;
  the factory, the output and the monitor's lookup are its own once it runs, found again when the window is on
  another monitor) and `Wait` returns once a blank has passed since the call before: at the next one for a frame in
  time (right after the blank, as before), at once for a late one. One present a blank at most, either way. A late
  frame is late by what it overran; the next one starts that much later and catches up out of its own spare time; a
  refresh is lost only when the frames are a whole one behind. Frames that always take longer than a refresh come at
  their own rate, not every other refresh.
- A wait ends after 100 ms without a blank (a monitor asleep: `WaitForVBlank` has no timeout, and it runs on the
  thread now), the frame is presented then; a wait that returns at once (an output switched off) makes the thread
  sleep a millisecond, not spin; a failing wait or an output not found ends the pacing as before (logged, the
  swapchain paces). `Dispose` waits up to 100 ms for the thread, which lets go of the output and the factory itself.
- `LEL_VULKAN_VBLANK=next`: every present waits for the next blank, late or not, as it was (to compare on a machine).
- What the compositor shows of a late frame was not measured. Reasoned: it takes the newest frame presented before
  each of its passes, so a frame presented a little after its blank is still the one of that refresh as long as the
  GPU is done with it before the next pass (the frame is on the GPU since the render's end, before the present); at
  worst it is taken a pass late and the next one replaces it (FLIP_DISCARD, sync interval 0): one frame shown twice
  and one never, the game's clock right, which is no worse than the refresh every late frame lost before.
- Measured on the 780M (one 60 Hz virtual display, hidden window), TestGame `graphics=vulkan vsync=1 gi=0` with
  `busy=13,17` (`PacingProbe`: every update spins until 13..17 ms since the last present, so some frames are ready
  just after the blank; `pacinglog=` writes every frame's present interval and step), 10 s each: with
  `LEL_VULKAN_VBLANK=next` 103 of 326 frames (31.6 %) took two refreshes, mean 21.9 ms; now 1 of 476, mean 16.67 ms,
  80 frames late by 3..50 %, the game's steps 16.649..16.689 ms. `busy=17.3,17.6` (every frame longer than the
  refresh): 33.2 ms a frame before, 18.2 now. A visible window (6 s): 3 of 235 over 1.5 refreshes, no fallback. The
  game's 982 tests in a hidden batch editor: 34 s.
- On the desktop itself (session a93a4e70, editor 4f09a8c, the same scene, 50 s, super sampling raised to 2.25 by
  the user meanwhile): 8 of 4437 frames over 1.5 refreshes (0.2 %, six of them in the first 9 s; it was 16.8 %), the
  game's steps 10.53 ms in 97 % of the frames, game time over real time 1.000 in every 2 s. The user: "są chyba
  minimalne, ale zauważalne". What is left in the data: 608 presents (13.7 %) outside the blank (`scan_vblank` 0),
  299 of them under 1 ms into the refresh, 160 over 3 ms, eleven runs of ten or more in a row; the CPU side 9.19 ms
  and the GPU 9.0 ms (p95 10.33, p99 10.52) of the 10.53 ms refresh. Not recorded: what the screen showed of a late
  frame. The reading: with the GPU that close to the refresh a frame presented milliseconds late is not done before
  the compositor's next pass, so one frame is shown twice and one never, while the game's clock is even. To know,
  the sessions record the swapchain's frame statistics since the same night (`IDXGISwapChain::GetFrameStatistics`:
  the refresh each present was shown at; "What the display showed of the presents" in
  `notes/profiling/play-sessions.md`); no session from the desktop with them yet.
- Not checked: two monitors (WORKSTATION: the frames in time present as before), the Vulkan swapchain's way, a
  monitor that sleeps or is unplugged while the thread waits.

### Single-display DXGI

The user reported continuously rough motion with even presentation counts at 94.99 Hz. They reported
smooth motion immediately with LEL_VULKAN_VBLANK=0, same editor and script binaries, VSync on.
After the first 100 rows, comparing the interval before the separate CPU spike in the 20:43:17 run
with 21:03:27, the 5th–95th percentile range of present_ms narrowed from 10.319–10.738 to
10.438–10.616 ms. Mean rate 94.99 vs 94.95. The typical gap from present_id to shown_id increased
from one to two. That count is not an input latency measurement. The test isolates a useful switch,
not the precise mechanism on the monitor.

At window creation use the DXGI swapchain's pacing on a single display. Other configurations retain
the monitor waiter, including native Vulkan presentation and fallback after DXGI failure. Selection
is per window, so recreate a window after changing the display count. Override with LEL_VULKAN_VBLANK=1
for the monitor waiter, 0 for swapchain pacing, next for the strict next-blank experiment.
Hidden TestGame on one 95 Hz display, two runs per mode, 105 intervals each after warm-up: automatic
DXGI medians 10.529 and 10.525 ms. Forced waiter 10.517 and 10.525 ms. Also checked forced swapchain,
next, native Vulkan and VSync off. Hidden runs check selection and timing, not subjective smoothness.
No new multi-display hardware test.

### The mechanism: immediate flips at the end of the blank (2026-12-25)

- Measured with the display's own events ("What the monitor scans out" in `notes/profiling/play-sessions.md`): a
  maximized window on an overlay plane at 94.99 Hz, 12 s. The waiter presents with sync interval 0, which reaches the
  driver as a flip with interval target 0, issued 0.25..1.98 ms after the blank began (p1..p99, median 0.445). The blank
  lasts 0.455 ms. DXGI's pacing asks for target 1: issued 0.07 ms after the blank began, waiting for the next refresh.
- The reading: a flip with target 0 issued inside the blank is latched in it, one issued after its end a refresh later.
  On that edge the frames change from one to the other all the time: 5..21 a second held for two refreshes and as many
  never seen, by where in the blank the hardware's limit lies (0.30..0.46 ms). At the next blank the present id is the
  same either way, so no count shows it, neither DXGI's nor the vsync events'. The panel itself was not measured. The
  user saw about 10 FPS less with target 0 and nothing of it with target 1.
- One display: DXGI's pacing by default (above). On a visible TestGame window 477 of 477 flips with target 1.
- The waiter's way, the default with several displays, had the same edge: 87 % of a window's presents inside the blank.
  Now `VBlankWaiter` counts a blank when it is over, not when it begins: 6 % of a refresh after its beginning, at least
  0.6 ms and at most 2 (a high resolution timer by half milliseconds, its grain, the rest spinning), and a late frame
  that comes inside a blank waits for its end. The present stays at interval 0: out of the blank it can only take the
  next refresh, and a newer frame still replaces a waiting one.
- Measured on the 95 Hz desktop with `LEL_VULKAN_VBLANK=1`, a visible window, 4 s, before / after: presents 0.19..1.6 ms
  / 0.83..2.2 ms after the blank began (p1..p99), inside it 88 % / 0 %, one frame waiting for the display in both,
  intervals' sd 0.13 / 0.20 ms, the same CPU time. Frames at the edge of the refresh (busy=9,11.5) and past it (12,12.3)
  behave as before. Hidden windows, `next`, the Vulkan swapchain and VSync off run as before.
- Not taken: the waiter with sync interval 1. Every refresh takes one frame and brings one, so a frame too many (after
  the start, a hitch) stays in the queue: two deep from the start, up to four seen, a refresh of latency each.
- Not checked: several displays (no such machine here), a display with a variable refresh rate (its blank lasts until
  a frame comes, so each refresh may grow by up to the wait).
