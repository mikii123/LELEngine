## Textures of a load on worker threads (TextureImportBatch, 2026-10-26)

- `SceneSerializer.LoadFromBytes` (every scene and prefab load: the editor's `OpenSceneNow`, `SceneLoadOperation.Read`
  for `LoadScene` / `LoadSceneAsync` / the player's start scene, snapshots) and `ResourceRequest` open a
  `TextureImportBatch` (`Assets/TextureImportBatch.cs`, one per thread, nested ones join). Inside it
  `TextureAssets.TryDefer` makes each fresh 2D texture from its file's header (PNG etc. through StbImageSharp's
  `ImageInfo` plus the importer's `maxSize`; a build's KTX through `KtxFile.ReadHeader`), so materials get the final
  object, and `Task.Run`s the rest (`Import`: read, decode, flip, downscale; KTX: the file read). Disposing the batch
  completes them on the loading thread, so a load still returns complete textures. Cubemaps, volumes, HDR, reimports
  (`previous`) and headers the decoder rejects take the old synchronous path.
- `Texture2D.PendingImport`: `HasData` (upload) and `EnsureCpuPixels` (CPU pixels) complete it first (waiting for that
  one task; `PendingTextureImport.Complete` locks, so any thread may ask); `SetPixels` / `SetPixelsFloat` / `SetImage` /
  `SetBaked` drop it (a late result never overwrites newer texels). A failed import logs `Cannot import` and leaves the
  texture empty (it samples black; before, the material got its default texture). The load's summary shows the join
  as `textures on worker threads N: ms` (the "textures" category is then the header reads); the editor logs `[Editor]
  Opened <scene> in N ms (...)`.
- Measured (scratchpad `LoadProbe`, headless: `AssetDatabase.Initialize` + `SceneSerializer.Load`, no GL): New
  Frontier's Planets scene (112 textures, 17 of 4096^2, ~2.5 GB RGBA) read in 1.56 s against 9.2 s for the same
  textures one by one (StbImageSharp 297 MB/s per thread, x11 on 32 threads); pixels, size, sRGB, mipmaps identical.
  Synthetic checks: a KTX under an image name, pixels read inside the batch, SetPixels during the import, a truncated
  PNG. GL work stays on the main thread: shader compiles and uploads (+ GenerateMipmap) happen on first use.
