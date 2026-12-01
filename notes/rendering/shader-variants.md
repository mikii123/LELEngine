## Shader variants, Engine/ParticlesUnlit.shader, built-in assets (2026-10-24)

- Keyword variants, Unity's `shader_feature` made automatic: `[Toggle]` (keyword NAME_ON), `[Toggle(KEYWORD)]` and
  `[KeywordEnum(A, Soft B)]` (NAME_A, NAME_SOFT_B; the value is the option's index) on Float / Int / Range properties
  (`ShaderProperty.Keywords`, `KeywordFor`); since 2026-10-28 a `[Toggle]` on a 2D texture is a map keyword
  (`IsMapKeyword`): on while the material has a texture in that slot (`Material.KeywordState` / `GetKeywords`), drawn
  as the texture field (tooltip names the keyword), not a checkbox. `Material.Program` is the shader's variant for the keywords of the
  material's values (`ShaderProgram.GetVariant(keywords)`: a program per sorted keyword set, made on first use from
  the same file with the keywords as defines, kept with the shader, deleted with it); `UsingShader` stays the asset.
  Every draw path uses `Program` (opaque per-object and GPU-driven buckets, transparent pass, skybox, scene-load
  preparation `AssetLoadScope`); `Material.RenderState` / `renderQueue` / `IsTransparent` are the variant's. The
  choice is cached per material (`VariantChoice`, keyword state packed in a long) and follows `SetFloat` at once.
- Render state per variant: the Properties block is filtered by `ShaderConditionals` (#if / #ifdef / #ifndef / #elif /
  #else / #endif; keywords, defined(), !, &&, ||) before its lines are read, so Blend / ZWrite / Cull / Queue lines can
  depend on keywords. New render state keyword `ShadowCaster Off` (`ShaderRenderState.CastShadows`): no opaque shadow
  map (`MeshRenderer.RenderShadowCastersWith`, the GPU-driven instance flag) and no transmittance
  (`TransparentShadows`). File programs fill `ShaderProgram.BuildLog` (stage and link messages) like generated ones.
- Builds: `BuildDependencies.CollectShaderVariants` (every shipped and built-in material: `ShaderVariant.Of`), checked
  offline by `ShaderValidator` (`LELEngine.Editor/Building`, glslang through Silk.NET.Shaderc 2.22, editor only, natives
  for win / linux / osx; no GL context, so it runs in batch mode, the Build tab and CI alike): every stage of each
  variant and of its instanced program (shaders including Instancing.glsl) as the preamble makes it for three kinds of
  GPU (`ShaderFeatures`: draw parameters ARB, GLSL 4.60 core, none), compiled for OpenGL 4.5 into SPIR-V that is thrown
  away (auto-mapped locations and bindings: SPIR-V for GL wants them); identical code once (fragment stages do not
  depend on the GPU kind; messages say "every kind of GPU" or name the kinds). `ShaderProgram.ReadSources(path,
  defines, features, lineDirectives)` gives the exact sources; with line directives (GL_GOOGLE_cpp_style_line_directive,
  checked copy only) messages read `Shaders/Broken.shader:36` / `BrokenInclude.glsl:6`. glslang declares
  gl_BaseInstanceARB from GLSL 4.50 only, so the ARB profile's vertex stages are checked as `#version 450` (the no-draw-
  parameters profile checks the file's own 430). One that does not compile stops the build (`GameBuilder`
  `ValidateShaderVariants`); not covered: driver limits and bugs, the link between stages. ~350 ms for 13 variants
  (64 stage sources). Listed in `Data/ShaderVariants.txt` (`ShaderVariantList`, "shader|KEYWORDS" lines, then one
  "scene|path|line numbers" line per build scene); the player compiles only its start scene's in the loader step
  "start scene's shaders" (after the renderer, before the scene), the game asks for the rest (next section).
  Runtime-made variants still compile on first use.
- Shader compilation the game controls (2026-11-15, the user's ask: the splash compiled every variant of the build;
  it must be short, compile only what the first scene needs, and the game's logic in the next scenes starts the full
  compile). Build: `BuildDependencies` records what each asset uses (`uses`, engine resources included; `UsedBy` =
  transitive), `CollectShaderVariants` returns a `ShaderVariantSet`: every variant, and per build scene the variants
  of the materials in its closure plus the always included shaders (scripts load those by path, in any scene); the
  build log names each scene's count. Player: `GameLoader.CompileShaderVariants` compiles `set.Of(startScene)` (all
  when the start scene has no list, e.g. a `scene=` override outside the build) and sets `ShaderCompilation.ListFile`.
  Runtime API (`LELEngine.Shaders.ShaderCompilation`): `CompileAll()` (one operation, returned again while it runs and
  after; dropped by `SceneManager.UnloadAll`), `CompileScene(path)`, `Compile(variants)`, `AllVariants`,
  `VariantsOf(scene)`; a `ShaderCompileOperation` (`Progress`, `DoneCount`, `IsDone`, `Failures`, `Completed`, awaitable,
  `Complete()` = waits for the rest) is finished on the main thread (`SceneManager.Update`: continuations, `Completed`,
  the log line `[Shader] Compiled <name>: N programs for M variants (K compiled already) in X ms over F frames (...)`).
  Editor play mode: `EditorApplication.CollectBuildShaderVariants` (registered as `ShaderCompilation.EditorVariants`)
  makes the build's set from the project on a worker thread at the first request of a play session (`IsListing`,
  progress 0 meanwhile); on New Frontier the first listing of an editor session takes ~9 s (later ones ~0.1 s), which
  on the main thread held play mode's first frame and tripped the script reload's leak check.
- Where it compiles (the user, after the first version stalled the menu: "try a separate context"):
  1. `ShaderCompileThread` (default, `ShaderCompilation.UseCompileThread`, `LEL_GL_DISABLE=compilethread` off): a hidden
     1 x 1 GLFW window sharing the main context, made on the main thread at the first operation (`TryCreate`, GLFW's hint
     defaults restored after); a worker thread makes it current only while it runs an operation (GLFW may destroy the
     window at exit when idle) and sets 0 driver compiler threads on it. Operations run there in order, the main thread
     only polls. On the compile thread `ShaderProgram.StartBuild` builds whole (compile, link, results, `glFinish` in
     `MarkBuilt`) before `built` (volatile, set last) flips, so other contexts only see finished programs; every program
     has a `buildLock` (`EnsureBuilt` / `StartBuild` / `Reload` / `Delete`), new programs are made unbuilt inside the cache
     locks (`InternalStorage.GetOrCreateShader`, `GetVariant`, the instanced variant: internal constructor `start: false`)
     and built after leaving them, the static `started` list is locked and never holds compile-thread programs, a
     program another context started is left to it (`BuildStartedElsewhere`), `ProgramBinaryCache` starts under a lock
     with atomic counters. `ShaderCompilation.DropAll` waits (max 10 s) for the thread to go idle.
  2. `ShaderCompileHelper` (player only: `Executable` = the game's own exe, `shaderhelper=0` off; needs the binary
     cache): the compile thread first checks which variants' programs (the shader's own, the variant, its instanced one)
     the binary cache lacks (`ShaderProgram.BinariesCached`: sources read and hashed as the constructor would, no GL), starts
     the game exe with `compileshaders=<request file in %TEMP%>` for those (GL version, data and cache folders, instanced,
     parent pid, variant lines; `Program.Main` runs `RunHelper` before anything else: hidden context of that version,
     `GLCapabilities`, `AssetDatabase`, cache folder; chunks of 8 started together, `done <i>` per variant on stdout; it
     quits when the parent is gone), waits for each `done` and loads the binary. A variant the helper did not report
     (it failed or ended) compiles on the thread. Dropping kills the helper.
  Why both: AMD's OpenGL driver (780M) holds every context of a process while one compiles. Main thread with parallel
  compile: the operation used 1.8 s of main-thread time but the menu drew ~24 frames in 14-15 s; compile thread: ~19
  frames in 14-17 s (0 or 64 driver threads alike); a second process compiling cold did not slow another player at all
  (900 frames 17.0 s alone, 17.1 s beside it). With the helper, cold: `CompileAll` 7.1-7.5 s over 308-324 frames (the
  helper's driver uses its own threads); warm: helper skipped ("all in the binary cache"), 0.55-0.67 s over 14-17 frames
  (loading a LitTextured binary still holds the main context 30-40 ms on AMD). The editor has no helper: compile thread
  only (its binary cache is usually warm: 633 ms for 19 programs).
- Measured on the 780M (New Frontier, 14 variants: Flight uses all 14, the menu 1; 22 programs with the instanced ones).
  The AMD driver keeps its own GL cache per executable path (`%LOCALAPPDATA%\AMD\OglCache`; the program binary hint gives
  other entries): a build copied to a new folder is cold for the driver, and a copy with its own boot.json `Title` has
  its own (empty) program binary cache too (`%LOCALAPPDATA%\LELEngine\<title>`, delete after). Flight as start scene,
  cold: the splash compiled 11.6 s (0.5-0.7 s warm); menu as start scene, cold: splash 1.7 s for its 1 variant, menu's
  first frame ~4 s after the start.
- Verify recipe (scratchpad `nfbuild` of session 72b68768): batch `-build`, the player with `scene=Scenes/Main.scene`
  (the build's start scene stays as set), cold copies as above, `screenshot=dir screenshotframe=4` (the player keeps one
  frame) for the menu's progress line, `exitframe=90` during the helper's compile (clean exit, no helper or request file
  left); NEW GAME in the editor through a temporary editor script run by CLI `exec`
  (`button.clickable.SimulateSingleClick(null)`): batch play mode's `key Enter` did not reach the menu's focused button.
  Also checked: a project shader edited on disk reloads in the editor (Reload under the lock), TestGame lumen / vct render.
- Program binary cache (`ProgramBinaryCache`, engine): `ShaderProgram.Build` (file programs, compute passes included)
  and `FromSources` (VFX kernels) load a program from the driver's binary (glProgramBinary) when one was saved for the
  same final stage sources, else compile, link (retrievable hint) and save (glGetProgramBinary). Files `<SHA-256 of
  the sources>.bin` in a folder per driver (hash of vendor / renderer / version / GLSL version, `driver.txt`), written
  aside and moved in; a refused binary (driver update) is deleted and compiled again; files unused for 60 days and all
  but the 3 most recent driver folders (only folders with a driver.txt) go at start. Off unless `Folder` is set: the
  player sets `%LOCALAPPDATA%/LELEngine/<title>/ShaderCache` (`shadercache=0` turns it off) and logs `[Player] Program
  binary cache: N loaded, M compiled and saved`. Probe (RTX 3080 Ti, 13 variants + engine passes = 41 programs, 1.9 MB):
  shader variants 6146 ms -> 83 ms, first frames 802 -> 131 ms, start scene shown 7.6 s -> 1.4 s (the 1 s splash);
  without the cache but with NVIDIA's own warm cache the variants still took 3.3 s. The editor uses it too since
  2026-10-26 (`%LOCALAPPDATA%\LELEngine\Editor\ShaderCache`, set in `Program.RunEditor`; `shadercache=0` turns it off):
  a shader edited in the editor has new sources, hence a new key, and compiles. Since 2026-12-01 a project's binaries
  are its Library's, compiled as its assets import (`notes/assets/shader-import.md`); the machine's folder keeps the
  project chooser's and Vulkan's pipeline cache.
- `Engine/ParticlesUnlit.shader` (Unity's Particles/Unlit): `BaseMap` x `Color` (HDR) x vertex color; `BlendMode`
  [KeywordEnum] Alpha (SrcAlpha OneMinusSrcAlpha), Premultiply (One OneMinusSrcAlpha, the map's color already
  premultiplied, tint alpha fades all), Additive (SrcAlpha One), Soft Additive (One OneMinusSrcColor, rgb x alpha),
  Multiply (DstColor Zero, rgb lerped to white by alpha), Opaque (opaque pass); `RenderFace` Both / Front / Back;
  `AlphaClip` [Toggle(ALPHA_CLIP)] with `Cutoff`; Opaque + clip draws in the transparent pass at queue GeometryLast+1
  (alpha-tested surfaces are not in the depth prepass). ShadowCaster Off in every mode. No Instancing.glsl: per-object.
  The material editor draws [KeywordEnum] as a combo, [Toggle] as a checkbox, and the variant's keywords.
- Built-in assets: `LELEngine/BuiltinAssets/Engine/...` (Content, copied to `BuiltinAssets/` next to the binaries of
  the editor and every player, like `ShaderLibrary` -> `Shaders/`): `Engine/Meshes/Cube.obj`, `Sphere.obj`, `Quad.obj`,
  `Engine/Materials/Default.material` (`Model.DefaultMaterialPath`). `AssetDatabase.EngineResourceFile` /
  `IsEngineResource` cover both roots for "Engine/..." paths; `ToAbsolute` maps engine paths to their file (they win
  over a project file of the same path), `ToRootAbsolute` is the root path (baked `.sdf` of built-in models in a
  build's Data). Read-only: no meta files (`EnsureMeta` returns null, `SaveMeta` keeps it in memory), no material
  extraction, `Material.Save` refuses them, inspectors draw them disabled, references store the path only. The
  GameObject menu and the default scene use them (`DefaultScene`); the object picker lists them for Mesh / Model /
  Material fields; new projects get only `Materials/Glass.material` and `Ground.material` from the template. Existing
  projects keep their old copies (`Meshes/*.obj`, `Materials/Default.material`) as ordinary assets.
- Verified with a probe project (scratchpad `UnlitProbe`: one quad per mode over a bar, `[ExecuteAlways]` script
  added with `addcomponent=`): editor render, mode switch and undo through `materialfield:` / `materialoption:`,
  switching from code, batch build (ShaderVariants.txt, report), the player's log and frame. glslang: materials of every
  engine material shader (Lit, LitTextured, LitTransparent, Skybox, SkyboxPanoramic, ParticlesUnlit) pass; a project
  shader with errors in one keyword variant (`Shaders/Broken.shader` + include) failed the build with both lines named
  and its other variant passed. Cache: cold / warm runs (frames equal), three binaries with a wrong format refused and
  replaced, `shadercache=0`.
