using System.Collections.Generic;
using LELEngine.Shaders;
using LELEngine.Graphics;
using LELEngine.Mathematics;

namespace LELEngine.Rendering.Passes
{
	/// <summary>
	///     Forward shading of the transparent sub-meshes (materials in a queue above <see cref="MaterialQueue.GeometryLast" />)
	///     over the opaque image and the sky: sorted by queue, then back to front by the distance from the camera to
	///     the object's bounds centre, drawn one by one with the shader's blend, depth and cull state and no depth
	///     writes unless the shader asks (ZWrite On). Double-sided materials (Cull Off) draw their back faces before
	///     their front faces, so a convex object composites its inside behind its outside. The fragments are not in
	///     the depth buffer, so the GI comes from the volume (Lighting.SetVolumeGIUniforms, Engine/VolumeLighting.glsl)
	///     rather than the screen-space resolve. These renderers never go through the GPU-driven tables; their shadows
	///     are drawn by <see cref="TransparentShadows" />.
	///     Only what the camera's frustum sees becomes an entry (<see cref="RenderContext.Culling" />): mesh renderers by
	///     their mesh's bounds, a static batch's parts by their own, trails by their points and widths (before their
	///     triangles are built), custom renderers by the bounds they give, particle systems and volumetric objects by theirs.
	///     Trails (<see cref="TrailRenderer" />, found among the frame's behaviours on the camera's layers) are built for
	///     this camera into one stream of world space triangles (<see cref="DynamicGeometry" />), uploaded once, and sort
	///     like meshes: each material of a trail is an entry at the centre of the trail's bounds (opaque materials too,
	///     before the transparent queues). Custom renderers (<see cref="ICustomRenderer" />) are one entry each: the mesh they
	///     build with their own shader values; a dynamic mesh (<see cref="Mesh.Dynamic" />) goes into the trails' stream as
	///     far as it is written this frame (<see cref="Mesh.DrawnIndexCount" />), any other into the shared buffers
	///     (<see cref="GeometryPool" />). Mesh renderers with a property block get its values after their material's.
	///     A static batch (<see cref="StaticBatch" />) is an entry per part, sorted where the part's own renderer would be;
	///     the parts that follow each other in the order draw with one call (<see cref="GeometryPool.DrawRanges" />).
	///     Materials whose variant declares GrabPass read the scene drawn before them (<see cref="SceneGrab" />, Unity's
	///     GrabPass, e.g. refraction): the copy they read is taken after the last earlier draw that touched the part of the
	///     screen they read, and one copy serves a run of such objects whose parts nothing drawn in between overlaps.
	///     Materials whose variant declares SceneDepth (soft particles) read the depth copy of the opaque scene that the
	///     particle effects read too (<see cref="SceneDepthTexture" />), taken once: after the opaque surfaces this pass
	///     draws first (queues up to GeometryLast + 1 without blending, depth written: alpha clip, vertex functions) and
	///     before every other draw.
	///     Materials whose variant declares LowResolution (and blends in a way the layer holds:
	///     <see cref="ShaderRenderState.DrawsLowResolution" />) draw with the particle outputs that have LowResolution into
	///     the half-resolution layer (<see cref="LowResolutionTransparency" />), all of them in their sorted order, and the
	///     layer is laid over the scene where the last of them sorts.
	/// </summary>
	public sealed class TransparentPass : RenderPass
	{
		#region PublicFields

		public override string Name => "Transparent";

		public override RenderPassScope Scope => RenderPassScope.EveryCamera;

		/// <summary>Transparent objects drawn last frame (stats).</summary>
		public int DrawnCount { get; private set; }

		/// <summary>The scene copies GrabPass materials read (stats: copies and pixels of the last frame).</summary>
		public SceneGrab Grab { get; } = new SceneGrab();

		#endregion

		#region PrivateFields

		// Rectangles one copy may take before it is cheaper to start another; draws remembered since a copy before they
		// merge into their bounding rectangle (cheap planning with many transparent objects, never a missed copy).
		private const int MaxCopyRects = 16;
		private const int MaxDrawnRects = 32;

		private struct Entry
		{
			public MeshRenderer Renderer;
			public int SubMesh;
			public VFX.VfxDrawEntry Vfx;

			/// <summary>A trail's material slot (<see cref="SubMesh" /> is the slot): its triangles are in the trail stream.</summary>
			public TrailRenderer Trail;

			/// <summary>A custom renderer (<see cref="ICustomRenderer" />): its <see cref="Mesh" /> with its <see cref="Block" />.</summary>
			public Behaviour Custom;

			/// <summary>A volumetric object (<see cref="Volumetrics.VolumetricRuntime.Draw" />).</summary>
			public Volumetrics.VolumetricObjectBase Volume;

			public Mesh Mesh;
			public MaterialPropertyBlock Block;

			/// <summary>A renderer's overlay (<see cref="MeshRenderer.AddOverlay" />): drawn with <see cref="Block" />, not the renderer's own values.</summary>
			public bool Overlay;

			/// <summary>The material drawn (mesh, trail and custom entries).</summary>
			public Material Material;
			public int Queue;
			public float DistanceSquared;
			public ulong Order;

			/// <summary>The entry's place in the collection order: the last tie-break of <see cref="SortEntries" />.</summary>
			public int Index;

			/// <summary>The renderer's local-to-world matrix (mesh and custom entries).</summary>
			public Matrix4 World;

			/// <summary>
			///     Trail entries: world bounds and the range of the stream's indices; custom entries: local bounds, and the range
			///     of the stream's indices for a dynamic mesh (<see cref="Streamed" />).
			/// </summary>
			public Vector3 BoundsMin;
			public Vector3 BoundsMax;
			public int FirstIndex;
			public int IndexCount;

			/// <summary>A custom renderer's dynamic mesh (<see cref="Mesh.Dynamic" />): its triangles are in the stream.</summary>
			public bool Streamed;

			/// <summary>The material's variant declares GrabPass: it reads the scene drawn before it.</summary>
			public bool Grab;

			/// <summary>Index of the scene copy taken right before this entry draws, or -1.</summary>
			public int GrabCopy;

			/// <summary>Grab entries: the pixels their lookups read (kept inside by the shader).</summary>
			public PixelRect Readable;

			/// <summary>
			///     A part of a static batch (<see cref="Renderer" /> is the batch's own renderer, <see cref="SubMesh" /> the slot of
			///     the part's material in the batch's mesh): the batch, the part, and the part's triangles in the mesh's indices.
			/// </summary>
			public StaticBatch Batch;

			public int Part;
			public int RangeFirst;
			public int RangeCount;
		}

		// One scene copy: rectangles Start .. Start + Count - 1 of copyRects.
		private struct GrabCopy
		{
			public int Start;
			public int Count;
		}

		private readonly List<Entry> entries = new List<Entry>();
		private readonly List<VFX.VfxDrawEntry> vfxEntries = new List<VFX.VfxDrawEntry>();
		private readonly List<Volumetrics.VolumetricObjectBase> volumes = new List<Volumetrics.VolumetricObjectBase>();
		private Renderer owner;
		private readonly List<GrabCopy> grabCopies = new List<GrabCopy>();
		private readonly List<PixelRect> copyRects = new List<PixelRect>();
		private readonly List<PixelRect> drawnSinceCopy = new List<PixelRect>();

		// This camera's trails and custom renderers' dynamic meshes: built into one stream, uploaded once.
		private readonly LineGeometryBuilder streamBuilder = new LineGeometryBuilder();
		private readonly DynamicGeometry streamGeometry = new DynamicGeometry();

		// The layer of the particle outputs drawn at half resolution.
		private readonly LowResolutionTransparency lowResolution = new LowResolutionTransparency();
		internal LowResolutionTransparency LowResolution => lowResolution;

		// The (first index, index count) pairs of the batch parts drawn with one call.
		private int[] runRanges = new int[128];

		// Material draws of this frame: the program in use, and the lighting flags its camera and lighting uniforms were set
		// for (sent again after another program, particles, a volume or the layer, or a material that overrides them).
		private ShaderProgram activeProgram;
		private bool receiveShadows;
		private bool receiveGI;
		private bool resend;

		#endregion

		#region PublicMethods

		public override void Initialize(Renderer renderer)
		{
			owner = renderer;
		}

		public override void Execute(RenderContext context)
		{
			IReadOnlyList<MeshRenderer> renderers = context.TransparentRenderers;
			DrawnCount = 0;
			Grab.BeginFrame();
			bool grabs = Collect(renderers, context);
			streamBuilder.Clear();
			grabs |= CollectTrails(context);
			grabs |= CollectCustomRenderers(context);
			streamGeometry.Upload(streamBuilder.Vertices, streamBuilder.VertexCount, streamBuilder.Indices, streamBuilder.IndexCount);
			vfxEntries.Clear();
			VFX.VfxRuntime.CollectTransparent(context, vfxEntries);
			Volumetrics.VolumetricRuntime.Collect(context, volumes);
			if (entries.Count == 0 && vfxEntries.Count == 0 && volumes.Count == 0)
			{
				return;
			}

			// Materials reading the opaque scene's depth (soft particles) share the depth copy the particle effects take.
			bool readsDepth = volumes.Count > 0;
			foreach (Entry entry in entries)
			{
				readsDepth |= entry.Material.RenderState.SceneDepth;
			}

			// Particle outputs sort among the meshes by queue and distance (their bounds centre); a refracting one reads
			// the scene drawn before it, as a material with GrabPass does.
			foreach (VFX.VfxDrawEntry vfx in vfxEntries)
			{
				entries.Add(new Entry { Vfx = vfx, Queue = vfx.Queue, DistanceSquared = vfx.DistanceSquared, Order = (ulong)(vfx.System * 64 + vfx.Output), Grab = vfx.Refraction, GrabCopy = -1 });
				grabs |= vfx.Refraction;
			}

			// Volumetric objects too, at the centre of their shape (they end at the opaque scene's depth themselves).
			foreach (Volumetrics.VolumetricObjectBase volume in volumes)
			{
				Matrix4 world = volume.transform.LocalToWorld;
				float distanceSquared = (Vector3.TransformPosition(Vector3.Zero, world) - context.CameraPosition).LengthSquared;
				Vector3 half = volume.Data.Size * 0.5f;
				entries.Add(new Entry { Volume = volume, Queue = volume.RenderQueue, DistanceSquared = distanceSquared, Order = volume.Id * 64, World = world, BoundsMin = -half, BoundsMax = half, GrabCopy = -1 });
			}

			SortEntries();
			if (grabs)
			{
				PlanGrabs(context);
			}

			// The view block of the particle draws and the back-to-front sorts of their sorted outputs, in one batch.
			if (vfxEntries.Count > 0)
			{
				context.Renderer.Profiler.Split("Transparent.VfxSort");
				VFX.VfxRuntime.PrepareDraws(context, vfxEntries);
				context.Renderer.Profiler.Split("Transparent.Draw");
			}

			CommandList commands = Gfx.Commands;
			context.SceneTarget.Begin();

			// Particle outputs and materials drawn at half resolution (LowResolution) are drawn together into their layer,
			// which is laid over the scene where the last of them sorts (LowResolutionTransparency); the layer needs the
			// scene's depth.
			int lastLowResolution = -1;
			for (int i = 0; i < entries.Count; i++)
			{
				if (DrawsLowResolution(entries[i]))
				{
					lastLowResolution = i;
				}
			}

			// The scene depth with the opaques for soft particles (and the next simulation's depth collisions), taken
			// once the opaque surfaces this pass draws itself are in it (DrawsLikeOpaque): right before the first other entry.
			bool needsDepth = (vfxEntries.Count > 0 && VFX.VfxRuntime.NeedsDepth) || readsDepth || lastLowResolution >= 0;
			VFX.VfxDepthCapture depth = null;

			activeProgram = null;
			receiveShadows = false;
			receiveGI = false;
			resend = true;
			bool afterParticles = false;
			bool afterMesh = false;
			for (int index = 0; index < entries.Count; index++)
			{
				Entry entry = entries[index];
				if (needsDepth && depth == null && !DrawsLikeOpaque(entry))
				{
					depth = VFX.VfxRuntime.CaptureDepth(context);
					context.SceneTarget.Begin();
				}

				// Into the layer (a material's objects draw at full resolution when there is no layer: no depth copy).
				if (DrawsLowResolution(entry) && (entry.Vfx != null || LayerReady(depth)))
				{
					if (index == lastLowResolution)
					{
						DrawLowResolution(context, depth);
						activeProgram = null;
						resend = true;
						afterMesh = true;
						afterParticles = false;
					}

					continue;
				}

				if (entry.Volume != null)
				{
					// Its march, temporal filter and composite set their own state and leave the scene target bound.
					context.Renderer.Profiler.Split("Transparent.Volumetrics");
					Volumetrics.VolumetricRuntime.Draw(context, entry.Volume, depth);
					context.Renderer.Profiler.Split("Transparent.Draw");
					activeProgram = null;
					resend = true;
					afterMesh = true;
					afterParticles = false;
					DrawnCount++;
					continue;
				}

				if (entry.Vfx != null)
				{
					if (entry.GrabCopy >= 0)
					{
						// The scene as drawn so far, for this refracting output and the later entries that share the copy
						// (it leaves its own program and state behind, as a mesh's draw does).
						GrabCopy copy = grabCopies[entry.GrabCopy];
						Grab.Copy(context, copyRects, copy.Start, copy.Count);
						afterMesh = true;
					}

					// Consecutive particle draws skip the state they share; a mesh drawn in between resets that.
					if (afterMesh)
					{
						VFX.VfxRuntime.InvalidateDrawState();
						afterMesh = false;
					}

					entry.Vfx.Instance.Draw(context, entry.Vfx.System, entry.Vfx.Output, false, depth, entry.Grab ? Grab : null, entry.Readable);
					afterParticles = true;
					activeProgram = null;
					resend = true;
					DrawnCount++;
					continue;
				}

				if (afterParticles)
				{
					commands.State.SetDepth(true, false, CompareFunction.LessEqual);
					afterParticles = false;
				}

				afterMesh = true;
				index = DrawMaterialEntry(index, context, depth, false);
			}

			entries.Clear();
			vfxEntries.Clear();
			volumes.Clear();
			commands.State.Blend = false;
			commands.State.SetDepth(true, true, CompareFunction.Less);
			commands.State.Culling = FaceCulling.Back;
		}

		public override void ReleaseSceneReferences()
		{
			entries.Clear();
			vfxEntries.Clear();
			volumes.Clear();
			// The new scene may grab nothing: its copy texture is made again on its first grab.
			Grab.Release();
			lowResolution.Delete();
			if (owner != null)
			{
				Volumetrics.VolumetricRuntime.ReleaseRenderer(owner);
			}
		}

		public override void Dispose()
		{
			Grab.Delete();
			lowResolution.Delete();
			streamGeometry.Delete();
			if (owner != null)
			{
				Volumetrics.VolumetricRuntime.ReleaseRenderer(owner);
			}
		}

		#endregion

		#region PrivateMethods

		// Every particle output and material entry drawn at half resolution, in their sorted order, into their layer, then
		// the layer over the scene; the scene target is bound again afterwards.
		private void DrawLowResolution(RenderContext context, VFX.VfxDepthCapture depth)
		{
			if (!LayerReady(depth))
			{
				return;
			}

			context.Renderer.Profiler.Split("Transparent.LowResolution");
			lowResolution.Begin(context, depth.Depth);
			VFX.VfxRuntime.InvalidateDrawState();
			activeProgram = null;
			resend = true;
			bool afterMesh = false;
			for (int index = 0; index < entries.Count; index++)
			{
				Entry entry = entries[index];
				if (!DrawsLowResolution(entry))
				{
					continue;
				}

				if (entry.Vfx != null)
				{
					if (afterMesh)
					{
						VFX.VfxRuntime.InvalidateDrawState();
						afterMesh = false;
					}

					entry.Vfx.Instance.Draw(context, entry.Vfx.System, entry.Vfx.Output, false, depth);
					activeProgram = null;
					resend = true;
					DrawnCount++;
					continue;
				}

				afterMesh = true;
				index = DrawMaterialEntry(index, context, depth, true);
			}

			context.Renderer.Profiler.Split("Transparent.LowResolutionComposite");
			lowResolution.End(context, depth.Depth);
			VFX.VfxRuntime.InvalidateDrawState();
			context.Renderer.Profiler.Split("Transparent.Draw");
		}

		// The half-resolution layer can be drawn: it is made from the opaque scene's depth copy.
		private static bool LayerReady(VFX.VfxDepthCapture depth)
		{
			return depth != null && depth.Valid && depth.Depth != null;
		}

		// An entry that draws into the half-resolution layer: a particle output with LowResolution, or a mesh, trail, custom
		// renderer or batch part in a transparent queue whose material's state is LowResolution On and can be held there.
		private static bool DrawsLowResolution(Entry entry)
		{
			if (entry.Vfx != null)
			{
				return entry.Vfx.LowResolution;
			}

			return entry.Volume == null && entry.Material != null && MaterialQueue.IsTransparent(entry.Queue) && entry.Material.RenderState.DrawsLowResolution;
		}

		/// <summary>
		///     Draws a material's entry (a mesh's sub-mesh, a trail's slot, a custom renderer, or a run of a static batch's
		///     parts) with its program, uniforms and state, at full resolution or into the half-resolution layer; returns the
		///     last entry it drew (a batch run covers the parts that follow).
		/// </summary>
		private int DrawMaterialEntry(int index, RenderContext context, VFX.VfxDepthCapture depth, bool lowResolutionLayer)
		{
			Entry entry = entries[index];
			MeshRenderer renderer = entry.Renderer;
			TrailRenderer trail = entry.Trail;
			Behaviour custom = entry.Custom;
			Material material = entry.Material;
			// The shader's ray query variant while what it lights per fragment traces rays (its shadows, voxel cones).
			ShaderProgram program = Lighting.RayQueryProgram(material.Program, true);
			bool entryShadows = trail != null ? trail.receiveShadows : custom == null && renderer.ReceiveShadows;
			bool entryGI = trail != null ? trail.receiveGI : custom == null && renderer.ReceiveGI;
			bool copied = false;
			if (entry.GrabCopy >= 0)
			{
				// The scene as drawn so far, for this entry and the later ones that share the copy.
				GrabCopy copy = grabCopies[entry.GrabCopy];
				Grab.Copy(context, copyRects, copy.Start, copy.Count);
				copied = true;
			}

			if (program != activeProgram)
			{
				program.Use();
				activeProgram = program;
				resend = true;
			}
			else if (copied)
			{
				// The copy bound its own program; this one keeps its uniforms.
				program.Use();
			}

			// Camera and lighting uniforms once per program and flag combination, as the opaque pass does.
			if (resend || entryShadows != receiveShadows || entryGI != receiveGI)
			{
				context.Camera.SetUniforms(program);
				Lighting.SetUniforms(program, entryShadows, false);
				Lighting.SetVolumeGIUniforms(program, entryGI);
				receiveShadows = entryShadows;
				receiveGI = entryGI;
				resend = false;
			}

			if (trail != null)
			{
				// Trail vertices are in world space.
				program.SetMatrix4("modelMatrix", Matrix4.Identity);
			}
			else if (custom != null)
			{
				custom.transform.SetModelMatrix(program);
			}
			else
			{
				renderer.transform.SetModelMatrix(program);
			}

			// The renderer's own values (property block) go on top of the material's.
			material.SetUniforms(program, custom != null || entry.Overlay ? entry.Block : renderer?.PropertyBlock);
			if (material.OverridesSharedUniforms())
			{
				resend = true;
			}

			if (entry.Grab)
			{
				Grab.SetUniforms(program, context, entry.Readable);
			}

			ShaderRenderState state = material.RenderState;
			if (state.SceneDepth)
			{
				// In the layer a pixel stands for two of the scene's on each axis.
				SceneDepthTexture.SetUniforms(program, context, depth, lowResolutionLayer ? 2f : 1f);
			}

			if (lowResolutionLayer)
			{
				state.ApplyLowResolution();
			}
			else
			{
				state.ApplyTransparent();
			}

			if (entry.Batch != null)
			{
				// A static batch's part, and the parts of the batch that follow it in the order: one run, drawn together.
				index = DrawBatchRun(index, state);
				DrawnCount++;
				return index;
			}

			if (state.Cull == CullMode.Off)
			{
				// Back faces first, then front faces: the inside of a convex object ends up behind its outside.
				Gfx.Commands.State.Culling = FaceCulling.Front;
				DrawGeometry(entry);
				Gfx.Commands.State.Culling = FaceCulling.Back;
			}

			DrawGeometry(entry);
			DrawnCount++;
			return index;
		}

		// An opaque surface this pass draws: no blending and depth written, in the queues up to GeometryLast + 1, where the
		// engine puts what the depth prepass cannot draw (alpha clip, vertex functions that move the surface, grab variants of
		// opaque materials). They sort first and belong in the opaque scene's depth copy: soft particles fade against them as
		// against the prepass's surfaces (a sun drawn with its vertex function and the corona plates crossing it).
		private static bool DrawsLikeOpaque(Entry entry)
		{
			if (entry.Vfx != null || entry.Volume != null || entry.Queue > MaterialQueue.GeometryLast + 1)
			{
				return false;
			}

			ShaderRenderState state = entry.Material.RenderState;
			return !state.BlendEnabled && state.ZWrite && !state.SceneDepth;
		}

		// Drawable renderers in the camera's view with their sort keys: queue first, then far to near (the centre of the
		// mesh bounds in the world, like Unity's default transparent sorting). True when one of them grabs the scene.
		private bool Collect(IReadOnlyList<MeshRenderer> renderers, RenderContext context)
		{
			entries.Clear();
			if (renderers == null)
			{
				return false;
			}

			bool grabs = false;
			Vector3 cameraPosition = context.CameraPosition;
			ViewCulling culling = context.Culling;
			foreach (MeshRenderer renderer in renderers)
			{
				Mesh mesh = renderer.Mesh;
				if (mesh == null)
				{
					continue;
				}

				// Outside the camera's view: no entry, so nothing of it is sorted, bound or drawn (a static batch: its
				// whole mesh; its parts are asked one by one below).
				Matrix4 world = renderer.transform.LocalToWorld;
				if (!culling.IsVisible(renderer, world))
				{
					continue;
				}

				StaticBatch batch = renderer.ownBatch;
				if (batch != null && !batch.IsDestroyed && batch.HasPartData)
				{
					// A static batch sorts part by part, each where its own renderer would: the picture is the unbatched one.
					CollectBatchParts(renderer, batch, mesh, world, cameraPosition, culling);
					continue;
				}

				Vector3 center = Vector3.TransformPosition((mesh.BoundsMin + mesh.BoundsMax) * 0.5f, world);
				float distanceSquared = (center - cameraPosition).LengthSquared;
				for (int i = 0; i < mesh.SubMeshCount; i++)
				{
					// Each transparent sub-mesh sorts on its own (same distance: the queue, then the slot, order them).
					Material material = renderer.GetMaterial(i);
					if (material?.Program == null || !material.IsTransparent || !material.Program.IsLinked || mesh.SubMeshes[i].IndexCount == 0)
					{
						continue;
					}

					bool grab = material.RenderState.GrabPass;
					grabs |= grab;
					entries.Add(new Entry { Renderer = renderer, SubMesh = i, Material = material, Queue = material.renderQueue, DistanceSquared = distanceSquared, Order = renderer.Id * 64 + (ulong)i, World = world, Grab = grab, GrabCopy = -1 });
				}

				grabs |= CollectOverlays(renderer, mesh, world, distanceSquared);
			}

			return grabs;
		}

		// A renderer's overlays (MeshRenderer.AddOverlay): each over every sub-mesh whose own material is opaque, with the
		// overlay's own values, sorted where the renderer is (after its own parts among equals). True when one grabs.
		private bool CollectOverlays(MeshRenderer renderer, Mesh mesh, Matrix4 world, float distanceSquared)
		{
			bool grabs = false;
			for (int k = 0; k < renderer.OverlayCount; k++)
			{
				Material overlay = renderer.GetOverlay(k);
				if (overlay?.Program == null || !overlay.Program.IsLinked)
				{
					continue;
				}

				MaterialPropertyBlock block = renderer.OverlayBlock(k);
				bool grab = overlay.RenderState.GrabPass;
				for (int i = 0; i < mesh.SubMeshCount; i++)
				{
					Material own = renderer.GetMaterial(i);
					if ((own != null && own.IsTransparent) || mesh.SubMeshes[i].IndexCount == 0)
					{
						continue;
					}

					grabs |= grab;
					// Overlay-major, as collected; past the 32 slots the collection order (SortEntries) still settles ties.
					ulong slot = (ulong)System.Math.Min(31, k * mesh.SubMeshCount + i);
					entries.Add(new Entry { Renderer = renderer, SubMesh = i, Material = overlay, Block = block, Overlay = true, Queue = overlay.renderQueue, DistanceSquared = distanceSquared, Order = renderer.Id * 64 + 32 + slot, World = world, Grab = grab, GrabCopy = -1 });
				}
			}

			return grabs;
		}

		/// <summary>
		///     The visible parts of a static batch as entries of their own: each at the centre of its own mesh's bounds (kept by
		///     the batch in its object's space) and with its own renderer's place among equals, as it sorted before it was
		///     batched; its triangles are a range of the batch's mesh. Parts outside the camera's view get no entry (the
		///     batch's mesh is a cluster of neighbours, the camera often sees a few of them).
		/// </summary>
		private void CollectBatchParts(MeshRenderer renderer, StaticBatch batch, Mesh mesh, Matrix4 world, Vector3 cameraPosition, ViewCulling culling)
		{
			int parts = batch.PartCount;
			bool bounded = batch.HasPartBounds;
			for (int part = 0; part < parts; part++)
			{
				if (!batch.IsPartVisible(part))
				{
					continue;
				}

				if (bounded)
				{
					Vector3 centre = batch.PartCentre(part);
					Vector3 extent = batch.PartExtent(part);
					if (!culling.IsVisible(world, centre - extent, centre + extent))
					{
						continue;
					}
				}

				float distanceSquared = (Vector3.TransformPosition(batch.PartCentre(part), world) - cameraPosition).LengthSquared;
				MeshRenderer own = batch.Part(part);
				ulong order = (own != null ? own.Id : renderer.Id) * 64;
				batch.GetPartRanges(part, out int first, out int end);
				for (int range = first; range < end; range++)
				{
					int subMesh = batch.RangeSubMesh(range, mesh);
					Material material = subMesh >= 0 ? renderer.GetMaterial(subMesh) : null;
					int count = batch.RangeCount(range);
					if (count == 0 || material?.Program == null || !material.IsTransparent || !material.Program.IsLinked)
					{
						continue;
					}

					entries.Add(new Entry
					{
						Renderer = renderer, SubMesh = subMesh, Material = material, Queue = material.renderQueue, DistanceSquared = distanceSquared,
						Order = order + (ulong)(range - first), World = world, GrabCopy = -1, Batch = batch, Part = part, RangeFirst = batch.RangeFirst(range), RangeCount = count
					});
				}
			}
		}

		/// <summary>
		///     Draws the run of static batch parts that starts at <paramref name="start" />: the entries after it that are
		///     parts of the same batch with the same material (nothing else sorted between them), with the state the first set.
		///     Returns the run's last entry. One call for the run where the picture cannot tell: with a cull mode, or two-sided
		///     when the order of the draws does not matter. Two-sided and order dependent (alpha blending), an object's back
		///     faces go before its front faces, so the parts draw one by one; but a flat part (a sheet: all its triangles face
		///     one way) has only one of the two, and flat parts that follow each other go in one call.
		/// </summary>
		private int DrawBatchRun(int start, ShaderRenderState state)
		{
			Entry first = entries[start];
			int end = start + 1;
			while (end < entries.Count && ReferenceEquals(entries[end].Batch, first.Batch) && ReferenceEquals(entries[end].Renderer, first.Renderer) && entries[end].SubMesh == first.SubMesh)
			{
				end++;
			}

			Mesh mesh = first.Renderer.Mesh;
			if (runRanges.Length < (end - start) * 2)
			{
				runRanges = new int[System.Math.Max((end - start) * 2, runRanges.Length * 2)];
			}

			bool twoSided = state.Cull == CullMode.Off;
			if (!twoSided || state.OrderIndependent)
			{
				for (int i = start; i < end; i++)
				{
					runRanges[(i - start) * 2] = entries[i].RangeFirst;
					runRanges[(i - start) * 2 + 1] = entries[i].RangeCount;
				}

				GeometryPool.DrawRanges(mesh, runRanges, end - start);
				return end - 1;
			}

			int at = start;
			while (at < end)
			{
				int count = 0;
				while (at < end && first.Batch.IsPartFlat(entries[at].Part))
				{
					runRanges[count * 2] = entries[at].RangeFirst;
					runRanges[count * 2 + 1] = entries[at].RangeCount;
					count++;
					at++;
				}

				if (count > 0)
				{
					Gfx.Commands.State.Culling = FaceCulling.None;
					GeometryPool.DrawRanges(mesh, runRanges, count);
				}

				if (at < end)
				{
					// Back faces first, then front faces: the inside of a convex object ends up behind its outside.
					runRanges[0] = entries[at].RangeFirst;
					runRanges[1] = entries[at].RangeCount;
					Gfx.Commands.State.Culling = FaceCulling.Front;
					GeometryPool.DrawRanges(mesh, runRanges, 1);
					Gfx.Commands.State.Culling = FaceCulling.Back;
					GeometryPool.DrawRanges(mesh, runRanges, 1);
					at++;
				}
			}

			return end - 1;
		}

		// The trails among the frame's behaviours on the camera's layers: each built for this camera into the stream, one
		// entry per drawable material at the centre of its bounds. True when one of them grabs.
		private bool CollectTrails(RenderContext context)
		{
			IReadOnlyList<Behaviour> behaviours = context.Behaviours;
			if (behaviours == null)
			{
				return false;
			}

			bool grabs = false;
			// A perspective projection puts -z into w; an orthographic one keeps w = 1 (row vectors: column 3).
			bool orthographic = System.MathF.Abs(context.Projection.M34) < 1e-6f;
			foreach (TrailRenderer trail in BehaviourIndex.Of(behaviours).Trails)
			{
				if (!trail.isActiveAndEnabled || (context.CullingMask & (1 << (trail.gameObject.layer & 31))) == 0 || context.Hides(trail.gameObject) || !HasDrawableMaterial(trail))
				{
					continue;
				}

				// A trail outside the camera's view is not built at all.
				if (!trail.BuildGeometry(streamBuilder, context.Culling, context.CameraPosition, context.CameraForward, orthographic, out int firstIndex, out int indexCount, out Vector3 min, out Vector3 max))
				{
					continue;
				}

				float distanceSquared = ((min + max) * 0.5f - context.CameraPosition).LengthSquared;
				for (int i = 0; i < trail.Materials.Count; i++)
				{
					Material material = trail.Materials[i];
					if (!IsDrawable(material))
					{
						continue;
					}

					bool grab = material.RenderState.GrabPass;
					grabs |= grab;
					entries.Add(new Entry { Trail = trail, SubMesh = i, Material = material, Queue = material.renderQueue, DistanceSquared = distanceSquared, Order = trail.Id * 64 + (ulong)i, BoundsMin = min, BoundsMax = max, FirstIndex = firstIndex, IndexCount = indexCount, Grab = grab, GrabCopy = -1 });
				}
			}

			return grabs;
		}

		// The custom renderers among the frame's behaviours on the camera's layers that draw something: one entry each, at
		// the centre of its bounds. True when one of them grabs.
		private bool CollectCustomRenderers(RenderContext context)
		{
			IReadOnlyList<Behaviour> behaviours = context.Behaviours;
			if (behaviours == null)
			{
				return false;
			}

			bool grabs = false;
			foreach (Behaviour behaviour in BehaviourIndex.Of(behaviours).CustomRenderers)
			{
				if (behaviour is not ICustomRenderer custom || !behaviour.isActiveAndEnabled || (context.CullingMask & (1 << (behaviour.gameObject.layer & 31))) == 0 || context.Hides(behaviour.gameObject))
				{
					continue;
				}

				Material material = custom.Material;
				if (!IsDrawable(material) || !custom.PrepareDraw(out Mesh mesh, out MaterialPropertyBlock block, out Vector3 min, out Vector3 max) || mesh == null)
				{
					continue;
				}

				// Outside the camera's view by the bounds it gave: its mesh is not uploaded and nothing draws.
				Matrix4 world = behaviour.transform.LocalToWorld;
				if (!context.Culling.IsVisible(world, min, max))
				{
					continue;
				}

				// A mirroring transform draws the triangles wound the other way (see MeshRenderer.DrawnMesh).
				bool mirrored = world.Determinant < 0f;
				int firstIndex = 0;
				int indexCount = 0;
				if (mesh.IsDynamic)
				{
					// What it wrote this frame, into this camera's stream.
					if (!streamBuilder.Append(mesh, mirrored, out firstIndex, out indexCount))
					{
						continue;
					}
				}
				else
				{
					if (mirrored)
					{
						mesh = mesh.Mirrored;
					}

					if (!GeometryPool.Prepare(mesh))
					{
						continue;
					}
				}

				Vector3 center = Vector3.TransformPosition((min + max) * 0.5f, world);
				bool grab = material.RenderState.GrabPass;
				grabs |= grab;
				entries.Add(new Entry { Custom = behaviour, Mesh = mesh, Block = block, Material = material, Queue = material.renderQueue, DistanceSquared = (center - context.CameraPosition).LengthSquared, Order = behaviour.Id * 64, World = world, BoundsMin = min, BoundsMax = max, FirstIndex = firstIndex, IndexCount = indexCount, Streamed = mesh.IsDynamic, Grab = grab, GrabCopy = -1 });
			}

			return grabs;
		}

		private static bool HasDrawableMaterial(TrailRenderer trail)
		{
			foreach (Material material in trail.Materials)
			{
				if (IsDrawable(material))
				{
					return true;
				}
			}

			return false;
		}

		private static bool IsDrawable(Material material)
		{
			return material?.Program != null && material.Program.IsLinked;
		}

		private void DrawGeometry(Entry entry)
		{
			if (entry.Trail != null || entry.Streamed)
			{
				streamGeometry.Draw(entry.FirstIndex, entry.IndexCount);
			}
			else if (entry.Custom != null)
			{
				GeometryPool.Draw(entry.Mesh);
			}
			else
			{
				entry.Renderer.DrawSubMesh(entry.SubMesh);
			}
		}

		/// <summary>
		///     Decides where the scene copies go, in draw order: a grab entry reads the scene as drawn before it, so its copy
		///     must come after every earlier draw that touched the pixels it reads. It joins the latest copy (which then
		///     also copies its rectangle) when nothing drawn since that copy overlaps them; otherwise a new copy is taken
		///     right before it. A grab entry that covers no pixel draws nothing and takes no copy.
		/// </summary>
		private void PlanGrabs(RenderContext context)
		{
			grabCopies.Clear();
			copyRects.Clear();
			drawnSinceCopy.Clear();
			var screen = new PixelRect(0, 0, context.Width, context.Height);
			int current = -1;
			for (int i = 0; i < entries.Count; i++)
			{
				Entry entry = entries[i];
				PixelRect drawn = DrawnRect(entry, context, screen, out float nearestW);
				if (entry.Grab)
				{
					entry.Readable = ReadableRect(entry, drawn, nearestW, context, screen);
					if (entry.Readable.IsEmpty)
					{
						entry.Grab = false;
					}
					else if (current >= 0 && grabCopies[current].Count < MaxCopyRects && !OverlapsDrawn(entry.Readable))
					{
						AddCopyRect(current, entry.Readable);
					}
					else
					{
						current = grabCopies.Count;
						grabCopies.Add(new GrabCopy { Start = copyRects.Count });
						AddCopyRect(current, entry.Readable);
						entry.GrabCopy = current;
						drawnSinceCopy.Clear();
					}

					entries[i] = entry;
				}

				if (current >= 0)
				{
					AddDrawn(drawn);
				}
			}
		}

		// The pixels an entry draws: its bounds on the screen (the whole screen when they are unknown or cross the camera
		// plane), and the clip w of their nearest corner.
		private static PixelRect DrawnRect(Entry entry, RenderContext context, PixelRect screen, out float nearestW)
		{
			PixelRect rect;
			if (entry.Vfx != null)
			{
				if (entry.Vfx.Instance.TryGetSystemBounds(entry.Vfx.System, out Vector3 min, out Vector3 max) && SceneGrab.ScreenRect(context.ViewProjection, min, max, screen, out rect, out nearestW))
				{
					return rect;
				}

				nearestW = 0f;
				return screen;
			}

			if (entry.Trail != null)
			{
				return SceneGrab.ScreenRect(context.ViewProjection, entry.BoundsMin, entry.BoundsMax, screen, out rect, out nearestW) ? rect : screen;
			}

			if (entry.Custom != null || entry.Volume != null)
			{
				return SceneGrab.ScreenRect(entry.World * context.ViewProjection, entry.BoundsMin, entry.BoundsMax, screen, out rect, out nearestW) ? rect : screen;
			}

			Mesh mesh = entry.Renderer.Mesh;
			return SceneGrab.ScreenRect(entry.World * context.ViewProjection, mesh.BoundsMin, mesh.BoundsMax, screen, out rect, out nearestW) ? rect : screen;
		}

		// The pixels a grab entry reads: where it draws, widened by the largest shift its material's offset property allows
		// (the whole screen for GrabPass On: the shader may read anywhere).
		private static PixelRect ReadableRect(Entry entry, PixelRect drawn, float nearestW, RenderContext context, PixelRect screen)
		{
			if (drawn.IsEmpty)
			{
				return drawn;
			}

			if (entry.Vfx != null)
			{
				// A refracting particle output: its Refraction Strength is the largest shift.
				return SceneGrab.Widen(drawn, entry.Vfx.RefractionStrength, nearestW, context.Projection, screen);
			}

			Material material = entry.Material;
			ShaderProgram program = material.Program;
			string offsetProperty = program.RenderState.GrabOffsetProperty;
			if (offsetProperty == null)
			{
				return screen;
			}

			// A material saved before the shader had the property draws with its declared default (Material.SetUniforms).
			float strength = material.GetFloat(offsetProperty, program.FindProperty(offsetProperty)?.DefaultValue.X ?? 0f);
			return SceneGrab.Widen(drawn, strength, nearestW, context.Projection, screen);
		}

		private bool OverlapsDrawn(PixelRect rect)
		{
			foreach (PixelRect drawn in drawnSinceCopy)
			{
				if (drawn.Intersects(rect))
				{
					return true;
				}
			}

			return false;
		}

		// Adds a rectangle to the latest copy (its rectangles end the list), merged with the ones it overlaps so no pixel is
		// copied twice.
		private void AddCopyRect(int copyIndex, PixelRect rect)
		{
			GrabCopy copy = grabCopies[copyIndex];
			int j = copy.Start;
			while (j < copy.Start + copy.Count)
			{
				if (copyRects[j].Intersects(rect))
				{
					rect = rect.Union(copyRects[j]);
					copyRects.RemoveAt(j);
					copy.Count--;
					// The union may reach rectangles checked before.
					j = copy.Start;
					continue;
				}

				j++;
			}

			copyRects.Add(rect);
			copy.Count++;
			grabCopies[copyIndex] = copy;
		}

		private void AddDrawn(PixelRect rect)
		{
			if (rect.IsEmpty)
			{
				return;
			}

			if (drawnSinceCopy.Count >= MaxDrawnRects)
			{
				// Many draws since the copy: their bounding rectangle stands for them (later entries may take a copy of
				// their own more often, never read a stale part).
				foreach (PixelRect drawn in drawnSinceCopy)
				{
					rect = rect.Union(drawn);
				}

				drawnSinceCopy.Clear();
			}

			drawnSinceCopy.Add(rect);
		}

		private void SortEntries()
		{
			// List.Sort is not stable; the order key settles ties so the order is the same every frame, and where two keys
			// are equal (a renderer's overlays past its 32 slots) the order the entries were collected in does.
			System.Span<Entry> span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(entries);
			for (int i = 0; i < span.Length; i++)
			{
				span[i].Index = i;
			}

			entries.Sort((a, b) =>
			{
				if (a.Queue != b.Queue) return a.Queue.CompareTo(b.Queue);
				int byDistance = b.DistanceSquared.CompareTo(a.DistanceSquared);
				if (byDistance != 0) return byDistance;
				int byOrder = a.Order.CompareTo(b.Order);
				return byOrder != 0 ? byOrder : a.Index.CompareTo(b.Index);
			});
		}

		#endregion
	}
}
