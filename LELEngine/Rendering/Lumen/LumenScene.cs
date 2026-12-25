using System;
using System.Collections.Generic;
using LELEngine.Rendering.DistanceField;
using LELEngine.Shaders;
using LELEngine.Graphics;
using LELEngine.Mathematics;

namespace LELEngine.Rendering.Lumen
{
	/// <summary>
	///     The scene as the GI sees it (Lumen's "Lumen Scene"): every renderer that contributes to GI, with its
	///     mesh distance field and surface cache cards, uploaded once per frame as GPU tables shared by the
	///     global distance field, the surface cache lighting and the probe gather
	///     (Engine/SceneObjects.glsl, SSBO bindings 1 and 2), and while Lumen's rays trace with ray queries as a top level
	///     acceleration structure of the same objects (<see cref="RayTracing" />). The meshes' distance fields exist only
	///     while the global distance field is built (<see cref="GlobalIlluminationSettings.DistanceFieldActive" />): with
	///     Lumen's rays on the triangles nothing needs them (unless something asks for the field, see
	///     <see cref="Lighting.RequestDistanceField" />), an object is its renderer's own scale and its atlas is freed.
	/// </summary>
	public sealed class LumenScene
	{
		#region PublicFields

		/// <summary>The meshes' distance fields; null while the global distance field is not built.</summary>
		public DistanceFieldAtlas DistanceFields { get; private set; }

		/// <summary>Lumen's surface cache; null unless Lumen runs (voxel cone tracing reads only the distance fields).</summary>
		public SurfaceCacheAtlas SurfaceCache { get; private set; }

		public GpuBuffer ObjectBuffer { get; private set; }
		public GpuBuffer CardBuffer { get; private set; }

		/// <summary>The objects as a top level acceleration structure while the GI's rays trace with ray queries (<see cref="Lighting.SceneRayTracingActive" />); null otherwise.</summary>
		public SceneRayTracing RayTracing { get; private set; }

		/// <summary>The GPU resources exist: made by the first <see cref="Update" />, never by a renderer whose GI needs no scene.</summary>
		public bool Allocated => ObjectBuffer != null;

		/// <summary>Objects in table order: static ones first, then dynamic ones.</summary>
		public IReadOnlyList<SceneObject> Objects => objects;

		public int StaticObjectCount { get; private set; }
		public int UpdatedFrame { get; private set; } = -1;

		/// <summary>
		///     True when a dynamic object moved, rotated, rescaled, appeared or disappeared since the previous update.
		///     Consumers that only depend on object placement (dynamic distance field regions) skip their work otherwise.
		/// </summary>
		public bool DynamicChanged { get; private set; } = true;

		/// <summary>True when any GI object's material colour or emission changed since the previous update.</summary>
		public bool MaterialChanged { get; private set; } = true;

		/// <summary>
		///     True when what a directional light gives the GI changed since the previous update: one turned, turned on or
		///     off, changed colour, strength or its shadows (<see cref="DirectionalLightBuffer.GIVersion" />).
		/// </summary>
		public bool SunChanged { get; private set; } = true;

		/// <summary>True when a local light the GI sees changed since the previous update (<see cref="LightBuffer.GIVersion" />).</summary>
		public bool LightsChanged { get; private set; } = true;

		/// <summary>Frames in a row without object, material, sun or light changes; caches drop to idle budgets when high.</summary>
		public int QuietFrames { get; private set; }

		public bool IsQuiet(int frames)
		{
			return QuietFrames >= frames;
		}

		/// <summary>
		///     World-space boxes around what changed the lighting this frame: where dynamic objects were and are (when they
		///     moved), and objects whose material (colour, emission) changed. The radiance cache updates its probes there first.
		/// </summary>
		public IReadOnlyList<ChangeRegion> ChangeRegions => changeRegions;

		/// <summary>World-space bounds of the static GI objects (the "scene" the radiance cache concentrates on).</summary>
		public bool HasStaticBounds { get; private set; }

		public Vector3 StaticBoundsMin { get; private set; }
		public Vector3 StaticBoundsMax { get; private set; }

		#endregion

		#region PrivateFields

		private readonly List<SceneObject> objects = new List<SceneObject>();

		// The objects of every frame are the same instances filled again (slot i of the list is objectPool[i]) and the
		// table's rows one array that only grows: a frame allocates nothing per object.
		private readonly List<SceneObject> objectPool = new List<SceneObject>();
		private SceneObjectData[] objectRows = new SceneObjectData[1];
		private readonly Dictionary<MeshRenderer, TransformState> lastTransforms = new Dictionary<MeshRenderer, TransformState>();
		private readonly Dictionary<MeshRenderer, MaterialState> lastMaterials = new Dictionary<MeshRenderer, MaterialState>();
		private readonly Dictionary<Material, MaterialState> materialInputs = new Dictionary<Material, MaterialState>();

		// Frame of each dynamic object's last move: the object table flags objects that moved this frame or the one
		// before (cardInfo.w), so the probes that see them keep a short history.
		private readonly Dictionary<MeshRenderer, int> lastMoveFrames = new Dictionary<MeshRenderer, int>();

		// Each dynamic object's world bounds last frame (the region a move leaves), and this frame's change regions.
		private readonly Dictionary<MeshRenderer, ChangeRegion> lastBounds = new Dictionary<MeshRenderer, ChangeRegion>();

		// Per GI renderer: the shape of its scale and the field it draws with (see ResolveField); the renderers seen this
		// update, so the states of the others can go.
		private readonly Dictionary<MeshRenderer, FieldState> fieldStates = new Dictionary<MeshRenderer, FieldState>();
		private readonly HashSet<MeshRenderer> seenRenderers = new HashSet<MeshRenderer>();
		private readonly List<MeshRenderer> goneRenderers = new List<MeshRenderer>();
		private readonly List<ChangeRegion> changeRegions = new List<ChangeRegion>();
		private int lastDynamicCount = -1;

		// This update: the meshes' fields are resolved (the global field is built, or the rays trace it), the rays trace
		// the triangles.
		private bool fieldsNeeded = true;
		private bool rayTracing;
		private int lastStaticVersion = -1;
		private int lastLightVersion = -1;
		private int lastSunVersion = -1;
		// Never empty, like the object table: the card binding always has storage, also without cards (voxel cone tracing).
		private CardData[] cardData = new CardData[1];
		private int surfaceCacheSize;
		private int objectBufferBytes;
		private int cardBufferBytes;

		#endregion

		#region PublicMethods

		/// <summary>
		///     Rebuilds the object and card tables for this frame (idempotent per frame).
		/// </summary>
		public void Update(int frame, IReadOnlyList<MeshRenderer> renderers, GlobalIlluminationSettings gi)
		{
			if (UpdatedFrame == frame)
			{
				return;
			}
			UpdatedFrame = frame;

			if (ObjectBuffer == null)
			{
				ObjectBuffer = Gfx.Device.CreateBuffer(new BufferDescriptor(BufferUsage.Storage, 0, true, "Lumen scene objects"));
				CardBuffer = Gfx.Device.CreateBuffer(new BufferDescriptor(BufferUsage.Storage, 0, true, "Lumen scene cards"));
			}

			// With the GI's rays on the triangles (Lumen's or voxel cone tracing's) the meshes' fields exist only while the
			// global field is built (GlobalIlluminationSettings.DistanceFieldActive); else their atlas goes.
			rayTracing = Lighting.SceneRayTracingActive;
			fieldsNeeded = !rayTracing || gi.DistanceFieldActive;
			if (fieldsNeeded)
			{
				DistanceFields ??= new DistanceFieldAtlas();
				DistanceFields.BeginFrame(frame);
			}
			else
			{
				ReleaseDistanceFields();
			}

			if (!gi.LumenActive)
			{
				ReleaseSurfaceCache();
			}
			else if (SurfaceCache == null || surfaceCacheSize != gi.SurfaceCacheAtlasSize)
			{
				SurfaceCache?.Delete();
				surfaceCacheSize = gi.SurfaceCacheAtlasSize;
				SurfaceCache = new SurfaceCacheAtlas(surfaceCacheSize);
			}

			objects.Clear();
			changeRegions.Clear();
			seenRenderers.Clear();
			CollectObjects(renderers, true, gi);
			StaticObjectCount = objects.Count;
			CollectObjects(renderers, false, gi);
			ReleaseUnusedObjects();
			PruneFieldStates();
			DynamicChanged = DetectDynamicChanges();

			try
			{
				UploadTables();
			}
			finally
			{
				materialInputs.Clear();
			}

			UpdateRayTracing();

			SunChanged = DirectionalLightBuffer.GIVersion != lastSunVersion;
			lastSunVersion = DirectionalLightBuffer.GIVersion;
			// A static invalidation (objects moved via InvalidateStatic) changes the lighting as much as a dynamic move.
			bool staticChanged = gi.StaticVersion != lastStaticVersion;
			lastStaticVersion = gi.StaticVersion;
			// Local lights (Light components) turning on or off, moving or flickering change the lighting within their reach.
			LightsChanged = LightBuffer.GIVersion != lastLightVersion;
			lastLightVersion = LightBuffer.GIVersion;
			if (LightsChanged)
			{
				foreach ((Vector3 min, Vector3 max) in LightBuffer.GIChanges)
				{
					changeRegions.Add(new ChangeRegion(min, max));
				}
			}

			QuietFrames = DynamicChanged || MaterialChanged || SunChanged || staticChanged || LightsChanged ? 0 : QuietFrames + 1;
		}

		/// <summary>Something outside the tracked state changed the lighting (static field rebuilt): restart the quiet count.</summary>
		public void MarkChanged()
		{
			QuietFrames = 0;
		}

		/// <summary>
		///     Binds the tables and sets the shared uniforms for shaders that include Engine/SceneObjects.glsl.
		/// </summary>
		public void SetUniforms(ShaderProgram program)
		{
			CommandList commands = Gfx.Commands;
			commands.SetStorageBuffer(1, ObjectBuffer);
			commands.SetStorageBuffer(2, CardBuffer);
			program.SetInt("sceneObjectCount", objects.Count);
			// Without the meshes' fields (the GI's rays on the triangles) nothing samples the atlas: a stand-in is bound.
			program.SetTexture("SdfAtlas", DistanceFields?.AtlasTexture);
			program.SetVector3("sdfAtlasTexels", DistanceFields?.TexelCount ?? Vector3.One);
			if (SurfaceCache != null)
			{
				program.SetVector2("surfaceCacheAtlasSize", new Vector2(SurfaceCache.Size, SurfaceCache.Size));
				program.SetTexture("CardLocalPosition", SurfaceCache.LocalPosition);
			}

			// The objects' triangles for the programs that trace them (Engine/SceneRayQuery.glsl).
			RayTracing?.Bind();
		}

		/// <summary>Frees the objects' top level (Lumen's rays no longer trace with ray queries).</summary>
		public void ReleaseRayTracing()
		{
			if (RayTracing == null)
			{
				return;
			}

			RayTracing.Delete();
			RayTracing = null;
			Console.WriteLine("[RayTracing] Scene top level released");
		}

		/// <summary>Frees the objects' distance fields (the GI's rays trace the scene's triangles; the objects stay, without fields).</summary>
		public void ReleaseDistanceFields()
		{
			if (DistanceFields == null)
			{
				return;
			}

			DistanceFields.Delete();
			DistanceFields = null;
			fieldStates.Clear();
			Console.WriteLine("[SDF] Mesh distance fields released (the GI's rays trace the scene's triangles)");
		}

		/// <summary>Frees Lumen's surface cache (the objects lose their cards); voxel cone tracing keeps the rest of the scene.</summary>
		public void ReleaseSurfaceCache()
		{
			if (SurfaceCache == null)
			{
				return;
			}

			SurfaceCache.Delete();
			SurfaceCache = null;
			Console.WriteLine("[SurfaceCache] Atlas released");
		}

		public void Delete()
		{
			DistanceFields?.Delete();
			SurfaceCache?.Delete();
			ObjectBuffer?.Dispose();
			CardBuffer?.Dispose();
			RayTracing?.Delete();
			RayTracing = null;

			// A deleted scene is never updated again: what it kept per renderer goes too, so a reference to it left
			// somewhere does not keep the replaced scene's objects (and their scripts) alive.
			objects.Clear();
			foreach (SceneObject o in objectPool)
			{
				o.Renderer = null;
				o.Field = null;
				o.Cards = null;
			}
			lastTransforms.Clear();
			lastMaterials.Clear();
			materialInputs.Clear();
			lastMoveFrames.Clear();
			lastBounds.Clear();
			fieldStates.Clear();
			seenRenderers.Clear();
			goneRenderers.Clear();
			changeRegions.Clear();
		}

		#endregion

		#region PrivateFields

		/// <summary>
		///     Seconds a renderer's scale must keep its shape after changing before the renderer gets a field of that shape:
		///     a scale animated every frame (effects growing, stretching) builds no fields, it borrows the one it had.
		/// </summary>
		public const double ShapeSettleSeconds = 0.25;

		// Where the field box of an object without a field starts (scaled-local units; it is as large again): far beyond
		// any band, and every distance to it finite.
		private const float NoFieldBounds = 1e8f;

		#endregion

		#region PrivateMethods

		private void CollectObjects(IReadOnlyList<MeshRenderer> renderers, bool wantStatic, GlobalIlluminationSettings gi)
		{
			foreach (MeshRenderer renderer in renderers)
			{
				if (renderer.IsStatic != wantStatic || !renderer.ContributesToGI || renderer.Mesh == null || renderer.Mesh.TriangleCount == 0 || renderer.Materials.Count == 0)
				{
					continue;
				}

				seenRenderers.Add(renderer);
				Vector3 scale = renderer.transform.scale;
				MeshDistanceField field = fieldsNeeded ? ResolveField(renderer, scale) : null;
				float uniform = field != null ? DistanceFieldAtlas.UniformScale(scale, field.Shape) : 0f;
				Vector3 giScale;
				if (rayTracing)
				{
					// The rays trace the triangles: the object is its renderer's own size (unmirrored, as the cards are
					// captured; a mirror is the row's placement, SceneObject.Mirrored), with or without a field (one still
					// being built goes into the triangles only).
					giScale = new Vector3(Math.Abs(scale.X), Math.Abs(scale.Y), Math.Abs(scale.Z));
					if (!(giScale.X > 0f && giScale.Y > 0f && giScale.Z > 0f))
					{
						continue;
					}

					if (!(uniform > 0f))
					{
						field = null;
					}
				}
				else
				{
					if (!(uniform > 0f))
					{
						continue;
					}

					// The size the GI sees: the field's shape at the renderer's scale (its own scale unless it borrows a field).
					giScale = field.Shape * uniform;
				}

				// Cards only with Lumen's surface cache (see Update).
				SurfaceCardSet cards = SurfaceCache?.GetOrAllocate(renderer, giScale, gi.SurfaceCacheTexelsPerMeter, gi.SurfaceCacheMaxCardSize);

				int index = objects.Count;
				if (index == objectPool.Count)
				{
					objectPool.Add(new SceneObject());
				}

				SceneObject o = objectPool[index];
				o.Index = index;
				o.Renderer = renderer;
				o.Field = field;
				o.Uniform = uniform;
				o.Scale = giScale;
				o.Mirrored = scale.X < 0f || scale.Y < 0f || scale.Z < 0f;
				// The bounds, table and ray instances all need the same placement in this update.
				o.Placement = o.Mirrored ? MirroredPlacement(renderer.transform.LocalToWorld) : o.LocalToWorld();

				o.Cards = cards;
				o.IsStatic = wantStatic;
				objects.Add(o);
			}
		}

		// The pooled objects past this frame's count let go of what they named (a destroyed renderer, its field and cards).
		private void ReleaseUnusedObjects()
		{
			for (int i = objects.Count; i < objectPool.Count && !ReferenceEquals(objectPool[i].Renderer, null); i++)
			{
				SceneObject o = objectPool[i];
				o.Renderer = null;
				o.Field = null;
				o.Cards = null;
			}
		}

		/// <summary>
		///     The field a renderer draws with: the field of its mesh at the shape of its scale (every uniform scale shares
		///     one). A renderer seen for the first time, or whose shape held for <see cref="ShapeSettleSeconds" />, gets it
		///     built when the atlas has none; while its shape keeps changing (a scale animation) it takes one the atlas
		///     already has, else keeps the one it had, else none: animations build no fields.
		/// </summary>
		private MeshDistanceField ResolveField(MeshRenderer renderer, Vector3 scale)
		{
			Vector3i key = DistanceFieldAtlas.ShapeKey(scale);
			double now = Time.timeD;
			if (!fieldStates.TryGetValue(renderer, out FieldState state) || state.Mesh != renderer.Mesh)
			{
				state = new FieldState { Mesh = renderer.Mesh, Key = key, Settled = true };
				fieldStates[renderer] = state;
			}
			else if (state.Key != key)
			{
				state.Key = key;
				state.Settled = false;
				state.ChangedTime = now;
			}
			else if (!state.Settled && (now - state.ChangedTime >= ShapeSettleSeconds || now < state.ChangedTime))
			{
				// Held long enough (or the clock restarted, play mode): the shape is the renderer's now.
				state.Settled = true;
			}

			MeshDistanceField field = state.Settled ? DistanceFields.GetOrBuild(renderer.Mesh, key) : DistanceFields.Find(renderer.Mesh, key);
			if (field == null && state.Field != null && state.Field.IsValid)
			{
				field = state.Field;
				DistanceFields.Use(field);
			}

			state.Field = field;
			return field;
		}

		// Drops the field states of renderers no longer drawn for the GI (destroyed, disabled, no longer contributing).
		private void PruneFieldStates()
		{
			if (fieldStates.Count <= seenRenderers.Count)
			{
				return;
			}

			goneRenderers.Clear();
			foreach (MeshRenderer renderer in fieldStates.Keys)
			{
				if (!seenRenderers.Contains(renderer))
				{
					goneRenderers.Add(renderer);
				}
			}

			foreach (MeshRenderer renderer in goneRenderers)
			{
				fieldStates.Remove(renderer);
			}

			goneRenderers.Clear();
		}

		/// <summary>
		///     The lighting inputs of the renderer's opaque materials: colour and emission summed with per-slot weights
		///     (any change of one changes them), and the strongest emission intensity.
		/// </summary>
		private void MaterialInputs(MeshRenderer renderer, long stamp, out Vector4 color, out Vector4 emissive, out float emissiveIntensity)
		{
			color = Vector4.Zero;
			emissive = Vector4.Zero;
			emissiveIntensity = 0f;
			for (int i = 0; i < renderer.SubMeshCount; i++)
			{
				Shaders.Material material = renderer.GetMaterial(i);
				if (material == null || material.IsTransparentIn(stamp))
				{
					continue;
				}

				if (!materialInputs.TryGetValue(material, out MaterialState inputs))
				{
					if (!material.TryGetVector4("Color", out inputs.Color)) inputs.Color = Vector4.One;
					if (!material.TryGetVector4("Emissive", out inputs.Emissive)) inputs.Emissive = Vector4.Zero;
					materialInputs.Add(material, inputs);
				}

				color += inputs.Color * (i + 1);
				emissive += inputs.Emissive * (i + 1);
				emissiveIntensity = Math.Max(emissiveIntensity, inputs.Emissive.W);
			}
		}

		private static void Prune<TValue>(Dictionary<MeshRenderer, TValue> table, HashSet<MeshRenderer> alive)
		{
			var dead = new List<MeshRenderer>();
			foreach (MeshRenderer renderer in table.Keys)
			{
				if (!alive.Contains(renderer))
				{
					dead.Add(renderer);
				}
			}

			foreach (MeshRenderer renderer in dead)
			{
				table.Remove(renderer);
			}
		}

		// Compares every dynamic object's transform with the one seen last frame.
		private bool DetectDynamicChanges()
		{
			bool changed = false;
			int dynamicCount = 0;
			for (int i = StaticObjectCount; i < objects.Count; i++)
			{
				MeshRenderer renderer = objects[i].Renderer;
				Transform t = renderer.transform;
				TransformState last;
				if (!lastTransforms.TryGetValue(renderer, out last) || last.Position != t.position || last.Rotation != t.rotation || last.Scale != t.scale)
				{
					changed = true;
					lastTransforms[renderer] = new TransformState { Position = t.position, Rotation = t.rotation, Scale = t.scale };
					lastMoveFrames[renderer] = UpdatedFrame;

					// The lighting changes where the object was and where it is now.
					ChangeRegion bounds = WorldBounds(objects[i]);
					if (lastBounds.TryGetValue(renderer, out ChangeRegion previous))
					{
						changeRegions.Add(previous);
					}
					changeRegions.Add(bounds);
					lastBounds[renderer] = bounds;
				}
				dynamicCount++;
			}

			if (dynamicCount != lastDynamicCount)
			{
				changed = true;
				lastDynamicCount = dynamicCount;
			}

			// Destroyed renderers (or renderers that became static / stopped contributing) drop out of the
			// change-tracking tables. Their surface cache cards stay allocated until the scene caches are reset
			// (Renderer.InvalidateSceneCaches).
			if (lastTransforms.Count > dynamicCount || lastMaterials.Count > objects.Count)
			{
				var alive = new HashSet<MeshRenderer>();
				foreach (SceneObject o in objects)
				{
					alive.Add(o.Renderer);
				}

				Prune(lastTransforms, alive);
				Prune(lastMaterials, alive);
				Prune(lastMoveFrames, alive);
				Prune(lastBounds, alive);
			}

			return changed;
		}

		/// <summary>
		///     The placement of a renderer whose scale has a negative component: its local-to-world matrix with each axis made
		///     unit (the scale goes to the scaled-local space), the mirror kept in the axes' directions.
		/// </summary>
		private static Matrix4 MirroredPlacement(Matrix4 localToWorld)
		{
			Vector3 x = localToWorld.Row0.Xyz;
			Vector3 y = localToWorld.Row1.Xyz;
			Vector3 z = localToWorld.Row2.Xyz;
			x = x.LengthSquared > 1e-24f ? x.Normalized() : Vector3.UnitX;
			y = y.LengthSquared > 1e-24f ? y.Normalized() : Vector3.UnitY;
			z = z.LengthSquared > 1e-24f ? z.Normalized() : Vector3.UnitZ;
			return new Matrix4(new Vector4(x, 0f), new Vector4(y, 0f), new Vector4(z, 0f), new Vector4(localToWorld.Row3.Xyz, 1f));
		}

		/// <summary>The object's world-space bounding box (its scaled mesh bounds through its placement).</summary>
		private static ChangeRegion WorldBounds(SceneObject o)
		{
			Matrix4 localToWorld = o.Placement;
			Vector3 bmin = o.Renderer.Mesh.BoundsMin * o.Scale;
			Vector3 bmax = o.Renderer.Mesh.BoundsMax * o.Scale;
			Vector3 min = new Vector3(float.MaxValue);
			Vector3 max = new Vector3(float.MinValue);
			for (int corner = 0; corner < 8; corner++)
			{
				Vector3 local = new Vector3((corner & 1) != 0 ? bmax.X : bmin.X, (corner & 2) != 0 ? bmax.Y : bmin.Y, (corner & 4) != 0 ? bmax.Z : bmin.Z);
				Vector3 world = Vector3.TransformPosition(local, localToWorld);
				min = Vector3.ComponentMin(min, world);
				max = Vector3.ComponentMax(max, world);
			}

			return new ChangeRegion(min, max);
		}

		/// <summary>
		///     The objects' top level while the GI's rays trace with ray queries (Lumen's, or voxel cone tracing's), built for
		///     this frame after the tables (it reads the same objects); freed when they stop.
		/// </summary>
		private void UpdateRayTracing()
		{
			if (!Lighting.SceneRayTracingActive)
			{
				ReleaseRayTracing();
				return;
			}

			RayTracing ??= new SceneRayTracing();
			RayTracing.Update(objects, useScenePlacement: true);
		}

		/// <summary>A dynamic object moved this frame or the one before (the surface cache and the caches lag one frame).</summary>
		private bool MovedRecently(SceneObject o)
		{
			return !o.IsStatic && lastMoveFrames.TryGetValue(o.Renderer, out int frame) && UpdatedFrame - frame <= 1;
		}

		private void UploadTables()
		{
			// Never empty: the binding always has storage (a scene without objects uploads one row of zeros).
			int rowCount = Math.Max(objects.Count, 1);
			if (objectRows.Length < rowCount)
			{
				objectRows = new SceneObjectData[Math.Max(rowCount, objectRows.Length * 2)];
			}

			if (objects.Count == 0)
			{
				objectRows[0] = default;
			}

			int cardCount = SurfaceCache?.CardCount ?? 0;
			if (cardData.Length < cardCount)
			{
				Array.Resize(ref cardData, Math.Max(cardCount, 6));
			}

			Vector3 staticMin = new Vector3(float.MaxValue);
			Vector3 staticMax = new Vector3(float.MinValue);
			HasStaticBounds = false;
			bool materialChanged = false;
			long stamp = Material.NewStamp();

			foreach (SceneObject o in objects)
			{
				Matrix4 localToWorld = o.Placement;
				Vector3 scale = o.Scale;
				float uniform = o.Uniform;

				// Material state that changes the lighting (colour, emission colour and intensity).
				MaterialInputs(o.Renderer, stamp, out Vector4 color, out Vector4 emissiveState, out float emissiveIntensity);
				MaterialState last;
				if (!lastMaterials.TryGetValue(o.Renderer, out last) || last.Color != color || last.Emissive != emissiveState)
				{
					materialChanged = true;
					lastMaterials[o.Renderer] = new MaterialState { Color = color, Emissive = emissiveState };
					changeRegions.Add(WorldBounds(o));
				}

				if (o.IsStatic)
				{
					Vector3 bmin = o.Renderer.Mesh.BoundsMin * scale;
					Vector3 bmax = o.Renderer.Mesh.BoundsMax * scale;
					for (int corner = 0; corner < 8; corner++)
					{
						Vector3 local = new Vector3((corner & 1) != 0 ? bmax.X : bmin.X, (corner & 2) != 0 ? bmax.Y : bmin.Y, (corner & 4) != 0 ? bmax.Z : bmin.Z);
						Vector3 world = Vector3.TransformPosition(local, localToWorld);
						staticMin = Vector3.ComponentMin(staticMin, world);
						staticMax = Vector3.ComponentMax(staticMax, world);
					}
					HasStaticBounds = true;
				}

				// Emission intensity travels in the table so pulsing emitters never recapture their cards.

				if (o.Field != null)
				{
					objectRows[o.Index] = new SceneObjectData
					{
						WorldToLocal = Matrix4.Invert(localToWorld),
						LocalToWorld = localToWorld,
						// The field is in shape units: the object sees it at its uniform factor (bounds and distances).
						BoundsMin = new Vector4(o.Field.BoundsMin * uniform, 0f),
						BoundsMax = new Vector4(o.Field.BoundsMax * uniform, 0f),
						AtlasOrigin = new Vector4(0f, 0f, o.Field.AtlasZ, 0f),
						AtlasSize = new Vector4(o.Field.Size.X, o.Field.Size.Y, o.Field.Size.Z, uniform),
						Padding = new Vector4(o.Field.TexelSize * (DistanceFieldAtlas.Padding * uniform), emissiveIntensity),
						MeshBoundsMin = new Vector4(o.Renderer.Mesh.BoundsMin * scale, 0f),
						MeshBoundsMax = new Vector4(o.Renderer.Mesh.BoundsMax * scale, 0f),
						CardInfo = new Vector4i(o.Cards?.FirstCardIndex ?? 0, o.Cards?.Cards.Length ?? 0, o.IsStatic ? 0 : 1, MovedRecently(o) ? 1 : 0)
					};
				}
				else
				{
					// No field (the rays trace the triangles): a field box far from everything, so a global field composed
					// meanwhile (Engine/SdfCompose.shader: out of reach) and a search of the objects by distance leave it out.
					objectRows[o.Index] = new SceneObjectData
					{
						WorldToLocal = Matrix4.Invert(localToWorld),
						LocalToWorld = localToWorld,
						BoundsMin = new Vector4(NoFieldBounds, NoFieldBounds, NoFieldBounds, 0f),
						BoundsMax = new Vector4(2f * NoFieldBounds, 2f * NoFieldBounds, 2f * NoFieldBounds, 0f),
						AtlasOrigin = Vector4.Zero,
						AtlasSize = new Vector4(1f, 1f, 1f, 0f),
						Padding = new Vector4(0f, 0f, 0f, emissiveIntensity),
						MeshBoundsMin = new Vector4(o.Renderer.Mesh.BoundsMin * scale, 0f),
						MeshBoundsMax = new Vector4(o.Renderer.Mesh.BoundsMax * scale, 0f),
						CardInfo = new Vector4i(o.Cards?.FirstCardIndex ?? 0, o.Cards?.Cards.Length ?? 0, o.IsStatic ? 0 : 1, MovedRecently(o) ? 1 : 0)
					};
				}

				if (o.Cards == null)
				{
					continue;
				}

				for (int i = 0; i < o.Cards.Cards.Length; i++)
				{
					SurfaceCard card = o.Cards.Cards[i];
					cardData[o.Cards.FirstCardIndex + i] = new CardData
					{
						Rect = new Vector4i(card.X, card.Y, card.Width, card.Height),
						AxisX = new Vector4(card.AxisX, card.ExtentU),
						AxisY = new Vector4(card.AxisY, card.ExtentV),
						AxisZ = new Vector4(card.AxisZ, card.ExtentDepth),
						Origin = new Vector4(card.Center, o.Index)
					};
				}
			}

			if (HasStaticBounds)
			{
				StaticBoundsMin = staticMin;
				StaticBoundsMax = staticMax;
			}
			MaterialChanged = materialChanged;

			// The tables are re-specified only when they grow; otherwise the existing storage is updated in place
			// (glBufferData every frame makes the driver allocate and orphan two buffers per frame). The rows array has
			// room to spare: the buffer gets all of it, so it grows as rarely as the array.
			int objectBytes = rowCount * SceneObjectData.Size;
			if (objectBytes > objectBufferBytes)
			{
				objectBufferBytes = objectRows.Length * SceneObjectData.Size;
				ObjectBuffer.SetData(objectRows);
			}
			else
			{
				ObjectBuffer.SetSubData(0, objectRows, rowCount);
			}

			int cardBytes = cardData.Length * CardData.Size;
			if (cardBytes > cardBufferBytes)
			{
				CardBuffer.SetData(cardData);
				cardBufferBytes = cardBytes;
			}
			else
			{
				CardBuffer.SetSubData(0, cardData);
			}
		}

		#endregion

		#region NestedTypes

		public sealed class SceneObject
		{
			public int Index;
			public MeshRenderer Renderer;
			public MeshDistanceField Field;

			/// <summary>The field is drawn at this factor: bounds and distances times it.</summary>
			public float Uniform;

			/// <summary>The scale the GI sees the object at (scaled-local space): the field's shape times <see cref="Uniform" />.</summary>
			public Vector3 Scale;

			/// <summary>
			///     A component of the renderer's scale is negative (it, or a parent, mirrors or turns by a negative scale): the
			///     scaled-local space is the unmirrored mesh's at its size (its field, its cards), and <see cref="Placement" />,
			///     taken from the renderer's own matrix, carries the mirror and the turns, so the GI's object (the rows'
			///     matrices, its instance in the top level) lies where the renderer draws it. A rotation and a position would
			///     place it unmirrored, and the children of a mirrored parent turned the other way.
			/// </summary>
			public bool Mirrored;

			/// <summary>Scaled-local space to world for this update, including any mirror.</summary>
			public Matrix4 Placement;

			public SurfaceCardSet Cards;
			public bool IsStatic;

			/// <summary>Scaled-local space to the world: the renderer's rotation and position, or its <see cref="Placement" />.</summary>
			public Matrix4 LocalToWorld()
			{
				if (Mirrored)
				{
					return Placement;
				}

				Transform t = Renderer.transform;
				return Matrix4.CreateFromQuaternion(t.rotation) * Matrix4.CreateTranslation(t.position);
			}
		}

		// A renderer's shape (the key of its scale), whether it held long enough to get its own field, and its field.
		private sealed class FieldState
		{
			public Mesh Mesh;
			public Vector3i Key;
			public bool Settled;
			public double ChangedTime;
			public MeshDistanceField Field;
		}

		/// <summary>A world-space box whose lighting changed this frame (see <see cref="ChangeRegions" />).</summary>
		public readonly struct ChangeRegion
		{
			public ChangeRegion(Vector3 min, Vector3 max)
			{
				Min = min;
				Max = max;
			}

			public Vector3 Min { get; }
			public Vector3 Max { get; }
			public Vector3 Center => (Min + Max) * 0.5f;
		}

		private struct TransformState
		{
			public Vector3 Position;
			public Quaternion Rotation;
			public Vector3 Scale;
		}

		private struct MaterialState
		{
			public Vector4 Color;
			public Vector4 Emissive;
		}

		/// <summary>Mirrors SceneObject in Engine/SceneObjects.glsl (std430, 256 bytes).</summary>
		private struct SceneObjectData
		{
			public const int Size = 256;

			public Matrix4 WorldToLocal;
			public Matrix4 LocalToWorld;
			public Vector4 BoundsMin;
			public Vector4 BoundsMax;
			public Vector4 AtlasOrigin;
			public Vector4 AtlasSize;
			public Vector4 Padding;
			public Vector4 MeshBoundsMin;
			public Vector4 MeshBoundsMax;
			public Vector4i CardInfo;
		}

		/// <summary>Mirrors Card in Engine/SceneObjects.glsl (std430, 80 bytes).</summary>
		private struct CardData
		{
			public const int Size = 80;

			public Vector4i Rect;
			public Vector4 AxisX;
			public Vector4 AxisY;
			public Vector4 AxisZ;
			public Vector4 Origin;
		}

		#endregion
	}
}
