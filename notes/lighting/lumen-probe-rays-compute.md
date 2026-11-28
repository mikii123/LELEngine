## Lumen's probe rays from a compute shader: Intel's driver lost the device (2026-11-24)

- The user's report: Lumen crashed the editor on New Frontier's Flight (Vulkan, Hardware Ray Tracing on, the Intel Arc
  iGPU of the Core Ultra 7 155H, driver 101.8132): `vkQueueSubmit2` / `vkWaitForFences` ErrorDeviceLost a frame or two
  after the load. TestGame's Lumen scene the same (`hwrt=1`); Lumen through the distance fields and VCT through the
  triangles (the same scene top level, compute shaders) ran. Found with the diagnostics below: every pass and dispatch
  finished but the device was lost at the submission after the screen probes' trace; `LEL_RAY_QUERY_OFF=ProbeTrace`
  alone made it run. Not an out-of-bounds buffer read (robust buffer access changed nothing) nor a hang (the waits
  returned): the driver faults on ray queries from the fragments of the full-atlas draw, while from compute shaders it
  traces them (traced shadows, VCT, Lumen's radiosity and radiance cache; the transparent surfaces' few fragments too).
- Fix: the probes' trace through the triangles is a compute shader, a thread per ray writing the ray atlas as an image
  (`Engine/ProbeTraceRays.shader`; the trace target has Storage usage); through the distance field it stays the
  fragment draw (`Engine/ProbeTrace.shader`, OpenGL as before). Both call `Engine/ProbeTraceCore.glsl`
  (`TraceProbeTexel`), the shader's former body unchanged. `ScreenProbeGatherPass.TraceProgram`. Verified: TestGame
  Lumen `hwrt=1` with the default ray traced shadows and reflections 25 s at 8.2-8.8 ms, the picture right; the game's
  editor (batch, the project's Lumen with Hardware Ray Tracing) rendered Flight's Scene and Game views 240 frames. Not
  run: AMD / NVIDIA since (the same rays, a compute dispatch instead of a draw), OpenGL's check.
- Still fragments with ray queries: the transparent surfaces' traced shadows (`LitTransparent`) and the materials' own
  cones on rays (`MaterialConeRays`, off on integrated GPUs). Large transparent areas with traced shadows on this driver
  are the next suspect if the device is lost again.
- Diagnostics kept (all off unless set): `LEL_FINISH_EACH_PASS=1` (each pass named and waited for), `LEL_FINISH_EACH_DISPATCH=1`
  (each dispatch with its program), `LEL_RAY_QUERY_OFF=File,File` (shader files built without their ray query
  variant), `LEL_VULKAN_ENABLE=robustness` (robust buffer access). A device lost on this driver is reported a
  submission or two after the work that faulted.
