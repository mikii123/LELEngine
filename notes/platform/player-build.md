## The build's folder (2026-12-27)

The user's ask: check what a build ships for junk and tidy its folder ("jest tam pierdylion dllek"): 235 files lay next
to the executable.

- Layout: `<Name>.exe`, `Data/` (the assets), `Licenses/`, and `Bin/` (`GameBuilder.BinariesFolder`)
  with everything that runs: the player, the engine, .NET, native libraries, `Shaders/`, `BuiltinAssets/`, `Game.dll`,
  boot.json, ProjectSettings.asset, Splash.bmp. Player.log is written next to the executable, as before (the folder
  that holds the data folder is the game's).
- How: the .NET app host holds the path of the assembly it starts in a zero-filled buffer of 1024 bytes; `AppHost.Redirect`
  writes `Bin\LELEngine.Player.dll` there (`/` in a Linux host). .NET takes the assembly's folder as the app's, so
  `AppContext.BaseDirectory` is `Bin/` and nothing else had to learn the layout; boot.json's `DataFolder` is `../Data`.
  A macOS host is signed at its publish and would not start changed: such a build keeps the old layout.
- A build into an existing folder deletes its `Bin/` (when a player is in it) and `Data/`; `PlayerFiles.RemoveLoosePlayer`
  takes away an old layout's files by the deps file that lies there and by name, other files in the folder stay.
- Junk found and stopped: `CopyPlayer` (a development editor's `Player/`) and the self-contained publish only ever added
  files, so assemblies of packages the engine had dropped a month before still shipped in framework-dependent builds; both now remove what
  the player no longer has. `LELEngine.dll.config` (a template's App.config) is gone. The .NET runtime's debugger libraries,
  PDB reader, crash dump tool and spare garbage collectors stay out of the self-contained player and its deps file
  (`LeaveOutRuntimeTools`, 7 files, 7.4 MB; the SDK lists them twice, `ReferenceCopyLocalPaths` too). A portable player's native
  libraries of other platforms (`runtimes/`) are not shipped.
- Left in on purpose: about 110 .NET assemblies (18 MB) nothing references. A game's scripts are compiled after the player and
  .NET loads some assemblies by name, so a wrong guess is a crash in a rare path.
- Checked on Windows: a large game with scripts (ReadyToRun, built over an old-layout build, then run: menu frame looked at, another
  scene loaded), a scratch project framework-dependent, then self-contained Debug into the same folder, then over an old
  layout with a file of the user's in it (kept). An editor published for linux-x64 with win-x64 players has clean
  players. Not run: a build made by the Linux editor, a Linux player.

## Notices in a build (2027-01-01)

The user's ask: builds must not add licenses and notices nobody needs; then: add those that are needed and were missing.

- A build ships from the engine's `Licenses/` only what a license asks for in a distributed program
  (`PlayerFiles.UnneededNotices` names the rest, by the player's platform):
  - shipped: `Apache-2.0.txt` (shaderc, SPIRV-Tools, the Khronos registries), `glslang.txt`, `SPIRV-Headers.txt`,
    `VulkanMemoryAllocator.txt`, `OpenTK-LICENSE.txt` (the math types), `MIT.txt` (one text for Box2D.NET, NVorbis, NLayer,
    .NET and the code the engine's own sources were made from: Yoga in `FlexLayout`, webgl-noise in `VfxNoise.glsl`, Inigo
    Quilez' distance to a triangle in `SdfBuild.shader`);
  - with the .NET runtime only: `DotNet-THIRD-PARTY-NOTICES.txt`, copied from the runtime pack the player is published with
    (`AddRuntimeNotices` in `LELEngine.Player.csproj`; the publish fails when the pack has none);
  - left out: `THIRD-PARTY-NOTICES.txt` (the folder's table of contents), and `GLFW.txt` on Windows and macOS (zlib: it has to
    go with the sources only). A Linux game ships `GLFW.txt`: that library holds code made from the Wayland protocols (MIT).
- Asking for nothing in a game: StbImageSharp (taken under the Unlicense), Recast and Detour (zlib; the navigation follows
  them). `THIRD-PARTY-NOTICES.txt` lists every component with its license: a new package, or code taken from somewhere, gets its
  entry there, and its copyright line in `MIT.txt` when it is under that license.
- The editor and the players next to it keep the whole folder. A new file in `Licenses/` ships in builds unless it is named
  in `UnneededNotices`. The editor's own packages (ImGui, Assimp, BCnEncoder, Mono.Cecil, ClrMD) are not listed: they are in no game.
- A build into an existing folder deletes those an earlier build left (`RemoveStaleNotices`), by name: a game's own files in
  `Licenses/` stay, and its own `NOTICE.txt`.
- Checked on a scratch project: framework-dependent over a folder with an older engine's notices and a file of the game's in
  it; self-contained, framework-dependent and self-contained again into one folder; a self-contained Linux game built on Windows
  (not run).

## Player build output

- The build's scenes (`ProjectInfo.BuildScenes`, Project Settings > Build "Scenes in the build") change only by that
  list's checkboxes, as Unity's Build Settings (the user, 2026-12-21: "dlaczego po otwarciu sceny się same dodają do
  builda? bez sensu"): saving a scene added it until then (`SaveSceneTo`), scenes taken out of the build too, the
  automation's `scene save` included. The start scene is built whatever the list says (`GameBuilder` puts it first);
  a new project's default scene is still listed (`DefaultScene.CreateAsset`). Verified on a scratch project: a new
  scene saved, an existing one saved again, the list unchanged.
- `GameBuilder` ships only what the build uses (`BuildDependencies`): the build scenes, every file under a folder
  named Resources, and what those use, transitively: asset references anywhere in documents (read typeless with
  `DocumentReferences`, nested and polymorphic values, lists, dictionaries included), a model's imported materials
  (else the built-in default material), a project shader's #include files, USS / UXML url() / resource() / src. The
  rest is left out; `Library/BuildReport.txt` lists each shipped file with its reason, the built-in engine resources
  used (`BuildDependencies.EngineResources`: not shipped in Data, the player has them; followed for their own
  dependencies) and the files left out. Stored
  type names are checked against the engine and the player's scripts (Mono.Cecil): types of Editor scripts or missing
  classes are reported. `Data/` is deleted before it is written.
- Always included shaders (2026-11-12; found with a game whose built player died before its first frame:
  `DirectoryNotFoundException ... Shaders\Shaders\Atmosphere.shader`). A shader a script loads by its path
  (`new ShaderProgram("Shaders/X.shader")`) is used by nothing the build follows, so it was not shipped, and
  `ShaderProgram.ResolveShaderPath` fell back to the engine's library folder (hence the doubled `Shaders\Shaders`). The
  user's ask: a field in Project Settings to drag such shaders into; their correction: not on the Build tab ("it runs
  the build, it is not for settings"). So: `ProjectSettings.Graphics` (`GraphicsSettings.AlwaysIncludedShaders`, a list
  of `IncludedAsset`: GUID + last path as plain strings, so reading the settings loads and compiles nothing: the player
  reads them before it has a renderer), edited on the Graphics tab (`ProjectSettingsWindow.DrawGraphics`,
  `Tab.Graphics` appended to the enum: the tab is saved by name): a bordered list that takes shader files dropped on it
  (`DragAndDrop.AcceptFiles`: project files by path, nothing loaded; anchor `includedshaders`), a row each (click
  pings the file, X removes), an "Add Shader..." combo of the project's other shaders; undoable, saved with the
  settings. `BuildDependencies.Collect` adds them with the reason "Project Settings > Graphics > Always Included
  Shaders" (their #include files follow as for any shader; a missing one is a build warning) and
  `CollectShaderVariants` lists each without keywords: glslang checks them and the player compiles them while it
  loads. Verified on that game: a real drag through the test hooks (`projectsettings=1500;Graphics
  pingasset=2500;Shaders/Atmosphere.shader drag=3000;project:Shaders/Atmosphere.shader;includedshaders`), the combo,
  X, undo / redo through the CLI, the settings file, a `-build` (six shaders in `Data/Shaders`, twelve variants
  checked, the missing entry's warning), and the built player (`screenshot=folder screenshotframe=500 exitframe=560
  focus=0`: exit code 0, the frame with the game's own fog and smoke shaders drawn).
- `GameBuilder` (`LELEngine.Editor/Building`) ships assets the player uses as they are:
  - documents (scenes, materials, meta files) as binary LELB, models as their imported binary;
  - images as KTX 1.1 (`KtxFile`) baked by `TextureBaker`: every mip level (box filter, in linear light for sRGB),
    BC7 by `Bc7Encoder` (own, mode 6 only, fast) or by BCnEncoder.Net for `TextureImporter.compression =
    BC7HighQuality` (16-38 s per 1K image), `None` keeps RGBA8; HDR stays RGBA16F, volumes RGBA8. Cached in
    `Library/TextureCache` (`TextureBaker.Version` in the stamp: bump it when the bake changes). Mode 6 has one p-bit
    per end for color and alpha together: since 2026-10-24 fully transparent ends and texels keep alpha 0 (white with
    alpha 0, the usual particle texture, decoded to alpha 1/255 and additive particles drew their quad faintly). Sprites
    and the images USS / UXML reference (`url()`, `resource()`) stay PNG: the UI draws images as they are;
  - `Data/.assetindex` (GUID to path): the player reads it instead of every meta file;
  - `<model file>.sdf` next to each model: the GI's mesh distance fields at every shape the scenes draw the mesh at
    (shape keys: the scale over its largest component, in thousandths; every uniform scale is shape 1) and at shape 1,
    baked by `DistanceFieldBaker` with the renderer's GPU build
    (needs the GL context: batch mode bakes on its own thread, the Project Settings window before its build task),
    cached in `Library/DistanceFieldCache`. Without them a big mesh's field takes seconds when its scene appears; the
    editor still builds them on first use (then keeps them on the `Mesh`). Only for a GI that can read them (2026-12-19,
    the user's ask): `GlobalIlluminationSettings.UsesDistanceFields`, Lumen or voxel cone tracing with Cone Occlusion
    Hybrid / Exact (`SdfDetail` / `SdfCones`); with Voxel the log says `Distance fields: none (...)`. The same rule for
    the editor's build window and the assets' full import (`AssetPreimport`), read from the settings file without using
    it (`DistanceFieldBaker.NeededBy`). Hardware Ray Tracing does not count: players without ray queries trace the
    fields. A mode switched later builds its fields on first use.
- Batch builds: `LELEngine.Editor.exe -batchmode -projectPath <folder> -build <output> -logFile <file>` (the WinExe
  opens no console window, `LELEngine.Editor.Console.exe` does). The log has `Baked N textures to KTX ...` and
  `Distance fields: ...` lines.
- A build's memory (2026-12-19; a batch run with the tests and a build reached 11 GB with an empty Library on a build
  machine of 13.5 GB): a batch run draws nothing, so an image loaded there is never uploaded and its decoded pixels stay
  until the process ends. `GameBuilder.Build` (its shader variants' step loads every material of the build) and
  `BuildPreprocess.Run` load under `TextureImportBatch.BeginOnDemand` (images' headers only), and so does a whole
  `-runTests` run without `-executeMethod` / `-listen` (`BatchEditor.Run`: the start scene, the tests' prefabs), which
  also leaves the background bakes off (`EditorTextureBakes.InBackground`: the build bakes what it ships itself, one image
  at a time). Cubemaps, volumes and HDR images are still read whole. Measured on a project of 265 baked textures, Library
  empty, `DOTNET_GCHeapHardLimit` 4.5 GB: out of memory before, done in 315 s after; the tests' part about 4 GB before,
  0.9-1.3 GB after, and about a thousand tests in 23 s instead of 110 (no bakes made for them).
- JSON without types (2026-12-19): documents written by hand or by tools may leave out the `$types` table and the `$type`
  of nested objects; the editor reads them by the classes' fields. `Documents.Convert` read them as generic data, where a
  vector is a number array: the binary document held an Array and the player kept the field's default (`[Serialization]
  ...: cannot read Array as Vector4` in Player.log; effect graphs drew nothing). `JsonDocumentReader.EncodingsOf` takes the
  encodings from the class where the table has none, and `SchemaField.Class` carries the class a field or list declares to
  the objects in it. A recorded encoding that differs from the class's still wins.
- Retyped fields read from blocks (nightly fix, 2026-12-21): a number array changed into a vector field (`float[]` to
  `Vector3`) converted from JSON's number lists only; a binary document (a build) holds such arrays as bytes
  (`SerializedArray.Bytes`) and the player kept the default. `DocumentValues.TryConvert` expands them first. A JSON
  `$bytes` block (arrays over `BulkThreshold`) was copied in as the field's current element type (a `List<float>` made
  `List<int>` read the floats' bits); `JsonDocumentReader.ReadFields` now converts it element by element from the type
  the `$types` table recorded, as the binary reader does.
- Reference (heavy test scene, Intel iGPU, warm): scene read 925 -> 47 ms (PNG decode was 898 ms of it), worst frame
  after activation 2.9 s -> ~100 ms with baked distance fields; the rest is the GI (surface cache, global SDF)
  catching up.
