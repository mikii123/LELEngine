## Library cache server (Preferences > Cache Server, 2026-11-28)

- The user's ask: the Library's import results shared through a server, set up in the editor preferences; the server is
  a lelware portal project with endpoints to upload, download and list files (the portal side is a module in the
  private modules repo, `NewFrontier/`, route `api/newfrontier/library-cache`, access keys `NewFrontier:Keys` shared
  with the play session server). Like Unity's cache server / Accelerator.
- What it holds: the caches that depend only on the project's files: model imports (Library/ModelCache, kind `models`),
  image bakes (Library/TextureCache, `textures`) and meshes' distance fields (Library/DistanceFieldCache,
  `distance-fields`). Not: thumbnails, static batches (per scene, depend on many assets), clouds (VolumeCache: runtime,
  GPU-made), shader binaries (per driver: `Library/ShaderCache` stays local, the user's word of 2026-12-01,
  `notes/assets/shader-import.md`), script assemblies.
- Keys (`LibraryCacheServer.Key`: SHA-256 hex of an identity text) come from content, never paths or file times: textures
  `texture|Version|image length|image SHA-256|meta SHA-256 with CRLF as LF|other source files` (computed in the same pass
  as the local stamp, `TextureBaker.Stamp(path, out key)`); models `model|FormatVersion|file length|file SHA-256|settings
  hash|backend|backend version|extractor layout` plus the asset path when materials are extracted (the import names
  their files); fields `distance-field|DistanceFieldBaker.ResultStamp|mesh|shape` (`ResultStamp` = the local stamp with
  the meta hashed with LF line ends). The local stamps are unchanged (Libraries stay valid). The meta's line ends are
  normalized because a checkout may give CRLF on one machine and LF on another.
- Where it plugs in: `IImportResultCache` (runtime, `LELEngine/Assets`) set on `ModelAssets.ResultCache` by
  `Program.RunEditor` and `BatchEditor.Run`; `ModelAssets.LoadData(path, reimport, useResultCache)` fetches before an
  import (the fetched file's stamp is rewritten to this machine's, materials it names must exist here or it imports)
  and offers after one. `TextureBaker.BakeFile(..., useServer, out BakeResult)` fetches into the cache file under the
  bake's lock (accepted only if `KtxFile.IsKtxFile`), writes the `.stamp`, offers after a bake. `DistanceFieldBaker.Store`
  fetches in `BuildModelFields` (the stored file's stamp rewritten too) and offers from `BuildModelFields` and `Save`
  (fields views build). A forced Reimport (preimport `force`, `BakeNow(force)`) never fetches. The preimport's summary
  adds "N results taken from the library cache server (MB)"; texture loads log "Took the bake of X from the library
  cache server", models "Took the import of X ...".
- Client (`LELEngine.Editor/Project/LibraryCacheServer.cs`, one instance): settings from the open project's
  `EditorPreferences.Project.CacheServer` (since 2026-12-21 the project's `UserSettings/Preferences.json`, never
  committed: `notes/editor/user-settings.md`; a result offered keeps its project's server)
  (Enabled, Url, AccessKey in `X-Api-Key`, Download, Upload; the key is kept in that file as typed), rebuilt when
  the preferences change. Fetch on the importing thread (sync `HttpClient.Send`, 5 s connect, 20 s headers, 60 s per
  read), streamed to a temp file while hashed, kept only if `X-Content-SHA256` and the length match, then moved into
  place. Offers queue (deduped) for one background thread: HEAD first (a result the server has is not sent), then one
  `PUT files/{kind}/{key}` up to the server's part size (`GET status` once per server and key) or `POST uploads` +
  `PUT uploads/{id}/{n}` per part (each with its own hash; read per part with FileShare.Delete, so a re-bake replacing
  the file is not blocked, and a file that changed meanwhile is dropped) + `POST uploads/{id}/complete`
  (`DELETE uploads/{id}` on failure). Unreachable (transport errors, 5xx, 408, 429): one warning, not asked for 60 s;
  401/403: one warning, not asked until the preferences change or Test Connection. Automated runs use defaults (off)
  unless `preferencesfile=` names a file with a server.
- Preferences > Cache Server (`PreferencesWindow.DrawCacheServer`, hook `preferences=N;CacheServer`): the switch,
  address, key (password field, Show), Download / Upload, Test Connection (the server's file count and size, whether
  the key may upload), this session's downloads / uploads / waiting / failures and the last error.
- Server protocol (the portal module; any server answering it works): `GET status` -> `{upload, partSize, maxFileBytes,
  files, bytes}`; `GET|HEAD files/{kind}/{key}` (bytes + `X-Content-SHA256`, 404 when absent); `PUT files/{kind}/{key}`
  (201 stored, 200 had it, 409 another upload of it in progress, 413 over the part size); `POST uploads {path, size,
  sha256}` -> `{uploadId, partSize}` or `{exists:true}`; `PUT uploads/{id}/{part}`; `POST uploads/{id}/complete` (the
  server hashes the whole file again); `DELETE uploads/{id}`; `GET list?prefix=&after=&limit=`; `DELETE files/...`.
- Verified 2026-11-28 (Debug editor, AMD 780M) against the module in a test host over the portal's real
  `ProjectStorageService` with throwaway Postgres 16 + Silo containers: a protocol script (37 checks: keys and the
  read-only key, single PUT, 70 MB in 3 parts, damaged part and lying whole hash refused, abort, list paging, delete,
  cleanup by age); a probe project (TestGame's 18 images and 11 models + a 3000x3000 noise PNG baked RGBA8 = 2 parts):
  fresh Library with the server: 43 results sent (8.5 s import); fresh Library again: "40 results taken from the
  library cache server (89.9 MB)" in 0.8 s and all 43 cache files byte-identical to the first run's; server stopped:
  one warning, local import 10.0 s; wrong key: one warning, local import. Not checked: a real team (two machines,
  CRLF vs LF metas), a slow line, the 400 MB skybox bake, Linux.
- Fixed 2026-12-25 (nightly review): requests are sent with `ResponseHeadersRead`, so their token covers the headers
  only; the body of an error answer (`ShortBody`) and of the upload's begin answer were read with no token, and a server
  or proxy that sent the headers and then stalled held the importing thread (a texture, model or distance field fetch)
  or the one sender thread forever. Both reads time out now (5 s for an error's text, the request's 20 s for the begin).
