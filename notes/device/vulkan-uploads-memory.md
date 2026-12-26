## Uploads' memory on Vulkan, the editor's textures from the build's bakes (2026-11-23, branch `brutal-port`)

- The user's report (a machine with an Intel Core Ultra 7 155H: Arc iGPU, driver 101.8132, 15.4 GB of RAM, one Vulkan
  heap of 8.76 GB with a budget of ~8 GB): a game's editor on Vulkan "does not enter play mode" and runs miserably.
  Measured on its flight scene: play mode prepares every asset of the scene and of the prefabs it reads through in one
  frame (224 textures, 28 of them 4096 x 4096 images uploaded as RGBA8 with their mips generated), and the Vulkan
  device kept every upload's staging copy and every sRGB mip chain's scratch image (the whole chain, the texture's
  size again) until that frame's submission finished: `vmaCreateImage ... ErrorOutOfDeviceMemory` for 9 textures, 8.4
  GB of GPU memory and 12 GB of private bytes, so the machine paged; the preparation took 7.7 to 33 s.
- Device (`VulkanDevice.BeforeUpload`): an upload (a texture's `SetData`, a buffer write through staging, the scratch
  image of an sRGB mip chain) first sends the submission being recorded when it would hold more than 128 MB of frame
  memory and scratch images, and waits for the oldest submission while those in flight hold more than 256 MB. It runs
  between commands only (the engine's uploads; the device's own stand-ins write mapped memory), and the next command
  binds everything again (`AfterSubmit`). Blocks of frame memory over 1 MB are kept for the next uploads (256 MB at
  most, the nearest size up to twice the asked one) and freed 300 submissions after the last one was taken.
  `LEL_VULKAN_STATS=1` adds VMA's memory (blocks, allocated, the system's budget) and the uploads in flight to its line;
  `=2` also names, by program, what the renderings suspended in a pass waited for.
- The editor's textures are a build's (the user's idea: "compressed in the build, so why not in the editor, kept in
  the Library"): `TextureAssets.BakeSource` (`ITextureBakeSource`, null in players) gives the KTX file a texture asset
  loads from instead of its image; the editor's `EditorTextureBakes` (set while a project is open) answers with
  `TextureBaker`'s bake in `Library/TextureCache`, the file a build ships, made with the asset's import settings
  (compression BC7 / BC7HighQuality / None, maximum size, color space, mip levels in linear light). Baked: what a build
  bakes but HDR images and volumes (their bakes hold what the images give); sprites stay images as in builds. Since
  2026-11-25 the assets' full import makes them before the project opens
  (`notes/assets/preimport.md`); what follows is for a bake still missing. A scene load's worker thread (`TextureImportBatch`) bakes a missing one itself (BC7; the import's header stays the image's,
  the same size and color space); BC7HighQuality (minutes for a large image) and loads on the main thread (cubemaps,
  reimports, inspectors) load the image as it is and queue the bake on one background thread, after which
  `EditorTextureBakes.Update` (each editor frame) reimports the loaded texture in place. A failed bake logs once and
  loads the image until its files change. CPU pixels of an editor bake (`GetPixel`, `GetRawPixels`: impostor atlases,
  the sky's panorama) come from the image (`Texture2D` remembers its source; it then uploads those pixels).
  Fixed 2026-12-25 (nightly review): `Texture.IsValid` counted only CPU pixels and an uploaded texture, so a baked
  texture not yet uploaded (a build's `Resources.Load` into a UI `Image`, a USS `url()`, `EditorGUILayout.Image`) was
  never drawn: the UI checks `IsValid` before asking for `Gpu`. It counts the baked KTX levels too now.
  Also fixed then: `Texture3D.SetPixels` on a build's baked volume kept the KTX file, which uploads first, so the new
  pixels never reached the GPU (`Texture2D`'s setters clear it already). Still open: `Cubemap.SetPixels` on a baked
  cubemap has the same flaw, but clearing the file there leaves the other five faces without pixels.
- `TextureBaker`: one bake of an asset at a time (a lock per cache file), files written whole (a temporary file moved
  over), the stamp file's second line the sizes and times of the image(s) and the meta file (unchanged: current
  without hashing; a checkout's new times: the contents decide and the times are noted again), the other images of a
  six-file cubemap or a numbered volume in the stamp (a changed face left the bake as it was), mip levels halved over
  rows in parallel (the same bytes).
- Results (that machine, the flight scene, Release editor): the first open baked its 30 textures in 9.5 s on the load's
  worker threads, the first play the 104 more in 11.2 s (1.3 GB of Library for 268 files); play mode then entered
  without an error with 2.4 GB of GPU memory (8.4 before) and 5.6 GB of private bytes (12), the assets prepared in 3.5
  s; a second play 1 s. The game's 535 tests pass in a batch editor on Vulkan. Hidden GUI editor in play mode (Game view
  933 x 574, scene 1400 x 861 with super sampling 2.25, VCT): Vulkan GPU 18-20 ms, CPU work 17.5 ms a frame; OpenGL
  19.1 ms and 23.5 ms (VCT's coverage voxelization ends the rendering for a barrier between each of its 127 draws, as
  OpenGL puts a `glMemoryBarrier` between them: 1.3 ms against OpenGL's 1.7). Not checked: the editor on screen at
  its full size, a background BC7HighQuality bake (the game's only such image besides sprites is a cube: minutes of
  every core once), Vulkan's synchronization validation (no Khronos layer on that machine).

## Dynamic buffers' storages by capacity (2026-12-21)

- A dynamic buffer (`BufferDescriptor.Dynamic`) gets a new storage when the one it has is still in use; spare storages
  of the buffer were taken again only at the very same size. A GPU scene's instance tables in a battle (thousands of
  units dying and appearing: a few megabytes, a slightly different size every frame) made a new storage every frame,
  now and then 8-10 ms (`upload` in the hitch reports). `VulkanBuffer.Capacity`: past `SmallStorage` (64 KB) a dynamic
  buffer's storage is the next power of two of its size, so its spares fit again; the buffer's own `Size` is still the
  data's (bindings' ranges, copies, `SetSubData` bounds). A storage kept for a new size sets `Size` (and the binding
  epoch): the first version left it, and the editor's ImGui vertices (grown within one capacity) wrote past it
  (`ArgumentOutOfRangeException` in `SetSubData`, the editor gone). Pictures (TestGame VCT / no GI): unchanged.

## Bounded uploads in asynchronous scene loads

For a baked, uncompressed 2D texture whose first level exceeds 1 MiB, `Texture.PendingUpload` writes
strips of whole rows that fit the ordinary staging blocks. It checks the load deadline after each
strip. The load alone owns the temporary GPU texture until all mip levels and the sampler are ready.
Cancellation, replacement of the source file or a concurrent synchronous request drops the private
copy. Other texture types and synchronous scene loads use the usual whole-texture path.

In a Vulkan validation run a cancelled partial upload released its allocation. A second load of the
same 2048² texture produced an exact byte match to the baked data across all twelve mip levels.
