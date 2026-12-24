using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using LELEngine.Shaders;
using LELEngine.Graphics;
using LELEngine.Mathematics;

namespace LELEngine.Rendering
{
	/// <summary>One sub-mesh of a renderer, drawn with the renderer's material of that slot.</summary>
	public readonly struct RendererPart
	{
		#region Constructors

		public RendererPart(MeshRenderer renderer, int subMesh)
		{
			Renderer = renderer;
			SubMesh = subMesh;
		}

		#endregion

		#region PublicFields

		public MeshRenderer Renderer { get; }
		public int SubMesh { get; }
		public Material Material => Renderer.GetMaterial(SubMesh);

		#endregion

		#region PublicMethods

		/// <summary>The opaque sub-meshes (with indices) of the renderers, in order.</summary>
		public static void CollectOpaque(IReadOnlyList<MeshRenderer> renderers, List<RendererPart> parts)
		{
			parts.Clear();
			foreach (MeshRenderer renderer in renderers)
			{
				Mesh mesh = renderer.Mesh;
				if (mesh == null)
				{
					continue;
				}

				for (int i = 0; i < mesh.SubMeshCount; i++)
				{
					if (mesh.SubMeshes[i].IndexCount > 0 && !renderer.IsSubMeshTransparent(i))
					{
						parts.Add(new RendererPart(renderer, i));
					}
				}
			}
		}

		#endregion
	}

	/// <summary>One multi-draw call of the opaque pass: the instanced variant of a shader and the uniform state its instances share.</summary>
	public sealed class OpaqueBucket
	{
		#region PublicFields

		/// <summary>Instanced variant of the materials' shader.</summary>
		public ShaderProgram Program { get; internal set; }

		/// <summary>Material whose own (non-standard) uniforms the call sets; null when the materials only have standard parameters.</summary>
		public Material Material { get; internal set; }

		public bool ReceiveShadows { get; internal set; }
		public bool ReceiveGI { get; internal set; }

		// The tables are shared by all cameras in a stack. A disjoint bucket cannot produce a single
		// draw on this view, even before the GPU tests each instance's layer and bounds.
		internal uint Layers;
		internal bool OnLayers(int mask) => (Layers & unchecked((uint)mask)) != 0;

		/// <summary>
		///     The G-buffer maps of the material's variant (<see cref="Passes.GeometryPrepass.MapsOf" />; 0: none): the
		///     geometry prepass draws such a bucket on its own with them, the others together.
		/// </summary>
		public int GeometryMaps { get; internal set; }

		/// <summary>
		///     The materials' shader draws the geometry prepass itself (<see cref="ShaderRenderState.CustomGeometryPrepass" />):
		///     the prepass draws the bucket with <see cref="Program" />'s variant of that pass.
		/// </summary>
		public bool CustomGeometryPrepass { get; internal set; }

		/// <summary>
		///     The materials' shader draws its shadow casters itself (<see cref="ShaderRenderState.CustomShadowCaster" />):
		///     the shadow pass draws the bucket on its own (<see cref="GpuScene.DrawShadowBucket" />) with
		///     <see cref="Program" />'s variant of that pass.
		/// </summary>
		public bool CustomShadowCaster { get; internal set; }

		/// <summary>The shader draws one of the depth passes itself: every depth pass draws the bucket on its own.</summary>
		public bool HasOwnPasses => CustomGeometryPrepass || CustomShadowCaster;

		/// <summary>First instance of the bucket in the instance table, and their number.</summary>
		public int Start { get; internal set; }

		public int Count { get; internal set; }

		#endregion

		#region InternalFields

		// The frame's parts in the bucket: their places among the gathered parts (GpuScene.candidates).
		internal readonly List<int> Members = new List<int>();

		#endregion
	}

	/// <summary>
	///     The frame's opaque sub-meshes on the GPU (transparent ones draw per object in the transparent pass), for
	///     GPU-driven rendering: an instance per renderer and opaque sub-mesh in an instance table (world and normal matrices,
	///     local bounds, the mesh range in <see cref="GeometryPool" />, material index, flags), a material table (the
	///     standard parameters Color, Emissive, Roughness) and the opaque buckets (one per shader variant and shared
	///     uniform state). Rebuilt every frame from the renderers of every camera of the stack; each view (a camera,
	///     a shadow map) is culled by Engine/InstanceCull.shader against its frustum and its layer mask (an instance
	///     holds the bit of its object's layer), which writes the draw commands, and drawn by one multi-draw indirect
	///     call per bucket. The instance table holds the buckets whose materials draw maps into the G-buffer
	///     (<see cref="OpaqueBucket.GeometryMaps" />) after the others, so the geometry prepass draws everything before
	///     them in one call (<see cref="DrawCameraPlainGeometry" />), and last the buckets whose shader draws a depth pass
	///     itself (<see cref="OpaqueBucket.HasOwnPasses" />: billboards standing for a mesh, surfaces cut out by alpha),
	///     so the shadow pass draws everything before those in one call (<see cref="DrawShadowCasters" />) and each of
	///     them with its own program (<see cref="DrawShadowBucket" />). Sub-meshes of such shaders that cannot be in a
	///     bucket (<see cref="OwnPassParts" />) are in no table: every pass draws them one by one.
	///     Native path: commands compacted in instance order, the draw count read by the GPU
	///     (<see cref="CommandList.DrawIndexedIndirectCount" />), the instance index from gl_BaseInstance, the culling scan with subgroup
	///     operations. Fallbacks, each on its own: one command per instance with instance count 0 when culled, a
	///     per-instance attribute (see <see cref="GeometryPool" />), a shared memory scan.
	///     Holds no scene references between frames (<see cref="EndFrame" />), so an unloaded scene can be collected.
	/// </summary>
	public sealed class GpuScene : IDisposable
	{
		#region PublicFields

		public const int InstanceBinding = 10;
		public const int MaterialBinding = 11;
		public const int CommandBinding = 12;

		// 13 and 14 are also the light list's (LightBuffer.ListBinding, ClusterBinding): the culling binds its buffers there
		// right before its dispatch, the programs reading the lights bind those before they run.
		public const int CountBinding = 13;
		public const int SegmentBinding = 14;

		/// <summary>
		///     Last frame's world matrix per instance (same order as the instance table), read by the geometry prepass for motion
		///     vectors. Bound before every cull and draw (<see cref="BindTables" />): the lights' cluster build writes there.
		/// </summary>
		public const int PreviousModelBinding = 15;

		/// <summary>Instance flag: casts shadows.</summary>
		public const uint CastsShadowsFlag = 1;

		/// <summary>The context can run GPU-driven rendering (shader storage blocks in vertex and fragment shaders, bindings up to 14).</summary>
		public static bool IsSupported => GraphicsCapabilities.MaxShaderStorageBindings > SegmentBinding && GraphicsCapabilities.VertexShaderStorageBlocks >= 1 && GraphicsCapabilities.FragmentShaderStorageBlocks >= 2;

		/// <summary>The previous world matrices can be bound next to the instance table (one more binding and vertex shader storage block).</summary>
		public static bool SupportsPreviousModels => GraphicsCapabilities.MaxShaderStorageBindings > PreviousModelBinding && GraphicsCapabilities.VertexShaderStorageBlocks >= 2;

		/// <summary>Built for this frame and not empty: the passes draw GPU-driven.</summary>
		public bool Active { get; private set; }

		public int InstanceCount { get; private set; }
		public int MaterialCount => materials.Count;

		/// <summary>CPU time of the last <see cref="Build" /> and its instance count (they survive <see cref="EndFrame" />).</summary>
		public double LastBuildMilliseconds { get; private set; }

		public int LastInstanceCount { get; private set; }
		public IReadOnlyList<OpaqueBucket> Buckets => activeBuckets;

		/// <summary>Sub-meshes the opaque pass draws one by one: their material's shader has no instanced variant.</summary>
		public IReadOnlyList<RendererPart> PerObjectParts => perObject;

		/// <summary>
		///     The sub-meshes among <see cref="PerObjectParts" /> whose shader draws a depth pass itself: they are not in the
		///     instance table (its depth draws would place their raw mesh), the geometry prepass and the shadow passes draw
		///     them one by one too (<see cref="MeshRenderer.RenderSubMeshPass" />).
		/// </summary>
		public IReadOnlyList<RendererPart> OwnPassParts => ownPassParts;

		/// <summary>
		///     The buckets before this index (in <see cref="Buckets" />) are drawn by the geometry prepass in one call
		///     (<see cref="DrawCameraPlainGeometry" />); it draws each bucket from here on by itself.
		/// </summary>
		public int PlainBucketCount { get; private set; }

		/// <summary>
		///     The buckets from this index on (in <see cref="Buckets" />) are those with <see cref="OpaqueBucket.HasOwnPasses" />:
		///     the shadow pass draws each by itself (<see cref="DrawShadowBucket" />), everything before in one call.
		/// </summary>
		public int FirstOwnPassBucket { get; private set; }

		#endregion

		#region PrivateFields

		private const int CommandSize = 5 * sizeof(uint);

		private readonly List<OpaqueBucket> bucketPool = new List<OpaqueBucket>();
		private readonly List<OpaqueBucket> activeBuckets = new List<OpaqueBucket>();
		private readonly List<OpaqueBucket> mapBuckets = new List<OpaqueBucket>();
		private readonly List<OpaqueBucket> ownPassBuckets = new List<OpaqueBucket>();
		private readonly List<RendererPart> ownPassParts = new List<RendererPart>();
		private readonly List<RendererPart> perObject = new List<RendererPart>();
		private readonly List<int> unbucketed = new List<int>();
		private readonly List<Material> materials = new List<Material>();
		private readonly Dictionary<Material, int> materialIndices = new Dictionary<Material, int>();
		private readonly CullView cameraView = new CullView();
		private readonly CullView shadowView = new CullView();
		private GpuInstance[] instances = new GpuInstance[256];
		private Matrix4[] previousModels = new Matrix4[256];

		// The frame's sub-meshes that may be in the tables, gathered on all cores (a list per run of renderers, then in
		// order in one array), with what writing them needs; cleared after the build (no renderer is kept alive).
		private Candidate[] candidates = new Candidate[256];
		private List<Candidate>[] runs = Array.Empty<List<Candidate>>();

		// Per renderer of the frame's list, gathered with its parts: its mesh (the drawn one after the gathering), whether
		// it is mirrored, its world, normal and last frame's matrices. Only those of renderers with parts are written.
		private Mesh[] rendererMeshes = new Mesh[256];
		private bool[] rendererMirrored = new bool[256];
		private Matrix4[] rendererModels = new Matrix4[256];
		private Matrix4[] rendererNormals = new Matrix4[256];
		private Matrix4[] rendererPrevious = new Matrix4[256];

		// Per instance: its part among the candidates and its bucket (-1 none).
		private int[] slotCandidates = new int[256];
		private int[] slotBuckets = new int[256];
		private GpuMaterial[] materialData = new GpuMaterial[64];
		private GpuBuffer instanceBuffer;
		private GpuBuffer materialBuffer;
		private GpuBuffer previousModelBuffer;
		private ObjectMotion motion;
		private ComputeShader cull;
		private bool cameraCulled;
		private Matrix4 culledViewProjection;
		private int culledLayerMask;
		private bool reported;

		// Instances before the first bucket the geometry prepass draws by itself (every instance when there is none).
		private int plainGeometryCount;

		// Instances before the first bucket whose shader draws a depth pass itself (every instance when there is none).
		private int plainShadowCount;

		#endregion

		#region PublicMethods

		/// <summary>
		///     Builds and uploads the instance and material tables from the frame's renderers, and every instance's world
		///     matrix of the previous frame from <paramref name="previousFrame" /> (null: as if nothing moved).
		/// </summary>
		public void Build(IReadOnlyList<MeshRenderer> renderers, ObjectMotion previousFrame = null)
		{
			long started = System.Diagnostics.Stopwatch.GetTimestamp();
			motion = previousFrame;
			try
			{
				BuildTables(renderers);
			}
			finally
			{
				motion = null;
				LastBuildMilliseconds = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
				LastInstanceCount = InstanceCount;
			}
		}

		private void BuildTables(IReadOnlyList<MeshRenderer> renderers)
		{
			EndFrame();
			build = ++builds;
			// Index 0: no material (the standard defaults); before the parts, as Facts numbers the materials as they come.
			materials.Add(null);
			FrameProfiler.Scope collect = FrameProfiler.Begin("collect, buckets");
			int candidateCount = Gather(renderers);
			// What follows reads the gathered array, in order, on this thread: the meshes' uploads (GeometryPool), the
			// materials' facts and the buckets.
			long stamp = Material.NewStamp();
			for (int c = 0; c < candidateCount; c++)
			{
				ref Candidate candidate = ref candidates[c];
				Material material = candidate.Material;
				// Transparent sub-meshes draw per object in the transparent pass (as MeshRenderer.IsSubMeshTransparent).
				if (material != null && material.IsTransparentIn(stamp))
				{
					continue;
				}

				int slot = candidate.Slot;
				Mesh mesh = rendererMeshes[slot];
				if (rendererMirrored[slot])
				{
					// The renderer's drawn mesh (MeshRenderer.DrawnMesh), made on this thread when first asked.
					mesh = mesh.Mirrored;
					rendererMeshes[slot] = mesh;
					rendererMirrored[slot] = false;
				}

				if (!GeometryPool.Prepare(mesh))
				{
					continue;
				}

				if (material != null)
				{
					Facts(material, stamp);
				}

				ShaderProgram program = material?.gpuProgram;
				// A renderer with shader values of its own (a property block) draws with them, one by one.
				ShaderProgram instanced = candidate.PropertyBlock ? null : material?.gpuInstanced;
				if (instanced == null)
				{
					var part = new RendererPart(candidate.Renderer, candidate.SubMesh);
					if (program != null && (program.RenderState.CustomGeometryPrepass || program.RenderState.CustomShadowCaster))
					{
						// Its shader draws a depth pass itself: the tables' depth draws would place its raw mesh, so
						// every pass draws it one by one.
						ownPassParts.Add(part);
						perObject.Add(part);
						continue;
					}

					// Depth passes still draw it from the tables; the opaque pass draws it per object.
					unbucketed.Add(c);
					if (program != null)
					{
						perObject.Add(part);
					}

					continue;
				}

				OpaqueBucket bucket = Bucket(instanced, material.gpuOnlyStandard ? null : material, candidate.ReceiveShadows, candidate.ReceiveGI);
				bucket.Members.Add(c);
				bucket.Layers |= candidate.LayerBit;
			}

			// The buckets with G-buffer maps go after the instances drawn one by one (in their order), and the buckets
			// whose shader draws a depth pass itself last.
			mapBuckets.Clear();
			ownPassBuckets.Clear();
			activeBuckets.RemoveAll(bucket =>
			{
				if (bucket.HasOwnPasses)
				{
					ownPassBuckets.Add(bucket);
					return true;
				}

				if (bucket.GeometryMaps == 0)
				{
					return false;
				}

				mapBuckets.Add(bucket);
				return true;
			});
			int plainBuckets = activeBuckets.Count;
			activeBuckets.AddRange(mapBuckets);
			int firstOwnPassBucket = activeBuckets.Count;
			activeBuckets.AddRange(ownPassBuckets);
			mapBuckets.Clear();
			ownPassBuckets.Clear();
			PlainBucketCount = plainBuckets;
			FirstOwnPassBucket = firstOwnPassBucket;

			int count = unbucketed.Count;
			foreach (OpaqueBucket bucket in activeBuckets)
			{
				count += bucket.Members.Count;
			}

			if (instances.Length < count)
			{
				Array.Resize(ref instances, Math.Max(count, instances.Length * 2));
				Array.Resize(ref previousModels, instances.Length);
				slotCandidates = new int[instances.Length];
				slotBuckets = new int[instances.Length];
			}

			collect.Dispose();
			FrameProfiler.Scope writing = FrameProfiler.Begin("instances written");
			// Every instance's place: the buckets in order, the parts without a bucket before the first bucket with maps.
			int index = 0;
			for (int b = 0; b < activeBuckets.Count; b++)
			{
				if (b == plainBuckets)
				{
					PlaceUnbucketed(ref index);
				}

				OpaqueBucket bucket = activeBuckets[b];
				bucket.Start = index;
				bucket.Count = bucket.Members.Count;
				foreach (int member in bucket.Members)
				{
					slotCandidates[index] = member;
					slotBuckets[index++] = b;
				}
			}

			if (plainBuckets == activeBuckets.Count)
			{
				PlaceUnbucketed(ref index);
			}

			plainGeometryCount = plainBuckets < activeBuckets.Count ? activeBuckets[plainBuckets].Start : index;
			plainShadowCount = firstOwnPassBucket < activeBuckets.Count ? activeBuckets[firstOwnPassBucket].Start : index;
			WriteInstances(index);
			// No renderer, material or mesh of the scene is kept past the build.
			Array.Clear(candidates, 0, candidateCount);
			Array.Clear(rendererMeshes, 0, renderers.Count);
			InstanceCount = index;
			Active = index > 0;
			cameraCulled = false;
			writing.Dispose();
			if (!Active)
			{
				return;
			}

			using (FrameProfiler.Begin("upload"))
			{
				Upload();
			}
			if (!reported)
			{
				reported = true;
				Console.WriteLine("[GpuScene] GPU-driven rendering: draw count " + (GraphicsCapabilities.IndirectParameters ? "from the GPU (indirect count)" : "fixed (fallback: culled draws have 0 instances)")
					+ ", instance index " + (GraphicsCapabilities.ShaderDrawParameters ? "gl_BaseInstance" : "per-instance attribute (fallback)")
					+ ", culling scan " + (GraphicsCapabilities.ComputeSubgroups ? "subgroups" : "shared memory (fallback)"));
			}
		}

		/// <summary>
		///     Culls a camera's view (its frustum and layers): per-bucket commands (opaque pass) and all instances (depth
		///     prepass). Again only when the view changed: the passes of one camera share the result, the next camera
		///     of a stack culls its own.
		/// </summary>
		public void EnsureCameraCulled(Matrix4 viewProjection, int layerMask)
		{
			if (!Active || cameraCulled && viewProjection == culledViewProjection && layerMask == culledLayerMask)
			{
				return;
			}

			cameraCulled = true;
			culledViewProjection = viewProjection;
			culledLayerMask = layerMask;
			cameraView.Segments.Clear();
			foreach (OpaqueBucket bucket in activeBuckets)
			{
				cameraView.Segments.Add(new CullSegment { InstanceStart = (uint)bucket.Start, InstanceCount = (uint)bucket.Count, CommandOffset = (uint)bucket.Start, RequiredFlags = 0 });
			}

			cameraView.Segments.Add(new CullSegment { InstanceStart = 0, InstanceCount = (uint)InstanceCount, CommandOffset = (uint)InstanceCount, RequiredFlags = 0 });
			int commandCount = InstanceCount * 2;
			if (plainGeometryCount < InstanceCount)
			{
				// The geometry prepass's call for the instances without G-buffer maps.
				cameraView.Segments.Add(new CullSegment { InstanceStart = 0, InstanceCount = (uint)plainGeometryCount, CommandOffset = (uint)commandCount, RequiredFlags = 0 });
				commandCount += plainGeometryCount;
			}

			Dispatch(cameraView, viewProjection, layerMask, commandCount);
		}

		/// <summary>Culls the shadow casters (on the layers of <paramref name="layerMask" />) against the light's view.</summary>
		public void CullShadows(Matrix4 lightViewProjection, int layerMask)
		{
			if (!Active)
			{
				return;
			}

			// Everything the engine's depth program draws in one call, then each bucket whose shader draws a depth pass
			// itself (the commands of a bucket sit at its instances' places, as the camera's).
			shadowView.Segments.Clear();
			shadowView.Segments.Add(new CullSegment { InstanceStart = 0, InstanceCount = (uint)plainShadowCount, CommandOffset = 0, RequiredFlags = CastsShadowsFlag });
			for (int i = FirstOwnPassBucket; i < activeBuckets.Count; i++)
			{
				OpaqueBucket bucket = activeBuckets[i];
				shadowView.Segments.Add(new CullSegment { InstanceStart = (uint)bucket.Start, InstanceCount = (uint)bucket.Count, CommandOffset = (uint)bucket.Start, RequiredFlags = CastsShadowsFlag });
			}

			Dispatch(shadowView, lightViewProjection, layerMask, InstanceCount);
		}

		/// <summary>Every visible instance with the bound program (depth prepass). Needs <see cref="EnsureCameraCulled" />.</summary>
		public void DrawCameraAll()
		{
			Draw(cameraView, activeBuckets.Count);
		}

		/// <summary>
		///     The visible instances of the buckets without G-buffer maps and of the parts drawn one by one, with the bound
		///     program (geometry prepass; the buckets with maps follow with <see cref="DrawCameraBucket" />).
		/// </summary>
		public void DrawCameraPlainGeometry()
		{
			Draw(cameraView, plainGeometryCount < InstanceCount ? activeBuckets.Count + 1 : activeBuckets.Count);
		}

		/// <summary>The visible instances of one opaque bucket with the bound program.</summary>
		public void DrawCameraBucket(int bucket)
		{
			Draw(cameraView, bucket);
		}

		/// <summary>
		///     The shadow casters inside the light's view with the bound program: every instance but those of the buckets
		///     whose shader draws a depth pass itself (<see cref="DrawShadowBucket" />). Needs <see cref="CullShadows" />.
		/// </summary>
		public void DrawShadowCasters()
		{
			Draw(shadowView, 0);
		}

		/// <summary>
		///     The shadow casters of one bucket from <see cref="FirstOwnPassBucket" /> on (its index in <see cref="Buckets" />)
		///     inside the light's view, with the bound program. Needs <see cref="CullShadows" />.
		/// </summary>
		public void DrawShadowBucket(int bucket)
		{
			if (bucket >= FirstOwnPassBucket)
			{
				Draw(shadowView, 1 + bucket - FirstOwnPassBucket);
			}
		}

		/// <summary>Drops every reference to renderers and materials (end of the frame, scene replaced).</summary>
		public void EndFrame()
		{
			foreach (OpaqueBucket bucket in activeBuckets)
			{
				bucket.Members.Clear();
				bucket.Program = null;
				bucket.Material = null;
			}

			activeBuckets.Clear();
			perObject.Clear();
			ownPassParts.Clear();
			unbucketed.Clear();
			materials.Clear();
			materialIndices.Clear();
			Active = false;
			InstanceCount = 0;
			PlainBucketCount = 0;
			FirstOwnPassBucket = 0;
		}

		public void Dispose()
		{
			EndFrame();
			DeleteBuffer(ref instanceBuffer);
			DeleteBuffer(ref materialBuffer);
			DeleteBuffer(ref previousModelBuffer);
			cameraView.Delete();
			shadowView.Delete();
			cull?.Delete();
			cull = null;
		}

		#endregion

		#region PrivateMethods

		private OpaqueBucket Bucket(ShaderProgram program, Material uniformSource, bool receiveShadows, bool receiveGI)
		{
			foreach (OpaqueBucket existing in activeBuckets)
			{
				if (existing.Program == program && existing.Material == uniformSource && existing.ReceiveShadows == receiveShadows && existing.ReceiveGI == receiveGI)
				{
					return existing;
				}
			}

			if (bucketPool.Count <= activeBuckets.Count)
			{
				bucketPool.Add(new OpaqueBucket());
			}

			OpaqueBucket bucket = bucketPool[activeBuckets.Count];
			bucket.Layers = 0;
			bucket.Program = program;
			bucket.Material = uniformSource;
			bucket.ReceiveShadows = receiveShadows;
			bucket.ReceiveGI = receiveGI;
			bucket.GeometryMaps = Passes.GeometryPrepass.MapsOf(uniformSource);
			// The instanced variant reads the same Properties block with the same keywords: its state is the material's.
			bucket.CustomGeometryPrepass = program.RenderState.CustomGeometryPrepass;
			bucket.CustomShadowCaster = program.RenderState.CustomShadowCaster;
			activeBuckets.Add(bucket);
			return bucket;
		}

		private void PlaceUnbucketed(ref int index)
		{
			foreach (int member in unbucketed)
			{
				slotCandidates[index] = member;
				slotBuckets[index++] = -1;
			}
		}

		// Renderers are gathered in runs of this many, a run on a core (on this thread alone below AllCoresFrom).
		private const int RunLength = 256;

		// From this many renderers (or instances) on the gathering and the writing run on all cores.
		private const int AllCoresFrom = 2048;

		// Gathers the renderers' sub-meshes with indices into the candidates, in the renderers' order, with every renderer's
		// mesh, matrices and last frame's matrix; on all cores, each renderer read by one of them (nothing but the run's own
		// list and the renderer's own places is written, and the motion's record of the renderer). Returns how many.
		private int Gather(IReadOnlyList<MeshRenderer> renderers)
		{
			int count = renderers.Count;
			if (rendererMeshes.Length < count)
			{
				int length = Math.Max(count, rendererMeshes.Length * 2);
				rendererMeshes = new Mesh[length];
				rendererMirrored = new bool[length];
				rendererModels = new Matrix4[length];
				rendererNormals = new Matrix4[length];
				rendererPrevious = new Matrix4[length];
			}

			int runCount = (count + RunLength - 1) / RunLength;
			if (runs.Length < runCount)
			{
				int had = runs.Length;
				Array.Resize(ref runs, runCount);
				for (int i = had; i < runCount; i++)
				{
					runs[i] = new List<Candidate>();
				}
			}

			if (count < AllCoresFrom)
			{
				for (int run = 0; run < runCount; run++)
				{
					GatherRun(renderers, run);
				}
			}
			else
			{
				System.Threading.Tasks.Parallel.For(0, runCount, run => GatherRun(renderers, run));
			}

			int total = 0;
			for (int run = 0; run < runCount; run++)
			{
				total += runs[run].Count;
			}

			if (candidates.Length < total)
			{
				candidates = new Candidate[Math.Max(total, candidates.Length * 2)];
			}

			int at = 0;
			for (int run = 0; run < runCount; run++)
			{
				List<Candidate> list = runs[run];
				list.CopyTo(candidates, at);
				at += list.Count;
				list.Clear();
			}

			return total;
		}

		private void GatherRun(IReadOnlyList<MeshRenderer> renderers, int run)
		{
			List<Candidate> list = runs[run];
			int end = Math.Min(renderers.Count, (run + 1) * RunLength);
			for (int slot = run * RunLength; slot < end; slot++)
			{
				MeshRenderer renderer = renderers[slot];
				Mesh mesh = renderer.Mesh;
				if (mesh == null)
				{
					continue;
				}

				int before = list.Count;
				Candidate candidate = new Candidate
				{
					Renderer = renderer,
					Slot = slot,
					LayerBit = 1u << (renderer.gameObject.layer & 31),
					CastShadows = renderer.CastShadows,
					PropertyBlock = renderer.HasPropertyBlock,
					ReceiveShadows = renderer.ReceiveShadows,
					ReceiveGI = renderer.ReceiveGI
				};
				for (int i = 0; i < mesh.SubMeshCount; i++)
				{
					if (mesh.SubMeshes[i].IndexCount > 0)
					{
						candidate.SubMesh = i;
						candidate.Material = renderer.GetMaterial(i);
						list.Add(candidate);
					}
				}

				if (list.Count == before)
				{
					continue;
				}

				// The mirrored copy (MeshRenderer.DrawnMesh) is made on the main thread when the mesh is prepared.
				rendererMeshes[slot] = mesh;
				rendererMirrored[slot] = renderer.IsMirrored;
				Matrix4 model = renderer.transform.LocalToWorld;
				rendererModels[slot] = model;
				rendererNormals[slot] = NormalMatrix(model);
				rendererPrevious[slot] = motion != null ? motion.GetPrevious(renderer, model) : model;
			}
		}

		// Every instance from its part's gathered facts, on all cores (each instance's own place is written).
		private void WriteInstances(int count)
		{
			if (count < AllCoresFrom)
			{
				WriteInstances(0, count);
			}
			else
			{
				System.Threading.Tasks.Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, count, 512), range => WriteInstances(range.Item1, range.Item2));
			}
		}

		private void WriteInstances(int from, int to)
		{
			for (int index = from; index < to; index++)
			{
				ref Candidate candidate = ref candidates[slotCandidates[index]];
				int slot = candidate.Slot;
				Mesh mesh = rendererMeshes[slot];
				SubMesh range = mesh.SubMeshes[candidate.SubMesh];
				Material material = candidate.Material;
				int bucket = slotBuckets[index];
				instances[index] = new GpuInstance
				{
					Model = rendererModels[slot],
					NormalMatrix = rendererNormals[slot],
					BoundsMin = new Vector4(mesh.BoundsMin, 0f),
					BoundsMax = new Vector4(mesh.BoundsMax, 0f),
					IndexCount = (uint)range.IndexCount,
					FirstIndex = (uint)(mesh.PoolFirstIndex + range.FirstIndex),
					BaseVertex = (uint)mesh.PoolBaseVertex,
					// As MeshRenderer.IsSubMeshShadowCaster: no material, or its state casts.
					Flags = candidate.CastShadows && (material == null || material.gpuCastsShadows) ? CastsShadowsFlag : 0u,
					Material = material == null ? 0u : (uint)material.gpuIndex,
					Bucket = bucket < 0 ? uint.MaxValue : (uint)bucket,
					LayerBit = candidate.LayerBit
				};
				previousModels[index] = rendererPrevious[slot];
			}
		}

		/// <summary>
		///     What GLSL computes as transpose(inverse(model)), uploaded as a matrix the shader reads directly (the engine's
		///     row-vector matrices reach GLSL transposed).
		/// </summary>
		private static Matrix4 NormalMatrix(Matrix4 model)
		{
			if (model.Row0.W != 0f || model.Row1.W != 0f || model.Row2.W != 0f || model.Row3.W != 1f)
			{
				return Math.Abs(model.Determinant) < 1e-30f ? Matrix4.Identity : Matrix4.Transpose(model.Inverted());
			}

			// An affine matrix (every transform's): the inverse of its 3 x 3 from the rows' cross products, the translation's
			// part from that; a fraction of a general 4 x 4 inverse, the same matrix.
			Vector3 r0 = model.Row0.Xyz;
			Vector3 r1 = model.Row1.Xyz;
			Vector3 r2 = model.Row2.Xyz;
			Vector3 c0 = Vector3.Cross(r1, r2);
			float determinant = Vector3.Dot(r0, c0);
			if (Math.Abs(determinant) < 1e-30f)
			{
				return Matrix4.Identity;
			}

			float scale = 1f / determinant;
			Vector3 b0 = c0 * scale;
			Vector3 b1 = Vector3.Cross(r2, r0) * scale;
			Vector3 b2 = Vector3.Cross(r0, r1) * scale;
			Vector3 t = model.Row3.Xyz;
			return new Matrix4(new Vector4(b0, -Vector3.Dot(t, b0)), new Vector4(b1, -Vector3.Dot(t, b1)), new Vector4(b2, -Vector3.Dot(t, b2)), new Vector4(0f, 0f, 0f, 1f));
		}

		// Builds of every GPU scene, counted: a material's facts belong to one (Material.gpuBuild).
		private static int builds;
		private int build;

		// The material's program, its instanced variant, whether it has only the standard values, whether it casts
		// shadows and its place in this build's material table: worked out at its first part in the build.
		private void Facts(Material material, long stamp)
		{
			if (material.gpuBuild == build)
			{
				return;
			}

			material.gpuBuild = build;
			ShaderProgram program = material.VariantIn(stamp).Program;
			material.gpuProgram = program;
			material.gpuInstanced = program?.GetInstancedVariant();
			material.gpuOnlyStandard = material.HasOnlyStandardUniforms();
			material.gpuCastsShadows = (program?.RenderState ?? ShaderRenderState.Default).CastShadows;
			material.gpuIndex = MaterialIndex(material);
		}

		private int MaterialIndex(Material material)
		{
			if (material == null)
			{
				return 0;
			}

			if (!materialIndices.TryGetValue(material, out int index))
			{
				index = materials.Count;
				materials.Add(material);
				materialIndices.Add(material, index);
			}

			return index;
		}

		private void Upload()
		{
			if (materialData.Length < materials.Count)
			{
				Array.Resize(ref materialData, Math.Max(materials.Count, materialData.Length * 2));
			}

			materialData[0] = new GpuMaterial { Color = Vector4.One };
			for (int i = 1; i < materials.Count; i++)
			{
				materials[i].GetStandardParameters(out Vector4 color, out Vector4 emissive, out float roughness);
				materialData[i] = new GpuMaterial { Color = color, Emissive = emissive, Parameters = new Vector4(roughness, 0f, 0f, 0f) };
			}

			if (instanceBuffer == null)
			{
				GraphicsDevice device = Gfx.Device;
				instanceBuffer = device.CreateBuffer(new BufferDescriptor(BufferUsage.Storage, 0, true, "GPU scene instances"));
				materialBuffer = device.CreateBuffer(new BufferDescriptor(BufferUsage.Storage, 0, true, "GPU scene materials"));
				previousModelBuffer = device.CreateBuffer(new BufferDescriptor(BufferUsage.Storage, 0, true, "GPU scene previous models"));
			}

			// New storage every frame: the last frame's draws still read the old one.
			instanceBuffer.SetData(instances, InstanceCount);
			materialBuffer.SetData(materialData, materials.Count);
			if (SupportsPreviousModels)
			{
				previousModelBuffer.SetData(previousModels, InstanceCount);
			}

			GeometryPool.EnsureInstanceIndices(InstanceCount);
		}

		private void BindTables()
		{
			CommandList commands = Gfx.Commands;
			commands.SetStorageBuffer(InstanceBinding, instanceBuffer);
			commands.SetStorageBuffer(MaterialBinding, materialBuffer);
			if (SupportsPreviousModels)
			{
				commands.SetStorageBuffer(PreviousModelBinding, previousModelBuffer);
			}
		}

		private void Dispatch(CullView view, Matrix4 viewProjection, int layerMask, int commandCount)
		{
			cull ??= new ComputeShader("Engine/InstanceCull.shader");
			view.Upload(commandCount);
			BindTables();
			CommandList commands = Gfx.Commands;
			commands.SetStorageBuffer(CommandBinding, view.CommandBuffer);
			commands.SetStorageBuffer(CountBinding, view.CountBuffer);
			commands.SetStorageBuffer(SegmentBinding, view.SegmentBuffer);
			cull.Use();
			cull.Program.SetVector4Array("frustumPlanes", FrustumPlanes(viewProjection));
			cull.Program.SetInt("compactCommands", GraphicsCapabilities.IndirectParameters ? 1 : 0);
			// A uint uniform: SetInt would leave it 0 (nothing visible).
			cull.Program.SetUint("layerMask", unchecked((uint)layerMask));
			// The commands and the counts it writes are read by the following indirect draws.
			cull.Dispatch(view.Segments.Count);
		}

		private void Draw(CullView view, int segment)
		{
			if (!Active || segment < 0 || segment >= view.Segments.Count)
			{
				return;
			}

			CullSegment range = view.Segments[segment];
			if (range.InstanceCount == 0)
			{
				return;
			}

			BindTables();
			GeometryPool.Bind();
			CommandList commands = Gfx.Commands;
			if (GraphicsCapabilities.IndirectParameters)
			{
				commands.DrawIndexedIndirectCount(view.CommandBuffer, (long)range.CommandOffset * CommandSize, view.CountBuffer, (long)segment * sizeof(uint), (int)range.InstanceCount, CommandSize);
			}
			else
			{
				commands.DrawIndexedIndirect(view.CommandBuffer, (long)range.CommandOffset * CommandSize, (int)range.InstanceCount, CommandSize);
			}

			DrawStatistics.DrawIndirect();
		}

		/// <summary>World-space planes (inside: dot(n, p) + d >= 0) of a row-vector view-projection matrix.</summary>
		private static Vector4[] FrustumPlanes(Matrix4 m)
		{
			Vector4 c0 = m.Column0;
			Vector4 c1 = m.Column1;
			Vector4 c2 = m.Column2;
			Vector4 c3 = m.Column3;
			var planes = new[] { c3 + c0, c3 - c0, c3 + c1, c3 - c1, c3 + c2, c3 - c2 };
			for (int i = 0; i < planes.Length; i++)
			{
				float length = planes[i].Xyz.Length;
				if (length > 0f)
				{
					planes[i] /= length;
				}
			}

			return planes;
		}

		private static void DeleteBuffer(ref GpuBuffer buffer)
		{
			buffer?.Dispose();
			buffer = null;
		}

		#endregion

		#region NestedTypes

		/// <summary>A row of the instance table: Engine/Instancing.glsl's LelInstance (the GI's own tables use it too, <see cref="GIDrawTable" />).</summary>
		[StructLayout(LayoutKind.Sequential)]
		internal struct GpuInstance
		{
			public Matrix4 Model;
			public Matrix4 NormalMatrix;
			public Vector4 BoundsMin;
			public Vector4 BoundsMax;
			public uint IndexCount;
			public uint FirstIndex;
			public uint BaseVertex;
			public uint Flags;
			public uint Material;
			public uint Bucket;
			public uint LayerBit;
			public uint Unused1;
		}

		// A sub-mesh with indices of a renderer of the frame's list, gathered on all cores with what deciding and writing
		// its instance needs, so that the steps in order read this array and not the renderers.
		private struct Candidate
		{
			public MeshRenderer Renderer;
			public Material Material;

			// The renderer's place in the frame's list (its matrices and mesh in the renderers' arrays).
			public int Slot;
			public int SubMesh;
			public uint LayerBit;
			public bool CastShadows;
			public bool PropertyBlock;
			public bool ReceiveShadows;
			public bool ReceiveGI;
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct GpuMaterial
		{
			public Vector4 Color;
			public Vector4 Emissive;
			public Vector4 Parameters;
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct CullSegment
		{
			public uint InstanceStart;
			public uint InstanceCount;
			public uint CommandOffset;
			public uint RequiredFlags;
		}

		/// <summary>Command, count and segment buffers of one culled view.</summary>
		private sealed class CullView
		{
			public readonly List<CullSegment> Segments = new List<CullSegment>();
			public GpuBuffer CommandBuffer;
			public GpuBuffer CountBuffer;
			public GpuBuffer SegmentBuffer;
			private int commandCapacity;
			private int countCapacity;

			public void Upload(int commandCount)
			{
				if (CommandBuffer == null)
				{
					// The culling writes the commands and the counts as storage blocks; the draws read them as their
					// arguments and their number.
					GraphicsDevice device = Gfx.Device;
					CommandBuffer = device.CreateBuffer(new BufferDescriptor(BufferUsage.Storage | BufferUsage.Indirect, 0, true, "GPU scene draw commands"));
					CountBuffer = device.CreateBuffer(new BufferDescriptor(BufferUsage.Storage | BufferUsage.Indirect, 0, true, "GPU scene draw counts"));
					SegmentBuffer = device.CreateBuffer(new BufferDescriptor(BufferUsage.Storage, 0, true, "GPU scene cull segments"));
				}

				if (commandCount > commandCapacity)
				{
					commandCapacity = Math.Max(commandCount, commandCapacity * 2);
					CommandBuffer.Allocate((long)commandCapacity * CommandSize);
				}

				if (Segments.Count > countCapacity)
				{
					countCapacity = Math.Max(Segments.Count, countCapacity * 2);
					CountBuffer.Allocate((long)countCapacity * sizeof(uint));
				}

				CullSegment[] data = Segments.ToArray();
				SegmentBuffer.SetData(data);
			}

			public void Delete()
			{
				DeleteBuffer(ref CommandBuffer);
				DeleteBuffer(ref CountBuffer);
				DeleteBuffer(ref SegmentBuffer);
				commandCapacity = 0;
				countCapacity = 0;
			}
		}

		#endregion
	}
}
