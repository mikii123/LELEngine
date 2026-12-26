using System;
using System.Collections.Generic;
using System.Diagnostics;
using LELEngine.Mathematics;
using LELEngine.Navigation.Builder;

namespace LELEngine.Navigation
{
	/// <summary>What a scene's navigation bake reads as the ground and the obstacles.</summary>
	public enum NavMeshGeometry
	{
		/// <summary>The scene's renderers: walkable where their triangles face up (Unity's Render Meshes).</summary>
		RenderMeshes,

		/// <summary>
		///     The 2D physics: the simulation plane is walkable within the baked bounds and the 2D colliders that do not move
		///     (no rigidbody, or a static one) stand on it as obstacles. Nothing has to be made to walk on.
		/// </summary>
		PhysicsColliders
	}

	/// <summary>The shape Auto Bounds wrap what a scene holds in.</summary>
	public enum NavMeshBoundsShape
	{
		/// <summary>One box along the surface's axes over all of it, widened by Padding: the ground fills the box.</summary>
		Box,

		/// <summary>
		///     Physics Colliders: the convex outline round all of it (the colliders' and the bake obstacles' footprints),
		///     widened by Padding with round corners, and round every NavMesh Bounds Volume as it stands. The ground is that
		///     outline, so the navmesh's edge lies Padding off the outermost obstacles all round (the agent's radius inside it,
		///     as at any edge). Render Meshes bake a box.
		/// </summary>
		Outline
	}

	/// <summary>
	///     A scene's navigation, saved with the scene (Lighting's counterpart, edited in Window > Navigation): what its bake
	///     reads, where, for which agent types, and the navmeshes baked (an asset next to the scene). No object holds them:
	///     they are part of the world while the scene is loaded, in edit mode too.
	/// </summary>
	[Serializable]
	public sealed class SceneNavigationSettings
	{
		#region PublicFields

		[Tooltip("Render Meshes: walkable where the renderers' triangles face up. Physics Colliders: the 2D simulation plane is walkable, the 2D colliders that do not move are obstacles on it.")]
		public NavMeshGeometry Geometry = NavMeshGeometry.RenderMeshes;

		[Tooltip("Only objects on these layers are baked (their renderers or their colliders).")]
		public LayerMask IncludeLayers = LayerMask.Everything;

		[Tooltip("The agent types baked (ids of Project Settings > Navigation); empty: every agent type of the project.")]
		public List<int> AgentTypes = new List<int>();

		[Tooltip("Bake around what the scene holds (its geometry, colliders and bake obstacles), widened by Padding, and over every NavMesh Bounds Volume (GameObject > Navigation). Off: the box of Center and Size.")]
		public bool AutoBounds = true;

		[Tooltip("Auto Bounds, Physics Colliders. Box: one box along the plane's axes over what the scene holds, the ground fills it. Outline: the convex outline round what the scene holds, widened by Padding with round corners: the ground is that outline, so the navmesh's edge lies Padding off the outermost obstacles all round (NavMesh Bounds Volumes inside it as they stand).")]
		public NavMeshBoundsShape BoundsShape = NavMeshBoundsShape.Box;

		[Tooltip("How far the baked area reaches past what the scene holds (world units; Auto Bounds). NavMesh Bounds Volumes count as they stand, without it.")]
		public float Padding = 10f;

		[Tooltip("Middle of the baked box (world; Physics Colliders: in the simulation plane, X and Z the plane's two axes).")]
		public Vector3 Center;

		[Tooltip("Size of the baked box (Physics Colliders: X and Z across the plane; the height is not read).")]
		public Vector3 Size = new Vector3(200f, 20f, 200f);

		[Tooltip("Area of the walkable ground (Physics Colliders: the plane; Render Meshes: renderers without a NavMesh Modifier).")]
		[NavArea] public int DefaultArea = NavMeshArea.Walkable;

		[Tooltip("The baked navmeshes, one per agent type (written by Bake into the scene's folder).")]
		public SceneNavMeshAsset NavMesh;

		#endregion
	}

	/// <summary>A scene's baked navmeshes, one per agent type (an asset next to the scene: "Scene/NavMesh.asset").</summary>
	public sealed class SceneNavMeshAsset : ScriptableObject
	{
		#region PublicFields

		[HideInInspector] public List<SceneNavMesh> NavMeshes = new List<SceneNavMesh>();

		#endregion

		#region PublicMethods

		/// <summary>The navmesh of an agent type, or null.</summary>
		public SceneNavMesh Find(int agentTypeId)
		{
			foreach (SceneNavMesh navMesh in NavMeshes)
			{
				if (navMesh != null && navMesh.AgentTypeId == agentTypeId)
				{
					return navMesh;
				}
			}

			return null;
		}

		#endregion
	}

	/// <summary>The navmesh of one agent type: its data in the surface's space and that space's turn in the world.</summary>
	[Serializable]
	public sealed class SceneNavMesh
	{
		#region PublicFields

		public int AgentTypeId;

		/// <summary>The surface's space in the world (no translation): identity for Render Meshes, the simulation plane's frame for Physics Colliders.</summary>
		public Quaternion Rotation = Quaternion.Identity;

		[HideInInspector] public NavMeshData Data;

		/// <summary>
		///     The outline of the ground baked, counter-clockwise, (x, z) of the surface's space (Physics Colliders: the
		///     simulation plane's coordinates, a <see cref="Rigidbody2D" />'s position): the box's four corners, or the
		///     outline round what the scene holds (<see cref="NavMeshBoundsShape.Outline" />). The walkable area lies within it,
		///     the agent's radius inside its edge. Null for a navmesh baked before it was kept.
		/// </summary>
		[HideInInspector] public Vector2[] Reach;

		#endregion
	}

	/// <summary>What one agent type's bake made.</summary>
	public struct SceneNavMeshBakeResult
	{
		public int AgentTypeId;
		public string AgentName;
		public NavMeshData Data;

		/// <summary>The outline of the ground baked (<see cref="SceneNavMesh.Reach" />), null when nothing was.</summary>
		public Vector2[] Reach;

		public int Obstacles;
		public double Milliseconds;

		/// <summary>Why nothing was made (no geometry, an unknown agent type), else null.</summary>
		public string Problem;
	}

	/// <summary>
	///     A scene's navigation: bakes its navmeshes from what <see cref="SceneNavigationSettings" /> says, and keeps the
	///     baked ones part of the navigation world while the scene is loaded (<see cref="Sync" />; agents and queries find
	///     them by agent type as any surface's).
	///     <para>
	///         Render Meshes collect the renderers as a <see cref="NavMeshSurface" /> does. Physics Colliders make the
	///         ground themselves: the simulation plane within the bounds; every enabled, non-trigger 2D collider on an
	///         included layer whose object has no rigidbody or a static one is an obstacle on it (dynamic and kinematic
	///         bodies move: they are left out, as are NavMesh Agents and NavMesh Obstacles). A closed chain of edges that
	///         runs counter-clockwise (an outline facing out) is filled; open chains and clockwise loops (walls that keep
	///         things in) are walls. A <see cref="NavMeshModifier" /> leaves an object out (Ignore From Build) or overrides
	///         its colliders' area: other than Not Walkable they mark an area instead of cutting; a trigger counts only with
	///         an override (Not Walkable: a zone cut out, such as a landing zone agents must not wander into). Every obstacle is
	///         widened to cover each voxel it touches, then the walkable area keeps the agent's radius off it.
	///         <see cref="NavMeshBakeObstacle" />s are obstacles the bake alone sees, <see cref="NavMeshModifierVolume" />s
	///         areas, in both modes. Auto Bounds: one box over what the scene holds (the renderers' or the colliders', and the
	///         bake obstacles), widened by Padding, and over every <see cref="NavMeshBoundsVolume" /> as it stands; or, with
	///         Physics Colliders and <see cref="NavMeshBoundsShape.Outline" />, the convex outline round all of it widened by
	///         Padding, which is then the ground itself. Each navmesh keeps the outline of its ground
	///         (<see cref="SceneNavMesh.Reach" />): where the navigation ends, for a game to read.
	///     </para>
	/// </summary>
	public static class SceneNavigation
	{
		#region PrivateFields

		private static readonly Dictionary<Scene, List<(SceneNavMesh entry, NavMeshData data, NavSurface surface)>> registered =
			new Dictionary<Scene, List<(SceneNavMesh, NavMeshData, NavSurface)>>();

		#endregion

		#region PublicMethods

		/// <summary>The agent types a scene's settings bake (every agent type of the project when its list is empty).</summary>
		public static List<NavMeshAgentType> AgentTypesOf(SceneNavigationSettings settings)
		{
			var result = new List<NavMeshAgentType>();
			NavigationSettings project = ProjectSettings.Current.Navigation ?? new NavigationSettings();
			foreach (NavMeshAgentType type in project.AgentTypes)
			{
				if (type != null && (settings.AgentTypes == null || settings.AgentTypes.Count == 0 || settings.AgentTypes.Contains(type.Id)))
				{
					result.Add(type);
				}
			}

			return result;
		}

		/// <summary>
		///     Bakes the navmesh of one agent type from the scene as it is now (blocking; tiles build in parallel). The data
		///     is in the surface's space, <paramref name="rotation" /> that space's turn in the world.
		/// </summary>
		public static SceneNavMeshBakeResult Build(Scene scene, SceneNavigationSettings settings, NavMeshAgentType agentType, out Quaternion rotation)
		{
			long start = Stopwatch.GetTimestamp();
			var result = new SceneNavMeshBakeResult { AgentTypeId = agentType.Id, AgentName = agentType.Name };
			bool plane = settings.Geometry == NavMeshGeometry.PhysicsColliders;
			rotation = plane ? PlaneRotation() : Quaternion.Identity;
			Matrix4 worldToSurface = Matrix4.CreateFromQuaternion(rotation).Inverted();
			NavMeshBuildSettings build = agentType.Build ?? new NavMeshBuildSettings();

			var sources = new List<NavMeshBuildSource>();
			var volumes = new List<NavMeshAreaVolume>();
			Vector3 min = new Vector3(float.MaxValue);
			Vector3 max = new Vector3(float.MinValue);
			if (plane)
			{
				CollectColliders(scene, settings, agentType.Id, build, worldToSurface, volumes, ref min, ref max);
			}
			else
			{
				CollectRenderers(scene, settings, agentType.Id, worldToSurface, sources, ref min, ref max);
			}

			CollectBakeObstacles(scene, settings, agentType.Id, build, worldToSurface, plane, volumes, ref min, ref max);
			// What the scene holds (the colliders' and the bake obstacles' footprints): what Auto Bounds wrap.
			int held = volumes.Count;
			// Carving obstacles stand in the level too: their footprints are wrapped as well, never cut (they carve their
			// holes while the scene runs, and leave them when they go).
			var standing = new List<Vector2>();
			CollectCarvingObstacles(scene, settings, build, worldToSurface, plane, standing, ref min, ref max);
			CollectModifierVolumes(scene, agentType.Id, worldToSurface, plane, Math.Max(10f, build.AgentHeight * 4f), volumes);
			foreach (NavMeshAreaVolume volume in volumes)
			{
				if (volume.Obstacle)
				{
					result.Obstacles++;
				}
			}

			Vector2[] outline = null;
			if (!settings.AutoBounds)
			{
				Vector3 half = settings.Size * 0.5f;
				min = settings.Center - half;
				max = settings.Center + half;
			}
			else if (plane && settings.BoundsShape == NavMeshBoundsShape.Outline)
			{
				outline = Outline(scene, volumes, held, standing, Math.Max(0f, settings.Padding), worldToSurface, build.CellSize * 0.5f);
				min = new Vector3(float.MaxValue);
				max = new Vector3(float.MinValue);
				if (outline != null)
				{
					Vector2 lo = new Vector2(float.MaxValue);
					Vector2 hi = new Vector2(float.MinValue);
					NavMeshShapes.Extend(outline, ref lo, ref hi);
					min = new Vector3(lo.X, 0f, lo.Y);
					max = new Vector3(hi.X, 0f, hi.Y);
				}
			}
			else
			{
				if (min.X <= max.X)
				{
					Vector3 pad = new Vector3(Math.Max(0f, settings.Padding), 0f, Math.Max(0f, settings.Padding));
					min -= pad;
					max += pad;
				}

				// The reach asked for, as it stands (no padding).
				foreach (NavMeshBoundsVolume volume in scene.FindObjectsOfType<NavMeshBoundsVolume>())
				{
					if (volume.enabled && volume.gameObject.activeInHierarchy)
					{
						volume.Extend(worldToSurface, ref min, ref max);
					}
				}
			}

			if (plane)
			{
				min.Y = 0f;
				max.Y = 0f;
			}

			if (!(min.X < max.X && min.Z < max.Z) || (!plane && sources.Count == 0))
			{
				result.Problem = plane ? "no colliders, bake obstacles or bounds volumes to bake around (add a NavMesh Bounds Volume, or Auto Bounds off and the box by hand)" : "no geometry to bake";
				result.Data = new NavMeshData { Settings = build.Clone() };
				result.Milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
				return result;
			}

			result.Reach = outline ?? new[]
			{
				new Vector2(min.X, min.Z), new Vector2(max.X, min.Z), new Vector2(max.X, max.Z), new Vector2(min.X, max.Z)
			};
			if (plane)
			{
				// The ground (in the surface's space it is y = 0): the outline, or the plane over the whole box.
				sources.Add(new NavMeshBuildSource
				{
					Vertices = outline != null
						? Fan(outline)
						: new[]
						{
							new Vector3(min.X, 0f, min.Z), new Vector3(min.X, 0f, max.Z), new Vector3(max.X, 0f, max.Z),
							new Vector3(min.X, 0f, min.Z), new Vector3(max.X, 0f, max.Z), new Vector3(max.X, 0f, min.Z)
						},
					Transform = Matrix4.Identity,
					Area = settings.DefaultArea
				});
			}

			string log = null;
			result.Data = NavMeshBuilder.Build(build, sources, volumes, min, max, message => log = message);
			if (result.Data.IsEmpty)
			{
				result.Problem = log ?? "nothing walkable";
			}
			else
			{
				NavMeshCarver.BakeInitialCarves(scene, result.Data, rotation);
			}

			result.Milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
			return result;
		}

		/// <summary>
		///     Keeps the scene's baked navmeshes registered with the navigation world as its settings say (after a bake, an
		///     undo, the asset read again). Cheap when nothing changed; the scene's start and every navigation step call it.
		/// </summary>
		public static void Sync(Scene scene) => Sync(scene, null);

		internal static void Sync(Scene scene, Prepared prepared)
		{
			if (scene == null || !scene.LifecycleStarted)
			{
				return;
			}

			SceneNavMeshAsset asset = scene.Settings?.Navigation?.NavMesh;
			registered.TryGetValue(scene, out List<(SceneNavMesh entry, NavMeshData data, NavSurface surface)> current);
			if (Matches(asset, current))
			{
				return;
			}

			Unregister(scene);
			if (asset == null)
			{
				return;
			}

			if (prepared != null && NavMesh.World.SurfaceCount == 0 && prepared.MatchesAsset(asset))
			{
				prepared.Install(scene);
				return;
			}

			RegisterSurfaces(scene, Register(asset.NavMeshes, NavMesh.World));
		}

		private static void RegisterSurfaces(Scene scene, List<(SceneNavMesh entry, NavMeshData data, NavSurface surface)> surfaces)
		{
			foreach (var item in surfaces)
			{
				if (item.surface != null)
				{
					NavMesh.Carver.MarkSurface(item.surface);
				}
			}

			registered[scene] = surfaces;
		}

		/// <summary>Takes the scene's navmeshes out of the navigation world (the scene unloads).</summary>
		public static void Unregister(Scene scene)
		{
			if (scene == null || !registered.TryGetValue(scene, out List<(SceneNavMesh entry, NavMeshData data, NavSurface surface)> surfaces))
			{
				return;
			}

			foreach ((SceneNavMesh _, NavMeshData _, NavSurface surface) in surfaces)
			{
				if (surface != null)
				{
					NavMesh.World.RemoveSurface(surface);
				}
			}

			registered.Remove(scene);
		}

		#endregion

		#region InternalMethods

		/// <summary>The simulation plane's frame: x along its first axis, z along its second, y off it (identity for XZ).</summary>
		internal static Quaternion PlaneRotation()
		{
			PlaneBasis basis = PlaneBasis.Current;
			Vector3 up = Vector3.Cross(basis.V, basis.U);
			// Rows of the surface-to-world matrix (row vectors): local x, y, z in the world.
			var matrix = new Matrix3(basis.U, up, basis.V);
			Quaternion rotation = Quaternion.FromMatrix(matrix).Normalized();
			// Whichever way round the conversion reads the rows, local x must land on the plane's first axis.
			return (rotation * Vector3.UnitX - basis.U).LengthSquared < 1e-4f && (rotation * Vector3.UnitZ - basis.V).LengthSquared < 1e-4f
				? rotation
				: Quaternion.Conjugate(rotation);
		}

		#endregion

		#region PrivateMethods

		// Both snapshots share the baked polygon arrays. Awake and OnEnable see the normal base mesh.
		// After registration the carver checks the prelinked cuts against the actual obstacles, including
		// disabled ones. A surface added, moved or removed in a callback invalidates the second snapshot.
		internal sealed class Prepared
		{
			private readonly NavMeshWorld world = new NavMeshWorld();
			private readonly List<(SceneNavMesh entry, NavMeshData data, NavSurface surface)> surfaces;
			private readonly Prepared initial;
			private int installedVersion = -1;

			internal Prepared(SceneNavMesh[] meshes, bool withCuts = false)
			{
				surfaces = Register(meshes, world, withCuts);
				if (!withCuts && surfaces.Exists(item => item.data?.InitialCarves.Length > 0))
				{
					initial = new Prepared(meshes, true);
				}
			}

			internal bool MatchesAsset(SceneNavMeshAsset asset)
			{
				if (!Matches(asset, surfaces))
				{
					return false;
				}

				foreach (var item in surfaces)
				{
					if (item.surface != null && (item.entry.AgentTypeId != item.surface.AgentTypeId
						|| Matrix4.CreateFromQuaternion(item.entry.Rotation) != item.surface.LocalToWorld))
					{
						return false;
					}
				}

				return true;
			}

			internal void Install(Scene scene)
			{
				NavMesh.World.TakePrepared(world);
				installedVersion = NavMesh.World.Version;
				RegisterSurfaces(scene, surfaces);
			}

			internal void UseInitialCuts(Scene scene)
			{
				if (initial != null && installedVersion == NavMesh.World.Version && AnyCarving()
					&& initial.MatchesAsset(scene.Settings?.Navigation?.NavMesh))
				{
					initial.Install(scene);
				}
			}

			// Obstacles that only steer avoidance register with the carver too: with none that carves, the second world
			// would only be handed over for Settle to put every cut tile back to its base.
			private static bool AnyCarving()
			{
				IReadOnlyList<NavMeshObstacle> obstacles = NavMesh.Carver.Obstacles;
				for (int i = 0; i < obstacles.Count; i++)
				{
					if (obstacles[i].carving && obstacles[i].isActiveAndEnabled)
					{
						return true;
					}
				}

				return false;
			}
		}

		private static List<(SceneNavMesh, NavMeshData, NavSurface)> Register(IReadOnlyList<SceneNavMesh> meshes, NavMeshWorld world, bool initialCuts = false)
		{
			var surfaces = new List<(SceneNavMesh, NavMeshData, NavSurface)>();
			foreach (SceneNavMesh entry in meshes)
			{
				if (entry?.Data == null || entry.Data.IsEmpty)
				{
					surfaces.Add((entry, entry?.Data, null));
					continue;
				}

				NavSurface surface = world.AddSurface(null, entry.Data, entry.AgentTypeId, Matrix4.CreateFromQuaternion(entry.Rotation), initialCuts);
				surfaces.Add((entry, surface.Data, surface));
			}

			return surfaces;
		}

		private static bool Matches(SceneNavMeshAsset asset, List<(SceneNavMesh entry, NavMeshData data, NavSurface surface)> current)
		{
			if (current == null)
			{
				return asset == null;
			}

			if (asset == null || asset.NavMeshes.Count != current.Count)
			{
				return false;
			}

			for (int i = 0; i < current.Count; i++)
			{
				SceneNavMesh entry = asset.NavMeshes[i];
				if (!ReferenceEquals(entry, current[i].entry) || !ReferenceEquals(entry?.Data, current[i].data))
				{
					return false;
				}
			}

			return true;
		}

		private static bool Included(GameObject go, SceneNavigationSettings settings)
		{
			return go != null && go.activeInHierarchy && (go.hideFlags & HideFlags.DontSave) == 0 && (settings.IncludeLayers.value & (1 << go.layer)) != 0;
		}

		private static bool IsAgentOrObstacle(GameObject go)
		{
			foreach (Behaviour component in go.Components)
			{
				// Only one that is on: a switched-off obstacle carves nothing, so its object's colliders are the bake's again.
				if ((component is NavMeshAgent || component is NavMeshObstacle) && component.enabled)
				{
					return true;
				}
			}

			return false;
		}

		/// <summary>The nearest NavMesh Modifier that applies to an object for an agent type (Unity's rule), or null.</summary>
		private static NavMeshModifier ModifierOf(GameObject go, int agentTypeId)
		{
			for (Transform t = go.transform; t != null; t = t.parent)
			{
				NavMeshModifier modifier = t.gameObject.GetComponent<NavMeshModifier>();
				if (modifier == null || !modifier.enabled || (t != go.transform && !modifier.applyToChildren) || !modifier.AffectsAgentType(agentTypeId))
				{
					continue;
				}

				return modifier;
			}

			return null;
		}

		private static void CollectRenderers(Scene scene, SceneNavigationSettings settings, int agentTypeId, in Matrix4 worldToSurface, List<NavMeshBuildSource> sources, ref Vector3 min, ref Vector3 max)
		{
			foreach (GameObject go in scene.GameObjects)
			{
				if (!Included(go, settings))
				{
					continue;
				}

				MeshRenderer renderer = go.GetComponent<MeshRenderer>();
				if (renderer == null || !renderer.enabled || renderer.Mesh == null || IsAgentOrObstacle(go))
				{
					continue;
				}

				int area = settings.DefaultArea;
				NavMeshModifier modifier = ModifierOf(go, agentTypeId);
				if (modifier != null && modifier.ignoreFromBuild)
				{
					continue;
				}

				if (modifier != null && modifier.overrideArea)
				{
					area = modifier.area;
				}

				Matrix4 toSurface = renderer.transform.LocalToWorld * worldToSurface;
				Vector3[] vertices = renderer.Mesh.GetTrianglePositions();
				sources.Add(new NavMeshBuildSource { Vertices = vertices, Transform = toSurface, Area = area, Owner = go });
				foreach (Vector3 v in vertices)
				{
					Vector3 p = Vector3.TransformPosition(v, toSurface);
					min = Vector3.ComponentMin(min, p);
					max = Vector3.ComponentMax(max, p);
				}
			}
		}

		private static void CollectColliders(Scene scene, SceneNavigationSettings settings, int agentTypeId, NavMeshBuildSettings build, in Matrix4 worldToSurface, List<NavMeshAreaVolume> volumes, ref Vector3 min, ref Vector3 max)
		{
			float cell = build.CellSize;
			float margin = NavMeshShapes.CoverMargin(cell);
			float tolerance = cell * 0.25f;
			float depth = Math.Max(10f, build.AgentHeight * 4f);
			var shapes = new List<PhysicsShape2D>();
			var vertices = new List<Vector2>();
			Vector2 lo = new Vector2(min.X, min.Z);
			Vector2 hi = new Vector2(max.X, max.Z);
			foreach (GameObject go in scene.GameObjects)
			{
				if (!Included(go, settings) || IsAgentOrObstacle(go))
				{
					continue;
				}

				NavMeshModifier modifier = null;
				bool modifierLooked = false;
				foreach (Behaviour component in go.Components)
				{
					if (component is not Collider2D collider || !collider.enabled)
					{
						continue;
					}

					if (!modifierLooked)
					{
						modifier = ModifierOf(go, agentTypeId);
						modifierLooked = true;
					}

					if (modifier != null && modifier.ignoreFromBuild)
					{
						break;
					}

					// A trigger counts only when a modifier gives it an area: Not Walkable cuts it out (a zone agents keep out of),
					// any other marks it.
					bool overridden = modifier != null && modifier.overrideArea;
					bool areaOnly = overridden && modifier.area != NavMeshArea.NotWalkable;
					if ((collider.isTrigger && !overridden) || Moves(go))
					{
						continue;
					}

					shapes.Clear();
					vertices.Clear();
					collider.GetWorldShapes(shapes, vertices);
					int area = areaOnly ? modifier.area : NavMeshArea.NotWalkable;
					AddShapes(shapes, vertices, areaOnly ? 0f : margin, tolerance, depth, area, !areaOnly, volumes, ref lo, ref hi);
				}
			}

			min.X = lo.X;
			min.Z = lo.Y;
			max.X = hi.X;
			max.Z = hi.Y;
		}

		/// <summary>
		///     The convex outline round the footprints of what the scene holds (<paramref name="volumes" />' first
		///     <paramref name="count" />) widened by <paramref name="padding" />, its corners rounded (chords within
		///     <paramref name="tolerance" /> of the arcs), and round every enabled NavMesh Bounds Volume as it stands:
		///     counter-clockwise in the surface's x and z; null when there is nothing to wrap.
		/// </summary>
		private static Vector2[] Outline(Scene scene, List<NavMeshAreaVolume> volumes, int count, List<Vector2> standing, float padding, in Matrix4 worldToSurface, float tolerance)
		{
			var points = new List<Vector2>(standing);
			for (int i = 0; i < count; i++)
			{
				points.AddRange(volumes[i].Polygon);
			}

			var outline = new List<Vector2>();
			if (points.Count > 0)
			{
				outline.AddRange(NavMeshShapes.Rounded(NavMeshShapes.ConvexHull(points), padding, tolerance));
			}

			foreach (NavMeshBoundsVolume volume in scene.FindObjectsOfType<NavMeshBoundsVolume>())
			{
				if (volume.enabled && volume.gameObject.activeInHierarchy)
				{
					volume.AddCorners(worldToSurface, outline);
				}
			}

			if (outline.Count < 3)
			{
				return null;
			}

			List<Vector2> hull = NavMeshShapes.ConvexHull(outline);
			return hull.Count >= 3 ? hull.ToArray() : null;
		}

		/// <summary>A convex polygon (counter-clockwise in x and z) as triangles facing up (y), on y = 0.</summary>
		private static Vector3[] Fan(Vector2[] polygon)
		{
			var vertices = new Vector3[(polygon.Length - 2) * 3];
			for (int i = 1; i + 1 < polygon.Length; i++)
			{
				int at = (i - 1) * 3;
				// Counter-clockwise seen with x right and z up is clockwise seen from above (+y): the winding facing up.
				vertices[at] = new Vector3(polygon[0].X, 0f, polygon[0].Y);
				vertices[at + 1] = new Vector3(polygon[i + 1].X, 0f, polygon[i + 1].Y);
				vertices[at + 2] = new Vector3(polygon[i].X, 0f, polygon[i].Y);
			}

			return vertices;
		}

		/// <summary>An object whose rigidbody moves it (dynamic or kinematic, simulated) is no obstacle for a bake.</summary>
		private static bool Moves(GameObject go)
		{
			Rigidbody2D body = go.GetComponentInParent<Rigidbody2D>();
			return body != null && body.enabled && body.simulated && body.bodyType != RigidbodyType2D.Static;
		}

		/// <summary>A collider's shapes (plane coordinates: the surface's x and z) as convex volumes.</summary>
		private static void AddShapes(List<PhysicsShape2D> shapes, List<Vector2> vertices, float margin, float tolerance, float depth, int area, bool obstacle, List<NavMeshAreaVolume> volumes, ref Vector2 lo, ref Vector2 hi)
		{
			var hullPoints = new List<Vector2>(8);
			for (int s = 0; s < shapes.Count; s++)
			{
				PhysicsShape2D shape = shapes[s];
				if (shape.shapeType == PhysicsShapeType2D.Edge || (shape.shapeType == PhysicsShapeType2D.Capsule && IsChained(shapes, vertices, s)))
				{
					// A run of joined segments (an edge collider's chain, or its thick segments).
					int end = s;
					while (end + 1 < shapes.Count && shapes[end + 1].shapeType == shape.shapeType && Joined(vertices, shapes[end], shapes[end + 1]))
					{
						end++;
					}

					AddRun(shapes, vertices, s, end, margin, tolerance, depth, area, obstacle, volumes, ref lo, ref hi);
					s = end;
					continue;
				}

				hullPoints.Clear();
				for (int v = 0; v < shape.vertexCount; v++)
				{
					hullPoints.Add(vertices[shape.vertexStartIndex + v]);
				}

				AddConvex(NavMeshShapes.ConvexHull(hullPoints), shape.radius + margin, tolerance, depth, area, obstacle, volumes, ref lo, ref hi);
			}
		}

		private static bool IsChained(List<PhysicsShape2D> shapes, List<Vector2> vertices, int index)
		{
			return (index + 1 < shapes.Count && shapes[index + 1].shapeType == PhysicsShapeType2D.Capsule && Joined(vertices, shapes[index], shapes[index + 1]))
			       || (index > 0 && shapes[index - 1].shapeType == PhysicsShapeType2D.Capsule && Joined(vertices, shapes[index - 1], shapes[index]));
		}

		private static bool Joined(List<Vector2> vertices, PhysicsShape2D a, PhysicsShape2D b)
		{
			return a.vertexCount == 2 && b.vertexCount == 2 && (vertices[a.vertexStartIndex + 1] - vertices[b.vertexStartIndex]).LengthSquared < 1e-6f;
		}

		/// <summary>
		///     Segments joined end to end: each a capsule as wide as the edge (at least a voxel's cover); a closed run that
		///     goes counter-clockwise is an outline facing out, and what it encloses is filled.
		/// </summary>
		private static void AddRun(List<PhysicsShape2D> shapes, List<Vector2> vertices, int first, int last, float margin, float tolerance, float depth, int area, bool obstacle, List<NavMeshAreaVolume> volumes, ref Vector2 lo, ref Vector2 hi)
		{
			var outline = new List<Vector2>(last - first + 2);
			for (int s = first; s <= last; s++)
			{
				PhysicsShape2D shape = shapes[s];
				Vector2 a = vertices[shape.vertexStartIndex];
				Vector2 b = vertices[shape.vertexStartIndex + 1];
				if (s == first)
				{
					outline.Add(a);
				}

				outline.Add(b);
				float width = shape.radius + (obstacle ? Math.Max(margin, 1e-3f) : margin);
				AddConvex(new List<Vector2> { a, b }, width, tolerance, depth, area, obstacle, volumes, ref lo, ref hi);
			}

			bool closed = outline.Count >= 4 && (outline[outline.Count - 1] - outline[0]).LengthSquared < 1e-6f;
			if (!closed)
			{
				return;
			}

			outline.RemoveAt(outline.Count - 1);
			if (NavMeshShapes.SignedArea2(outline) <= 0f)
			{
				return;
			}

			foreach (Vector2[] triangle in NavMeshShapes.Triangulate(outline))
			{
				AddConvex(new List<Vector2>(triangle), margin, tolerance, depth, area, obstacle, volumes, ref lo, ref hi);
			}
		}

		private static void AddConvex(List<Vector2> hull, float radius, float tolerance, float depth, int area, bool obstacle, List<NavMeshAreaVolume> volumes, ref Vector2 lo, ref Vector2 hi)
		{
			if (hull.Count >= 3)
			{
				// Counter-clockwise for the rounding (a triangle of a fill may come either way).
				if (NavMeshShapes.SignedArea2(hull) < 0f)
				{
					hull.Reverse();
				}
			}

			Vector2[] polygon = NavMeshShapes.Rounded(hull, radius, tolerance);
			if (polygon.Length < 3)
			{
				return;
			}

			NavMeshShapes.Extend(polygon, ref lo, ref hi);
			volumes.Add(new NavMeshAreaVolume { Polygon = polygon, MinY = -depth, MaxY = depth, Area = area, Obstacle = obstacle });
		}

		/// <summary>
		///     A collider's footprint as a bake cuts it: convex polygons in the simulation plane's coordinates (the scene
		///     surface's x and z), widened by <paramref name="margin" />, round shapes within <paramref name="tolerance" />.
		/// </summary>
		internal static void Footprint(Collider2D collider, float margin, float tolerance, List<Vector2[]> into)
		{
			var shapes = new List<PhysicsShape2D>();
			var vertices = new List<Vector2>();
			collider.GetWorldShapes(shapes, vertices);
			var volumes = new List<NavMeshAreaVolume>();
			Vector2 lo = new Vector2(float.MaxValue);
			Vector2 hi = new Vector2(float.MinValue);
			AddShapes(shapes, vertices, margin, tolerance, NavMeshObstacle.FootprintDepth, NavMeshArea.NotWalkable, true, volumes, ref lo, ref hi);
			foreach (NavMeshAreaVolume volume in volumes)
			{
				into.Add(volume.Polygon);
			}
		}

		/// <summary>
		///     The footprints of the enabled carving obstacles on included layers (<paramref name="points" />, the surface's x
		///     and z): what the bake wraps with the rest of the level, without cutting it.
		/// </summary>
		private static void CollectCarvingObstacles(Scene scene, SceneNavigationSettings settings, NavMeshBuildSettings build, in Matrix4 worldToSurface, bool plane, List<Vector2> points, ref Vector3 min, ref Vector3 max)
		{
			float cell = build.CellSize;
			PlaneBasis basis = PlaneBasis.Current;
			var footprint = new List<Vector2[]>();
			var corners = new List<Vector3>();
			foreach (NavMeshObstacle obstacle in scene.FindObjectsOfType<NavMeshObstacle>())
			{
				if (!obstacle.enabled || !obstacle.carving || !Included(obstacle.gameObject, settings))
				{
					continue;
				}

				corners.Clear();
				Vector3 origin = obstacle.transform.position;
				if (obstacle.shape == NavMeshObstacleShape.Colliders)
				{
					footprint.Clear();
					foreach (Collider2D collider in obstacle.GetComponents<Collider2D>())
					{
						if (collider != null && collider.enabled && !collider.isTrigger)
						{
							Footprint(collider, NavMeshShapes.CoverMargin(cell), cell * 0.25f, footprint);
						}
					}

					foreach (Vector2[] polygon in footprint)
					{
						foreach (Vector2 p in polygon)
						{
							corners.Add(basis.FromPlane(p, origin));
						}
					}
				}
				else
				{
					obstacle.GetWorldShape(out Vector3 center, out Vector2 ax, out Vector2 az, out Vector3 half, out float radius);
					if (obstacle.shape == NavMeshObstacleShape.Capsule)
					{
						for (int i = 0; i < 32; i++)
						{
							float angle = i * MathF.PI * 2f / 32f;
							// 1 / cos(pi / n) larger, so the polygon holds the circle.
							float r = radius / MathF.Cos(MathF.PI / 32f);
							corners.Add(center + new Vector3(MathF.Cos(angle) * r, 0f, MathF.Sin(angle) * r));
						}
					}
					else
					{
						Vector3 ex = new Vector3(ax.X, 0f, ax.Y) * half.X;
						Vector3 ez = new Vector3(az.X, 0f, az.Y) * half.Z;
						corners.Add(center - ex - ez);
						corners.Add(center + ex - ez);
						corners.Add(center + ex + ez);
						corners.Add(center - ex + ez);
					}
				}

				var flat = new List<Vector2>(corners.Count);
				float y = 0f;
				foreach (Vector3 corner in corners)
				{
					Vector3 p = Vector3.TransformPosition(corner, worldToSurface);
					flat.Add(new Vector2(p.X, p.Z));
					y = p.Y;
				}

				// Widened by the voxels' cover as the colliders' footprints are (the Colliders shape's already is).
				IReadOnlyList<Vector2> footprintPoints = obstacle.shape == NavMeshObstacleShape.Colliders || flat.Count < 3
					? flat
					: NavMeshShapes.Rounded(NavMeshShapes.ConvexHull(flat), NavMeshShapes.CoverMargin(cell), cell * 0.25f);
				foreach (Vector2 p in footprintPoints)
				{
					points.Add(p);
					min = Vector3.ComponentMin(min, new Vector3(p.X, plane ? 0f : y, p.Y));
					max = Vector3.ComponentMax(max, new Vector3(p.X, plane ? 0f : y, p.Y));
				}
			}
		}

		private static void CollectBakeObstacles(Scene scene, SceneNavigationSettings settings, int agentTypeId, NavMeshBuildSettings build, in Matrix4 worldToSurface, bool plane, List<NavMeshAreaVolume> volumes, ref Vector3 min, ref Vector3 max)
		{
			float cell = build.CellSize;
			float depth = Math.Max(10f, build.AgentHeight * 4f);
			foreach (NavMeshBakeObstacle obstacle in scene.FindObjectsOfType<NavMeshBakeObstacle>())
			{
				// Layers do not apply: a bake obstacle is there for the bake alone.
				if (!obstacle.enabled || !obstacle.gameObject.activeInHierarchy || !obstacle.Affects(agentTypeId))
				{
					continue;
				}

				if (obstacle.GetFootprint(worldToSurface, NavMeshShapes.CoverMargin(cell), cell * 0.25f, plane, -depth, depth, out NavMeshAreaVolume volume))
				{
					volumes.Add(volume);
					foreach (Vector2 p in volume.Polygon)
					{
						min = Vector3.ComponentMin(min, new Vector3(p.X, plane ? 0f : volume.MinY, p.Y));
						max = Vector3.ComponentMax(max, new Vector3(p.X, plane ? 0f : volume.MaxY, p.Y));
					}
				}
			}
		}

		/// <summary>Area volumes; on the simulation plane their outline marks the plane whatever their height.</summary>
		private static void CollectModifierVolumes(Scene scene, int agentTypeId, in Matrix4 worldToSurface, bool plane, float depth, List<NavMeshAreaVolume> volumes)
		{
			foreach (NavMeshModifierVolume volume in scene.FindObjectsOfType<NavMeshModifierVolume>())
			{
				if (volume.enabled && volume.gameObject.activeInHierarchy && volume.AffectsAgentType(agentTypeId)
				    && volume.TryGetLocalVolume(worldToSurface, out NavMeshAreaVolume local))
				{
					if (plane)
					{
						local.MinY = -depth;
						local.MaxY = depth;
					}

					volumes.Add(local);
				}
			}
		}

		#endregion
	}
}
