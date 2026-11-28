## Player build output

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
    editor still builds them on first use (then keeps them on the `Mesh`).
- Batch builds: `LELEngine.Editor.exe -batchmode -projectPath <folder> -build <output> -logFile <file>` (the WinExe
  opens no console window, `LELEngine.Editor.Console.exe` does). The log has `Baked N textures to KTX ...` and
  `Distance fields: ...` lines.
- Reference (heavy test scene, Intel iGPU, warm): scene read 925 -> 47 ms (PNG decode was 898 ms of it), worst frame
  after activation 2.9 s -> ~100 ms with baked distance fields; the rest is the GI (surface cache, global SDF)
  catching up.
