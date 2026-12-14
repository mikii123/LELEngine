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
