## Models and meshes

- Every mesh file is a model (`LELEngine/Model`): `ModelAssets.Load(path)` gives a `Model` (node hierarchy, meshes
  as sub-assets named after their node, material slots), `Model.Instantiate(scene, parent)` builds GameObjects with
  MeshRenderers. Code-built scenes use it too: `DefaultScene.Instantiate` / `EditorApplication.CreateModelObject` in
  the editor, `SceneModels` in `TestGame.Scenes` (full asset paths: `Meshes/cube.obj`, `Materials/X.material`).
- Backends: `ObjModelBackend` (built into the engine, .obj + .mtl, works without the editor, e.g. in TestGame) and
  `AssimpModelBackend` (editor, Silk.NET.Assimp: fbx, gltf/glb, dae, 3ds, blend, ply, stl), registered in the
  editor's `Program.Main` with `ModelMaterialExtractor` (writes `<name>.material` next to the model with the engine's
  `Engine/LitTextured.shader` / `Engine/LitTransparent.shader`, embedded textures as image files next to it too,
  never overwrites; only materials a mesh uses, as Assimp adds an unused default material to every glTF file).
  Since 2026-10-22 both are recorded by GUID in the model's meta (`ModelImporter.materialAssets` / `textureAssets`,
  Unity's external object remap, left out of the import stamp): a renamed or moved material or texture stays the
  model's (the next import finds it, no duplicate). What older imports put in `Materials/` and `Textures/` moves next
  to the model on the next import (extractor layout 3 in the stamp makes every model import once); emptied folders go.
  Unnamed embedded images (glTF) are named `<model> Texture <n>`, so models in one folder don't share them.
- The lit shaders (`Lit`, `LitTextured`, `LitTransparent`) are engine shaders in `LELEngine/ShaderLibrary/Engine`
  (the GI and shadow contracts live there); new projects get no copies. A material naming a project copy that no
  longer exists (`Shaders/Lit.shader`) loads `Engine/Lit.shader` (`AssetDatabase.EngineShaderFallback`). Imports cache in `Library/ModelCache`
  (`ModelAssets.CacheFolder`, set when a project opens); player builds write the imported binary (`LELMODEL`
  magic) under the model's own file name, so the player never needs Assimp.
- `LitTextured`: maps, workflows and what the GI reads of them are in
  `notes/rendering/lit-textured.md`. `Material.SetUniforms` binds the neutral default of every texture the shader declares and the material lacks,
  and `OpaquePass` does the same (`Material.SetDefaultTextures`, since 2026-10-28 also the declared defaults of the
  non-standard numbers) for GPU-driven buckets without a material: an unbound sampler read whatever an earlier draw
  left on its unit (2026-10-22).
- `Mesh` is indexed (`Vertices`, `Indices`, `SubMeshes`); `GetTrianglePositions()` serves CPU queries (picking,
  navmesh, SDF build). `MeshRenderer` has one material per sub-mesh (`Materials`, `GetMaterial(i)` repeats the last
  slot); a renderer can be in both the opaque and the transparent list (`HasOpaqueParts` / `HasTransparentParts`),
  every pass draws its own sub-meshes (`RendererPart` in `GpuScene`: one GPU instance per opaque sub-mesh).
- FBX units: `UnitScaleFactor` from the scene metadata is applied by the import (Assimp does not); verified with
  Unity's SkyCar.fbx (2.32 x 1.45 x 4.47 m). Node matrices from Silk.NET are row-major with the translation in the
  4th column: transpose before `Matrix4x4.Decompose`.
- Test hook: `addmodel=N;Models/Car.fbx|M;...` instantiates model files at frames N, M.
- Mesh assets (2026-11-19): `ModelAssets.MeshExtension` ".mesh" is a model file holding imported data (`LELMODEL`),
  one node and one mesh; see `notes/rendering/mesh-baker.md`.
- Fixed 2026-12-25 (nightly review): `ModelAssets.Load` checked its cache, then read the file outside the lock and
  stored the model without looking again, so the loading thread (a background scene or `Resources.LoadAsync`) and the
  main thread loading the same file each kept a `Model` of their own, the last one replacing the first in the cache:
  unloads and `SaveMesh` released only the cached copy's geometry. The first one stored wins now, as in `TextureAssets`.
