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
  (logged); `LEL_VULKAN_VBLANK=0` turns it off.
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
