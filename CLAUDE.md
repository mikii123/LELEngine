# LELEngine notes

## How these notes work

- This file holds what every session needs: the user's graphics rules, building and running here, and the index of the
  knowledge base in `notes/` (one topic a file, folders by area). Before working on a part of the engine, open its
  notes from the index (below): each keeps its topic's whole story, the user's asks, rules and corrections, how it
  works, what was measured and verified, what was not checked.
- References between notes are paths from this folder (`notes/lighting/ray-traced-lighting.md`). A quoted name with a
  path ("Sliders" in `notes/editor/inspector-fields.md`) is a part of that note; "above" / "below" a part of the same note.
- New work goes into its topic's note (a bullet, or a dated `## ` section of its own there) or into a new note in the
  folder of its area, with a line for it in the index. Rules for every task stay in this file.

## Graphics rules (the user's, 2026-11-24)

- The main GI method is voxel cone tracing (VCT). Work on lighting, ray tracing and performance is judged by what it does
  to VCT first; Lumen and the ray traced features are secondary and must not make VCT slower or change how it looks by
  default.
- Zero ghosting, and nothing temporal beyond what the user explicitly agreed to: no history, reprojection or
  accumulation over frames in a new feature without asking first. What shows in a frame is what that frame computed
  (noise is averaged over space, or with more samples, not over time). The traced shadows of the third round broke this
  (accumulated over up to 16 frames: they brightened while things moved and settled at rest; the user: "wyglądają
  żałośnie") and lost their history (`notes/lighting/ray-traced-lighting.md`). Still temporal from that work, not asked about:
  the traced reflections' accumulation (Lumen with hardware ray tracing only).
- A change that costs performance where it is not asked for is a regression even with its settings off. Measure the
  engine before and after on the machine at hand with every new setting off, not only on the machine the work was done
  on, and measure twice: one evening's runs blamed the Vulkan recording thread, which later runs cleared
  (`notes/device/vulkan-cpu-path.md`).
- No workaround for one machine's GPU, driver or CPU may turn a feature off, or make it work or look different, on the
  other machines (the user's rule, 2026-11-24): fix it so it runs the same everywhere (the probe trace moved to a compute
  shader on every GPU, conservative rasterization's mode named in every pipeline, new textures zeroed on every GPU), or
  gate it on the capability that is the reason (the transmittance map's partial clears only where colour clears are slow:
  the same picture either way), never on a vendor.

## Editor rules (the user's)

- Gizmos (2026-11-02, restated 2026-11-29 after the navigation volumes broke it): the Scene view draws gizmos of the
  selected object's own components only, each only while it is enabled and expanded in the inspector
  (`EditorApplication.IsExpandedInInspector`); a folded component draws nothing, and neither do children or other
  objects. Every new gizmo checks it, built-in drawers and editor scripts' `OnSceneGUI` alike (`SceneViewPanel.DrawGizmos`).
  Overlays of the scene's state (the navmesh) are not gizmos. The Scene view's Nav checkbox off hides all of the
  navigation, its components' gizmos too (`notes/physics/gizmos-2d.md`).
- The progress bar is for work really being done (an import, a load, entering play mode), never for a check that may
  find nothing, and the editor's own saves cost no look over the project (2026-12-05, after the bar showed at every
  save): such a check begins `Progress.BeginQuiet`, and what follows a file written looks at that file's kind only
  (`notes/editor/progress-bar.md`, `notes/assets/files-changed-on-disk.md`).

## Building and running on this machine

- Since 2026-10-20 the `dotnet` on PATH is the .NET 10 SDK (10.0.401, `C:\Program Files\dotnet`): plain `dotnet build`
  works and built executables find the runtime. `C:\Users\Admin\.dotnet` holds no SDK any more. The older notes
  (NETSDK1045, `DOTNET_ROOT=C:\Users\Admin\.dotnet`) apply only on a machine whose PATH still has an older SDK.
- Debug outputs land in `<project>/bin/Debug/net10.0/` (Release in `bin/Release/net10.0/`). Shader library files
  are copied to `bin/.../Shaders/Engine/...` at build time. Python is not installed; use PowerShell with
  `System.Drawing` for image work (BMP to PNG, cropping).
- The RTX 3080 Ti machine (DESKTOP-MIKI) has the Vulkan SDK 1.4.370 (`C:\VulkanSDK\1.4.370.0`, winget
  `KhronosGroup.VulkanSDK`, 2026-12-21): `LEL_VULKAN_VALIDATION=1` finds the Khronos layer, the Crash Diagnostic Layer
  is there (`VK_INSTANCE_LAYERS=VK_LAYER_LUNARG_crash_diagnostic`). A diagnostic tool that is missing gets installed (or
  proposed at once), not worked around (the user, 2026-12-21). Scripts that drive the editor poll for it (the CLI's
  `status`, `wait idle`) and wait only as long as the effect takes, never fixed long sleeps (the user, 2026-12-21).
- GPUs: the C:\NewFrontier machine has only an AMD Radeon 780M (OpenGL 4.6; the volumetrics and lights measurements of
  2026-11 are from it); the C:\Users\Miki\NewFrontier machine an Intel Core Ultra 7 155H's Arc iGPU (15.4 GB of RAM
  shared with it: mind the memory, `notes/device/vulkan-uploads-memory.md`); other notes measured on an NVIDIA RTX 3080 Ti,
  an RTX 5070 Ti or an Intel iGPU, as they say.
  On the NVIDIA card small test scenes run at 1000+ fps with vsync off, so
  frame-count based automation (`exitframe`, `dumpframe`) covers well under a second: prefer `exitseconds=S` and
  `dump=1 dumpafter=S` for anything time dependent.
- Engine work is committed and pushed to `master` like a project's own work, in the submodule of the project it was
  made for, and that project's submodule pointer is committed and pushed after it (the user, 2026-12-21: the old rule
  "never commit or push, the user does" was wrong). Commit messages name engine features, never a game.
- `dotnet publish LELEngine.Editor -c Release -r <rid>` gives an editor ready to build games: the player is published
  by its own `dotnet publish` processes (target `PublishPlayer`) for `PlayerRuntimeIdentifier` (default the editor's
  RID) twice: framework-dependent into `Player/`, self-contained into `PlayerSelfContained/`
  (`PlayerSelfContained=false` leaves it out; no RID: `Player/` portable, no self-contained player), plus
  `LELEngine.Editor.Console.exe` on Windows. `dotnet build` copies only the framework-dependent build output
  (`CopyPlayer`, without `bin/.../<rid>/` and `publish/`); a development editor publishes `PlayerSelfContained/` from
  the sources (path in the `LELEngine.PlayerProject` assembly metadata, absent when publishing) the first time a build
  asks for it and again when `Player/` changed (`PlayerSelfContained.stamp`). Project setting `BuildSelfContained`
  (Project.json, Build tab "Self-contained", batch `-selfContained [true|false]`) picks the player (`PlayerFiles`).
  A build's folder holds the executable, `Data/`, `Licenses/` and `Bin/` with everything that runs
  (`notes/platform/player-build.md`, "The build's folder"). `GameBuilder` renames the player's app host
  (`LELEngine.Player.exe`, or `LELEngine.Player` for a Linux / macOS player) to the game's name. A player published
  with a runtime identifier is compiled ahead of time (ReadyToRun, 2026-11-19: the publish restores the SDK's
  crossgen package from NuGet once, and an editor's publish copies it to `Crossgen/` next to the editor); the project's
  build setting Compile Ahead Of Time (`BuildReadyToRun`) compiles the game's scripts with it too and fails a build
  that cannot (`notes/runtime/first-use-at-load.md`).
- The editor starts with the project chooser in its own window (`LauncherWindow`) unless the command line names a
  project (`project=`, `newproject=`, `-projectPath`): automated runs must pass one. File > Close Project hides the
  editor's window and shows the chooser (same GL context: engine caches stay valid). The editor window's place and
  maximized state are in `%APPDATA%\LELEngine\Editor\window.json`, not used by automated runs (`focus=0`,
  `exitframe=`, `screenshot=`). Everything of a project's editor state (layout, windows, hidden objects, the scene
  camera, play sessions, the cache server) is in its `UserSettings/`, never committed (`notes/editor/user-settings.md`).
- The editor compiles a project's scripts with the `dotnet` on PATH: for automated editor runs on a project with
  scripts, put `C:\Users\Admin\.dotnet` first on PATH too, otherwise every script build fails with NETSDK1045.
- The GL context is core forward-compatible: legacy GLSL (`gl_FragColor`, `texture2D`, `attribute` / `varying`)
  does not compile. Intel's compiler warns "barrier call inside control flow" for a `barrier()` in a loop
  (`RadianceCacheSH.shader` unrolls its reduction for that).

## Index

### platform: the framework, the player, builds

- `notes/platform/native-bindings.md`: the engine's own bindings (`LELEngine/Interop`; 2026-12-31, no framework under the
  engine any more): Vulkan and OpenGL generated from Khronos' registries (`LELEngine.BindingsGenerator`: a new Vulkan
  extension starts there), GLFW, VMA and shaderc built from source (GLFW for macOS: its own release) and shipped as
  packages in the repository (`LELEngine.Natives`, a rebuild needs a new version); windowing, input, math.
- `notes/platform/player-startup.md`: the player's start, boot.json, the hidden window, the splash screen.
- `notes/platform/player-build.md`: the build's scenes only by the Build settings' list (a saved scene no longer joins
  it, 2026-12-21); what `GameBuilder` ships (`BuildDependencies`), always included shaders, batch builds;
  a build's memory (images' headers only in a run that draws nothing), JSON without types converted by the classes
  (2026-12-19); the build's folder (2026-12-27): the executable, `Data/`, `Licenses/` and everything that runs in
  `Bin/` (`AppHost`), no stale or debugger files in the players; only the licenses that have to go with a game (2027-01-01).
- `notes/platform/build-preprocess.md`: the editor scripts' build steps (`IPreprocessBuild`): run before a build, they
  ship changed copies of assets (`BuildPreprocess.Edit`) while the project's own stay as they are.
- `notes/platform/frame-pacing-vsync.md`: frame pacing and vsync (a game's "stuttering", 2026-11-12); since 2026-12-14
  the mean rate over a band, locked onto the display's measured refresh; since 2026-12-19 (a game slowing down and
  speeding up where refreshes were lost in runs) the step held on the display's whole refreshes, a third of the debt
  past the dead band paid every frame, the replay of recorded sessions it was judged by.

### device: the graphics device, OpenGL and Vulkan

- `notes/device/graphics-device.md`: the engine's own graphics API with OpenGL and Vulkan under it; resources,
  pipelines, validation, the `LEL_VULKAN_*` switches.
- `notes/device/vulkan-ordering-caches.md`: Vulkan commands ordered by their resources' uses, layouts, pipeline and
  descriptor caches, speed against OpenGL; independent dispatches (no barrier between them, on both devices).
- `notes/device/vulkan-queues-submissions.md`: the async compute queue, submissions, frames in flight, memory
  aliasing, clears; a split's frame memory, descriptor pools and uses carried to the next submission (2026-12-21: the
  device lost after leaving play mode with Lumen, and how NVIDIA's checkpoints and device fault report found it).
- `notes/device/vulkan-cpu-path.md`: a draw's CPU cost, the recording thread, push constants, pipeline libraries.
- `notes/device/frame-structure.md`: async compute by default, the frame graph, frames in flight as a setting.
- `notes/device/vulkan-uploads-memory.md`: uploads' staging memory (flushed past 128 MB), the editor's textures from
  the builds' bakes (the Intel laptop, 2026-11-23).
- `notes/device/vulkan-3d-texture-copies.md`: 3D texture copies through a buffer (device lost on an RTX 5070 Ti;
  reported on NVIDIA's developer forum, the thread's link there).
- `notes/device/new-textures-zero.md`: new Vulkan images start zero (random colours after a GI switch).
- `notes/device/dxgi-presentation.md`: Vulkan windows on Windows presented through DXGI flip-model swapchains
  (`DxgiPresenter`: textures and fences shared with Direct3D 11); that alone still followed the compositor's clock (a
  75 Hz window beside a 240 Hz monitor), so under vsync presents go right after the blank of the window's monitor
  (`VBlankWaiter`), either way; since 2026-12-25 only with several displays and past the blank's end (one display: DXGI's
  own pacing), as presents at its very end were shown a refresh early or late in turn while every count was even; a frame
  ready after its blank goes out at once (2026-12-19: the blanks counted by a
  thread, one frame in six had lost a refresh at the edge of a 95 Hz one; TestGame's `PacingProbe`); the fallback to
  Vulkan swapchains, its switches, `presentation` in the play sessions.
- `notes/device/shader-compile-immutable-textures.md`: OpenGL's parallel shader compile, programs compiled together,
  immutable textures.

### rendering: shaders, materials, meshes, what draws

- `notes/rendering/layers-camera-stack.md`: layers, `LayerMask`, cameras' culling masks, the camera stack.
- `notes/rendering/shader-variants.md`: keyword variants (`[Toggle]`, `[KeywordEnum]`), Engine/ParticlesUnlit, built-in
  assets.
- `notes/rendering/lit-textured.md`: Engine/LitTextured: workflows, maps, the GI's surfaces.
- `notes/rendering/detail-maps-lod.md`: detail maps, LOD groups.
- `notes/rendering/uv2-textures-srgb.md`: sRGB output, the second UV set, textures past 8, lelTime, FBX pivots and
  tangents.
- `notes/rendering/refraction.md`: GrabPass, REFRACTION of LitTransparent / ParticlesUnlit, refracting VFX outputs.
- `notes/rendering/trails-gradients-soft-particles.md`: TrailRenderer, Gradient, ParticlesUnlit tiling, soft particles.
- `notes/rendering/skybox.md`: the skybox's tilt and rotation, the GI's sky lookup.
- `notes/rendering/impostors.md`: impostor bakes, a material shader's own passes, drawing over an impostor (its
  billboard and surface as includes: `Engine/ImpostorBillboard.glsl`, `Engine/ImpostorSurface.glsl`).
- `notes/rendering/material-property-block.md`: MaterialPropertyBlock, `[PerRendererData]`, overlay materials
  (`MeshRenderer.AddOverlay`: a layer over a renderer's own mesh, with its LOD level), `ICustomRenderer` (what a
  game's own effects build on), dynamic meshes (`Mesh.Dynamic`: only what a frame wrote is sent, with the trails).
- `notes/rendering/mesh-baker.md`: the Mesh Baker window, `MeshCombiner`, .mesh assets.
- `notes/rendering/mirrored-transforms.md`: mirroring transforms drawn wound the other way.
- `notes/rendering/static-batching.md`: the Static flag, static batching.
- `notes/rendering/frustum-culling.md`: `ViewCulling` of what draws one by one; the bounds an `ICustomRenderer` gives.
- `notes/rendering/super-sampling.md`: super sampling (SSAA) and its factors.
- `notes/rendering/ascii.md`: `AsciiRenderer`: a camera's picture drawn with text characters, picked by their shape.

### lighting: GI, ray tracing, lights

- `notes/lighting/lighting-settings.md`: Project Settings > Lighting laid out by feature (where every setting is now).
- `notes/lighting/voxel-gi.md`: voxel cone tracing, the main GI: injection, bounces, cones.
- `notes/lighting/vct-on-vulkan.md`: VCT and distance fields on Vulkan: conservative voxelization, ray-traced cones.
- `notes/lighting/hardware-ray-tracing.md`: acceleration structures and ray queries for Lumen's rays.
- `notes/lighting/ray-traced-lighting.md`: Lumen without distance fields, traced shadows and reflections.
- `notes/lighting/ray-tracing-third-round.md`: shadows traced everywhere, VCT and VFX on rays (2026-11-24).
- `notes/lighting/lumen-probe-rays-compute.md`: Lumen's probe rays from a compute shader (Intel's driver lost the device).
- `notes/lighting/gi-method.md`: the GI method fixed while running; only the active one allocates.
- `notes/lighting/sky-lighting.md`: the GI's own sky cubemap.
- `notes/lighting/gi-volume-placement.md`: the GI volume following the camera.
- `notes/lighting/distance-field-atlas.md`: the mesh distance field atlas: shapes, settling, freeing, growing.
- `notes/lighting/surface-cache-atlas.md`: Lumen's surface cache atlas full: no cost a frame, no line per object.
- `notes/lighting/gi-draw-tables.md`: `GIDrawTable`: the GI's voxelization and grid shadows drawn from instance tables.
- `notes/lighting/directional-lights.md`: several directional lights in every shader and lighting mode.
- `notes/lighting/local-lights.md`: the `Light` component (point, spot): falloff, the light buffer, GI, volumes.

### effects

- `notes/effects/vfx-particles.md`: GPU particles: the VFX graph, compiler, runtime, editor; stopped effects
  (`isFinished`, a stop cancelling a pending play); bounds holding the particles as drawn (culling, freezing, a
  spawning emitter seen), a phase's dispatches without barriers between them, properties set without re-baking.
- `notes/effects/volumetrics.md`: volumetric objects (clouds, fog, storms), made clouds kept.
- `notes/effects/volumetrics-lights.md`: volumes lit by more lights, volumes' light into the GI.
- `notes/effects/camera-shake.md`: `CameraShake`, profiles, sources.

### physics: 2D physics, navigation

- `notes/physics/navigation.md`: scene navigation: agent types, bakes from 2D colliders, bake obstacles, bounds volumes;
  Bounds Shape Outline (the ground the convex outline round what the scene holds, widened by Padding) and the baked
  outline kept per navmesh (`SceneNavMesh.Reach`), reversible initial cuts (`NavMeshData.InitialCarves`), background
  linking, validation before the first frame (`NavMeshCarver.Settle`) and the Colliders shape. The carver never writes an obstacle's
  transform (it drifted the local values at every job, 2026-12-16); a bake writes only into the scene's own folder (a
  copied scene bakes its own, not its original's: 2026-12-18).
- `notes/physics/navigation-areas.md`: navigation areas (names, costs), cylinder modifier volumes.
- `notes/physics/collision-avoidance-orca.md`: ORCA written for the engine (`Orca.Solve`: discs, capsules, shares and
  horizons per neighbour, one-sided walls, the rule of the road), the neighbour grid (`NeighbourGrid`), a navmesh's
  walls for it (`NavMeshWalls`); what ORCA alone does not do; its benchmark.
- `notes/physics/overlap-collider.md`: `Collider2D.OverlapCollider`.
- `notes/physics/pre-solve.md`: `Collider2D.preSolve`: a contact decided before the solver.
- `notes/physics/task-system.md`: Box2D's task system (`PhysicsTaskSystem`): worker indices, one system per worker count.
- `notes/physics/gizmos-2d.md`: the 2D physics gizmos in the scene view, editing while expanded.

### runtime: scripting API, loading, input

- `notes/runtime/scene-loading.md`: `SceneManager`, `LoadScene` / `LoadSceneAsync`; several loaded scenes (the UI's
  input once for all, `SetParent` across scenes, the Hierarchy listing them in play mode).
  `SceneLoadOperation.Activating` lets a load transfer live roots before the new scene starts.
- `notes/runtime/first-use-at-load.md`: first use at load, not in play: prefabs read through, effects compiled, fields
  kept; ReadyToRun.
- `notes/runtime/resources-load-async.md`: `Resources.LoadAsync`, `ResourceRequest`.
- `notes/runtime/texture-import-batch.md`: a load's textures on worker threads (`TextureImportBatch`).
- `notes/runtime/destroy-null-check.md`: destroying objects, `EngineObject`'s flags, the null-check weaver.
- `notes/runtime/component-lookups.md`: `GetComponent` and its kin with interfaces, Rigidbody2D settings.
- `notes/runtime/input-system.md`: the input system (Rewired-like): actions, maps, layouts.
- `notes/runtime/keys-one-press.md`: keys: one press is one event, as in Unity (no repeats).
- `notes/runtime/player-prefs.md`: PlayerPrefs on disk, `Application.persistentDataPath`.

### animation, audio, UI

- `notes/animation/animation-system.md`: clips, Animator, state machines, the Animation window.
- `notes/animation/timeline.md`: Timeline (Unity's, with Audio Studio's logic).
- `notes/animation/animation-curve.md`: `AnimationCurve` and the curve editor.
- `notes/audio/audio-studio.md`: audio: FMOD-like events, banks, Audio Studio; the audio built into every project
  (`ProjectSettings/Audio.lelaudio`, no audio project to make or choose).
- `notes/ui/runtime-ui-additions.md`: `Time.timeScale`, panel navigation, Painter2D, SVG texture references, image row order, render textures in the UI,
  layout fixes, drop downs, USS transitions and named keyframe animations, scheduled items resumed after they ended.
  See “Large animated panels” for local style changes, pointer state dependencies, layout rounding,
  inert groups and reusable texture camera renderers.
  “Geometry after a visibility change” covers elements added under hidden parents.
- `notes/ui/text-distance-field.md`: UI text: distance field range, shadows and outlines.

### assets: import, files, caches

- `notes/assets/models-and-meshes.md`: models, meshes as sub-assets, mesh assets.
- `notes/assets/scene-asset.md`: `SceneAsset`: a field referencing a scene file (by GUID, as any asset).
- `notes/assets/prefabs.md`: prefabs: variants, nested prefabs, overrides.
- `notes/assets/project-panel-moves.md`: asset moves and deletes, the Project panel, models imported whole; a scene
  renamed or moved takes its own folder along; files dropped from Explorer imported (2026-12-19).
- `notes/assets/preimport.md`: assets' full import before the project opens.
- `notes/assets/shader-import.md`: shaders compiled as an import step into `Library/ShaderCache` (local only), their
  errors as sticky Console errors.
- `notes/assets/library-cache-server.md`: the Library cache server (Preferences > Cache Server) and its protocol.
- `notes/assets/when-things-are-written.md`: the scene on its Save, everything else as it changes (the user's rule).
- `notes/assets/scene-changed-on-disk.md`: the scene changed on disk: reload, merge, conflicts.
- `notes/assets/files-changed-on-disk.md`: every other file changed on disk: what reloads, only with the editor in front.
- `notes/assets/deterministic-documents.md`: deterministic documents, Force Reserialize All Assets.

### editor

- `notes/editor/editor-start.md`: the editor's start: the windows first, the project over frames.
- `notes/editor/editor-scripts.md`: custom inspectors, editor windows, menu items, script domains, the leak report;
  scene overlays (`SceneOverlay`: the Scene view's drawing of a scene's state, whatever is selected); `ISceneSaved`, the
  editor scripts' hook after a scene's file is written; `EditorGUIUtility.PingObject`, `EditorUtility.MoveAsset`; the
  scripts' sections of the Preferences window (`[SettingsProvider]`), `EditorPrefs` (2026-12-18); a texture drawn in a
  script's window (`EditorGUILayout.Image`) and PNG files from pixels (`ImageConversion.EncodeToPNG`), 2026-12-20.
- `notes/editor/floating-windows.md`: a window taken out of the dock space is a window of the system (Dear ImGui's
  multi-viewports on the engine's windows, `ImGuiViewports`: other monitors, maximize, docking back; owned by the main
  window; input in the desktop's coordinates; the game's input from a floating Game window), 2026-12-18.
- `notes/editor/scene-view-drops.md`: a prefab or model dragged over the Scene view shows under the mouse at once
  (Unity's drag preview); where new objects go (`ObjectPlacement`, editor scripts), 2026-12-18.
- `notes/editor/inspector-fields.md`: serialized slots, drag and drop, polymorphism, ScriptableObjects, `[ShowIf]`,
  sliders, the inspector's icons and colours.
- `notes/editor/multi-selection.md`: selecting several objects, multi-object editing (inspector, hierarchy, project).
- `notes/editor/layer-attribute.md`: `[Layer]` on an int field.
- `notes/editor/level-list.md`: `LevelList`: script and shader lists in levels; public for editor scripts, a fuzzy search
  (best first), items' colours and search texts (2026-12-18).
- `notes/editor/selection-shortcuts.md`: Delete, Ctrl+D, Ctrl+C, Ctrl+V on what the inspector shows wherever the focus is
  (objects, else project files; copy and paste new), duplicating any asset or folder ("Name 1", new GUIDs; a scene
  without its folder), the Project panel's Duplicate (2026-12-18).
- `notes/editor/scene-view-navigation.md`: the Scene view's wheel, pan, look, fly, the navigation depth, camera drags.
- `notes/editor/game-view.md`: the Game view's toolbar, debug overlay, draw statistics.
- `notes/editor/views-render-on-demand.md`: views render on demand: Always Refresh, `Application.RequestRepaint`.
- `notes/editor/play-mode-keyboard.md`: in play mode the keyboard is the game's.
- `notes/editor/progress-bar.md`: the progress bar of long tasks.
- `notes/editor/menu-bar-status.md`: the main menu bar's status: its icon (spinning, check, cross) and colour.
- `notes/editor/console-preferences-theme.md`: the Console and stack traces, Preferences, the theme, the hierarchy
  (selection, visibility, reordering, folding), layouts, Maximize On Play, the Scene toolbar.
- `notes/editor/user-settings.md`: a project's user settings (2026-12-21, the user's ask: they mixed between projects):
  `UserSettings/` in the project, never committed (its own `.gitignore`): layout, windows open, the hierarchy's folding
  and hidden objects, the scene view's camera, play sessions and the cache server (`EditorPreferences.Project`), the
  windows' toggles; what stays shared in `%APPDATA%`; a project's own servers through a project switch; another
  project's layout in the same window (`ImGuiController.UseLayout`, the CLI's `open-project`); the migration from the
  shared files (`UserSettings.Seed`).
- `notes/editor/thumbnails.md`: thumbnails from `Library/ThumbnailCache`.

### automation, tests, profiling

- `notes/automation/editor-automation.md`: `EditorAutomation`, the CLI (`-listen`), batch editors, window screenshots;
  UI commands in batch mode (the windows' code run on demand, nothing rendered), `invoke`, `create`, rotations,
  curves and gradients as values, copies' names; objects of the scene for reference fields, list elements by index
  (adding, `Count`), `click tree:` folding nodes; prefab mode's Auto Save writing every `set`; asset files made (the
  Project panel's kinds, any ScriptableObject class: `create-asset`, `AssetCreation`), copied, moved, found, traced to
  what uses them (`references`); list elements inserted, removed, moved; objects deleted, copied, (de)activated,
  instantiated from and saved as prefabs; a batch editor's commands at once, not at its clock's ticks (2026-12-19: a
  command 1 ms instead of 90, what still keeps the clock).
- `notes/automation/unit-tests.md`: games' unit tests: Tests folders, the Test Runner.
- `notes/profiling/hitch-profiler.md`: the hitch profiler (`FrameProfiler`, `LEL_HITCH`).
- `notes/profiling/play-sessions.md`: play session recording, the play session server, other devices' sessions
  through the CLI; the display's side per frame (scan line, DWM), fixed steps, teleports, CPU and GPU memory, the
  game's own values (`FrameProbes`); what the display showed of the presents (2026-12-19: the DXGI swapchain's
  statistics, `GraphicsContext.TryGetPresentStatistics`: frames shown twice, frames never shown); what the monitor scans
  out, from Windows' display events (2026-12-25: `logman`, no administrator rights).
- `notes/profiling/many-objects-cpu.md`: scenes of thousands of objects (2026-12-21): callbacks only to the classes
  that have them (`Behaviour.Callbacks`, the scene's callback lists), the passes' kinds sorted once
  (`BehaviourIndex`; no static scratch list keeps an index past play mode: `Forget`), local matrices put together at
  once, the GPU scene's matrices on all cores, the keyword lookup; the passes over every renderer or component as facts read on all cores and decisions in order (the GPU
  scene's gathering, `Partition`, the scene's list rebuild), last frame's matrices kept in the renderers; reading frame
  times on a machine that is busy or hot; a CPU sampling recipe (`dotnet-trace`).
