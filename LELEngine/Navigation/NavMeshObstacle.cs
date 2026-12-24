using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using LELEngine.Navigation.Builder;
using LELEngine.Mathematics;

namespace LELEngine.Navigation
{
	public enum NavMeshObstacleShape
	{
		/// <summary>An upright cylinder (Unity's name).</summary>
		Capsule,
		Box,

		/// <summary>
		///     The footprint of the enabled solid 2D colliders on the obstacle's object, exactly as a scene bake with
		///     Physics Colliders cuts them (polygons, circles, capsules, edges; a closed counter-clockwise outline filled).
		/// </summary>
		Colliders
	}

	/// <summary>
	///     A moving or temporary obstacle (Unity's NavMeshObstacle). Agents steer around it; with <see cref="carving" />
	///     it also cuts a hole into the navmesh (rebuilding the touched tiles in the background), so paths go around
	///     it. By default a moving obstacle stops carving until it has stood still for <see cref="carvingTimeToStationary" />.
	///     Obstacles that start with a playing scene are carved before its first frame (<see cref="NavMesh" />); a scene
	///     bake leaves a carving obstacle's footprint uncut and wraps it in the baked reach (it is part of the level).
	/// </summary>
	[ExecuteAlways]
	[InspectorColor(InspectorColorKind.Navigation)]
	public sealed class NavMeshObstacle : Behaviour
	{
		#region PublicFields

		/// <summary>How far the <see cref="NavMeshObstacleShape.Colliders" /> footprint reaches off the simulation plane, either side.</summary>
		public const float FootprintDepth = 10f;

		[Tooltip("Colliders: the footprint of the solid 2D colliders on this object, as a scene bake cuts them (read when it begins to carve).")]
		public NavMeshObstacleShape shape = NavMeshObstacleShape.Box;

		[Tooltip("Center of the shape in the object's local space.")] [HideIf(nameof(shape), NavMeshObstacleShape.Colliders)]
		public Vector3 center;

		[Tooltip("Box size in local space.")] [ShowIf(nameof(shape), NavMeshObstacleShape.Box)]
		public Vector3 size = Vector3.One;

		[Tooltip("Capsule radius in local space.")] [ShowIf(nameof(shape), NavMeshObstacleShape.Capsule)]
		public float radius = 0.5f;

		[Tooltip("Capsule height in local space.")] [ShowIf(nameof(shape), NavMeshObstacleShape.Capsule)]
		public float height = 2f;

		[Header("Carving")]
		[Tooltip("Cut the obstacle out of the navmesh (paths go around; agents cannot enter).")]
		public bool carving = true;

		[Tooltip("Carve only after the obstacle stood still for a while; a moving obstacle is avoided dynamically.")]
		public bool carveOnlyStationary = true;

		[Tooltip("Distance the shape must move (translation, rotation or scale) before the hole is carved again; 0 re-carves on any change.")]
		public float carvingMoveThreshold = 0.1f;

		[Tooltip("Seconds without movement before a moving obstacle carves again.")]
		public float carvingTimeToStationary = 0.5f;

		/// <summary>The obstacle currently carves a hole into the navmesh.</summary>
		public bool IsCarving => Carved;

		#endregion

		#region InternalFields

		internal bool Registered;
		internal Vector3 CarvedPosition;
		internal Quaternion CarvedRotation;
		internal Vector3 CarvedScale;
		internal bool Carved;
		internal float StationaryTime;
		internal Vector3 LastPosition;
		internal Quaternion LastRotation;
		internal Vector3 LastScale;
		internal bool ShapeChanged;
		internal Vector3 CarvedMin;
		internal Vector3 CarvedMax;

		// The box or cylinder carved, in world space, as it stood when it began to carve (GetWorldShape then).
		internal Vector3 CarvedCenter;
		internal Vector2 CarvedAxisX;
		internal Vector2 CarvedAxisZ;
		internal Vector3 CarvedHalfExtents;
		internal float CarvedRadius;

		/// <summary>The <see cref="NavMeshObstacleShape.Colliders" /> footprint carved: convex polygons in the simulation plane's coordinates.</summary>
		internal readonly List<Vector2[]> CarvedFootprint = new List<Vector2[]>();

		/// <summary>Where the obstacle's object stood when <see cref="CarvedFootprint" /> was read (the plane's offset of the footprint).</summary>
		internal Vector3 FootprintOrigin;

		/// <summary>How far <see cref="CarvedFootprint" /> reaches from <see cref="FootprintOrigin" /> (world units): its moves are measured by it.</summary>
		internal float FootprintReach;

		/// <summary>The obstacle has not moved since it was registered (a scene's start carves it at once: <see cref="NavMeshCarver.Settle" />).</summary>
		internal bool NeverMoved;

		#endregion

		#region UnityMethods

		public override void OnEnable()
		{
			if (!Registered)
			{
				Registered = true;
				NavMesh.Carver.Add(this);
			}
		}

		public override void OnDisable()
		{
			if (Registered)
			{
				Registered = false;
				NavMesh.Carver.Remove(this);
			}
		}

		protected internal override void ReleaseResources()
		{
			if (Registered)
			{
				Registered = false;
				NavMesh.Carver.Remove(this);
			}
		}

		/// <summary>Shape fields changed: the carved hole is rebuilt.</summary>
		public override void OnValidate()
		{
			ShapeChanged = true;
		}

		/// <summary>Added in the editor: the shape fits the meshes of the object and its children (a LOD group's levels), as a bounds volume's does.</summary>
		public override void Reset()
		{
			Vector3 min = new Vector3(float.MaxValue);
			Vector3 max = new Vector3(float.MinValue);
			foreach (MeshRenderer renderer in GetComponentsInChildren<MeshRenderer>())
			{
				Mesh mesh = renderer.Mesh;
				if (mesh == null)
				{
					continue;
				}

				Vector3 lo = mesh.BoundsMin;
				Vector3 hi = mesh.BoundsMax;
				for (int i = 0; i < 8; i++)
				{
					Vector3 corner = new Vector3((i & 1) != 0 ? hi.X : lo.X, (i & 2) != 0 ? hi.Y : lo.Y, (i & 4) != 0 ? hi.Z : lo.Z);
					Vector3 local = transform.InverseTransformPoint(renderer.transform.TransformPoint(corner));
					min = Vector3.ComponentMin(min, local);
					max = Vector3.ComponentMax(max, local);
				}
			}

			if (min.X > max.X)
			{
				return;
			}

			center = (min + max) * 0.5f;
			size = max - min;
			radius = Math.Max(size.X, size.Z) * 0.5f;
			height = size.Y;
			ShapeChanged = true;
		}

		#endregion

		#region PublicMethods

		/// <summary>
		///     World-space footprint of the obstacle (yaw-aligned; pitch and roll are ignored). For
		///     <see cref="NavMeshObstacleShape.Colliders" /> the box along the world's axes round its colliders' footprint.
		/// </summary>
		public void GetWorldShape(out Vector3 worldCenter, out Vector2 axisX, out Vector2 axisZ, out Vector3 halfExtents, out float worldRadius)
		{
			Transform t = transform;
			if (shape == NavMeshObstacleShape.Colliders)
			{
				// While it carves: the footprint carved (read once), else as it is now.
				bool carved = Carved && CarvedFootprint.Count > 0;
				GetFootprintBounds(carved ? FootprintOrigin : t.position, carved ? CarvedFootprint : ReadFootprint(), out Vector3 min, out Vector3 max);
				worldCenter = (min + max) * 0.5f;
				halfExtents = (max - min) * 0.5f;
				axisX = Vector2.UnitX;
				axisZ = Vector2.UnitY;
				worldRadius = Math.Max(halfExtents.X, halfExtents.Z);
				return;
			}

			Vector3 scale = t.lossyScale;
			worldCenter = t.TransformPoint(center);
			Vector3 right = t.right;
			Vector3 forward = t.forward;
			axisX = new Vector2(right.X, right.Z);
			axisZ = new Vector2(forward.X, forward.Z);
			if (axisX.LengthSquared < 1e-8f) axisX = Vector2.UnitX;
			if (axisZ.LengthSquared < 1e-8f) axisZ = Vector2.UnitY;
			axisX.Normalize();
			axisZ.Normalize();
			if (shape == NavMeshObstacleShape.Box)
			{
				halfExtents = new Vector3(Math.Abs(size.X * scale.X), Math.Abs(size.Y * scale.Y), Math.Abs(size.Z * scale.Z)) * 0.5f;
				worldRadius = Math.Max(halfExtents.X, halfExtents.Z);
			}
			else
			{
				worldRadius = radius * Math.Max(Math.Abs(scale.X), Math.Abs(scale.Z));
				halfExtents = new Vector3(worldRadius, Math.Max(height * Math.Abs(scale.Y), worldRadius * 2f) * 0.5f, worldRadius);
			}
		}

		/// <summary>
		///     The <see cref="NavMeshObstacleShape.Colliders" /> footprint as it is now: the enabled solid 2D colliders on the
		///     object as convex polygons in the simulation plane's coordinates, the way a scene bake cuts them (no widening).
		/// </summary>
		public List<Vector2[]> ReadFootprint()
		{
			var polygons = new List<Vector2[]>();
			foreach (Collider2D collider in GetComponents<Collider2D>())
			{
				if (collider != null && collider.enabled && !collider.isTrigger)
				{
					SceneNavigation.Footprint(collider, 0f, 0.05f, polygons);
				}
			}

			return polygons;
		}

		/// <summary>World-space bounds of a footprint read at <paramref name="origin" /> (<see cref="FootprintDepth" /> off the plane either side).</summary>
		internal static void GetFootprintBounds(Vector3 origin, List<Vector2[]> footprint, out Vector3 min, out Vector3 max)
		{
			min = new Vector3(float.MaxValue);
			max = new Vector3(float.MinValue);
			PlaneBasis basis = PlaneBasis.Current;
			Vector3 depth = basis.Normal * FootprintDepth;
			foreach (Vector2[] polygon in footprint)
			{
				foreach (Vector2 point in polygon)
				{
					Vector3 world = basis.FromPlane(point, origin);
					min = Vector3.ComponentMin(min, Vector3.ComponentMin(world - depth, world + depth));
					max = Vector3.ComponentMax(max, Vector3.ComponentMax(world - depth, world + depth));
				}
			}

			if (min.X > max.X)
			{
				min = origin;
				max = origin;
			}
		}

		/// <summary>World-space bounds of the footprint.</summary>
		public void GetWorldBounds(out Vector3 min, out Vector3 max)
		{
			if (shape == NavMeshObstacleShape.Colliders)
			{
				GetFootprintBounds(transform.position, ReadFootprint(), out min, out max);
				return;
			}

			GetWorldShape(out Vector3 c, out Vector2 ax, out Vector2 az, out Vector3 half, out float r);
			float ex = shape == NavMeshObstacleShape.Box ? Math.Abs(ax.X) * half.X + Math.Abs(az.X) * half.Z : r;
			float ez = shape == NavMeshObstacleShape.Box ? Math.Abs(ax.Y) * half.X + Math.Abs(az.Y) * half.Z : r;
			min = new Vector3(c.X - ex, c.Y - half.Y, c.Z - ez);
			max = new Vector3(c.X + ex, c.Y + half.Y, c.Z + ez);
		}

		#endregion
	}

	/// <summary>
	///     Tracks carving obstacles. Both the uncut surface and the scene's initial cuts have baked polygons.
	///     Other layouts rebuild only the affected tiles from the stored layers on a worker thread.
	///     The main thread swaps in the polygons.
	/// </summary>
	internal sealed class NavMeshCarver
	{
		#region PrivateFields

		private readonly NavMeshWorld world;
		private readonly List<NavMeshObstacle> obstacles = new List<NavMeshObstacle>();

		public IReadOnlyList<NavMeshObstacle> Obstacles => obstacles;
		private readonly HashSet<NavTile> dirty = new HashSet<NavTile>();
		private readonly List<NavTile> queryTiles = new List<NavTile>();
		private Task<List<(NavTile tile, NavMeshTileData data, bool carved)>> job;
		private int jobWorldVersion;
		private static readonly List<NavMeshObstacle> registry = new List<NavMeshObstacle>();
		private static readonly List<AvoidanceShape> avoidanceShapes = new List<AvoidanceShape>();

		// A non-carving obstacle's world shape as a crowd step's avoidance reads it (GetWorldShape).
		private struct AvoidanceShape
		{
			public Vector3 Center;
			public Vector2 AxisX;
			public Vector2 AxisZ;
			public Vector3 HalfExtents;
			public float Radius;
			public bool IsCircle;
		}

		private struct ObstacleShape
		{
			public Vector3 WorldCenter;
			public Vector2 AxisX;
			public Vector2 AxisZ;
			public Vector3 HalfExtents;
			public float Radius;
			public bool IsCylinder;
			public Vector3 BoundsMin;
			public Vector3 BoundsMax;

			/// <summary>A colliders' footprint (convex polygons in the plane's coordinates, read at <see cref="WorldCenter" />), or null.</summary>
			public Vector2[][] Footprint;
		}

		#endregion

		#region Constructors

		public NavMeshCarver(NavMeshWorld world)
		{
			this.world = world;
		}

		#endregion

		#region PublicMethods

		public void Add(NavMeshObstacle obstacle)
		{
			if (!obstacles.Contains(obstacle))
			{
				obstacles.Add(obstacle);
				registry.Add(obstacle);
				obstacle.Carved = false;
				obstacle.StationaryTime = 0f;
				obstacle.NeverMoved = true;
				obstacle.LastPosition = obstacle.transform.position;
				obstacle.LastRotation = obstacle.transform.rotation;
				obstacle.LastScale = obstacle.transform.lossyScale;
			}
		}

		public void Remove(NavMeshObstacle obstacle)
		{
			if (obstacles.Remove(obstacle))
			{
				registry.Remove(obstacle);
				if (obstacle.Carved)
				{
					MarkCarvedTiles(obstacle);
					obstacle.Carved = false;
				}
			}
		}

		public void Clear()
		{
			obstacles.Clear();
			registry.Clear();
			dirty.Clear();
		}

		/// <summary>A surface was (re)added: tiles under carving obstacles must be carved.</summary>
		public void MarkSurface(NavSurface surface)
		{
			// Check even the cuts whose obstacle never registered (disabled, mined out or moved away).
			foreach (NavMeshInitialCarve cut in surface.Data.InitialCarves)
			{
				if (surface.Tiles[cut.TileIndex].Carved)
				{
					dirty.Add(surface.Tiles[cut.TileIndex]);
				}
			}

			foreach (NavMeshObstacle obstacle in obstacles)
			{
				if (!obstacle.Carved)
				{
					continue;
				}

				MarkTiles(obstacle.CarvedMin, obstacle.CarvedMax, surface);
			}
		}

		/// <summary>
		///     Reads the non-carving (or moving) obstacles' world shapes for a crowd step's avoidance: once a step, not once
		///     an agent (a Colliders obstacle's shape reads its colliders' footprint, which allocates).
		/// </summary>
		public static void ReadAvoidanceObstacles()
		{
			avoidanceShapes.Clear();
			foreach (NavMeshObstacle obstacle in registry)
			{
				if (obstacle.Carved || obstacle.destroyed)
				{
					continue;
				}

				AvoidanceShape shape = default;
				obstacle.GetWorldShape(out shape.Center, out shape.AxisX, out shape.AxisZ, out shape.HalfExtents, out shape.Radius);
				shape.IsCircle = obstacle.shape == NavMeshObstacleShape.Capsule;
				avoidanceShapes.Add(shape);
			}
		}

		/// <summary>The shapes of <see cref="ReadAvoidanceObstacles" /> near a position as circles / boxes for local avoidance.</summary>
		public static void AddAvoidanceObstacles(ObstacleAvoidanceQuery query, in Vector3 position, float range)
		{
			foreach (AvoidanceShape shape in avoidanceShapes)
			{
				Vector3 center = shape.Center;
				Vector3 half = shape.HalfExtents;
				if (Math.Abs(center.Y - position.Y) > half.Y + 2f || NavMath.Dist2D(center, position) > range + shape.Radius)
				{
					continue;
				}

				if (shape.IsCircle)
				{
					query.AddCircle(center, shape.Radius, Vector3.Zero, Vector3.Zero);
				}
				else
				{
					// Box edges as wall segments (counter-clockwise seen from above).
					Vector3 ex = new Vector3(shape.AxisX.X, 0f, shape.AxisX.Y) * half.X;
					Vector3 ez = new Vector3(shape.AxisZ.X, 0f, shape.AxisZ.Y) * half.Z;
					Vector3 c0 = center - ex - ez;
					Vector3 c1 = center + ex - ez;
					Vector3 c2 = center + ex + ez;
					Vector3 c3 = center - ex + ez;
					AddBoxSide(query, position, c0, c1);
					AddBoxSide(query, position, c1, c2);
					AddBoxSide(query, position, c2, c3);
					AddBoxSide(query, position, c3, c0);
				}
			}
		}

		public void Update(float dt, bool playing)
		{
			Step(dt, false);
		}

		/// <summary>
		///     Carves now, blocking, what is due (a playing scene's start: its obstacles are carved before its first frame, so
		///     paths, samples and placements see the holes at once). An obstacle that has not moved since it was registered
		///     counts as standing still whatever <see cref="NavMeshObstacle.carveOnlyStationary" /> says. Only tiles whose
		///     current shapes differ from both baked states need a rebuild.
		/// </summary>
		public (int checkedTiles, int reused, int rebuilt) Settle()
		{
			Step(0f, true);
			int tiles = dirty.Count;
			int reused = 0;
			int rebuilt = 0;
			while (job != null || dirty.Count > 0)
			{
				if (job != null)
				{
					try
					{
						job.Wait();
					}
					catch (AggregateException)
					{
						// Logged by Apply.
					}

					Apply();
				}

				if (dirty.Count > 0)
				{
					// One snapshot for all pending tiles. A fully baked scene starts no job.
					rebuilt += StartJob(int.MaxValue, out int hits);
					reused += hits;
				}
			}

			return (tiles, reused, rebuilt);
		}

		private void Step(float dt, bool settling)
		{
			// Obstacles that moved: their old and new footprints need rebuilding.
			foreach (NavMeshObstacle obstacle in obstacles)
			{
				if (obstacle.destroyed || obstacle.transform == null)
				{
					continue;
				}

				Transform t = obstacle.transform;
				bool moved = Movement(obstacle, obstacle.LastPosition, obstacle.LastRotation, obstacle.LastScale) > obstacle.carvingMoveThreshold;
				if (moved)
				{
					obstacle.LastPosition = t.position;
					obstacle.LastRotation = t.rotation;
					obstacle.LastScale = t.lossyScale;
					obstacle.StationaryTime = 0f;
					obstacle.NeverMoved = false;
				}
				else
				{
					obstacle.StationaryTime += dt;
				}

				bool still = !obstacle.carveOnlyStationary || obstacle.StationaryTime >= obstacle.carvingTimeToStationary || (settling && obstacle.NeverMoved);
				bool shouldCarve = obstacle.carving && obstacle.isActiveAndEnabled && still;
				if (shouldCarve)
				{
					bool changed = !obstacle.Carved || obstacle.ShapeChanged
						|| Movement(obstacle, obstacle.CarvedPosition, obstacle.CarvedRotation, obstacle.CarvedScale) > obstacle.carvingMoveThreshold;
					if (changed)
					{
						if (obstacle.Carved)
						{
							MarkCarvedTiles(obstacle);
						}

						obstacle.CarvedPosition = t.position;
						obstacle.CarvedRotation = t.rotation;
						obstacle.CarvedScale = t.lossyScale;
						obstacle.Carved = true;
						obstacle.ShapeChanged = false;
						if (obstacle.shape == NavMeshObstacleShape.Colliders)
						{
							// The colliders' footprint read once, where it begins to carve.
							ReadFootprint(obstacle);
							NavMeshObstacle.GetFootprintBounds(obstacle.FootprintOrigin, obstacle.CarvedFootprint, out obstacle.CarvedMin, out obstacle.CarvedMax);
						}
						else
						{
							// The shape as it stands now, where it carves from (read again only when it moves or changes).
							obstacle.GetWorldShape(out obstacle.CarvedCenter, out obstacle.CarvedAxisX, out obstacle.CarvedAxisZ, out obstacle.CarvedHalfExtents, out obstacle.CarvedRadius);
							obstacle.GetWorldBounds(out obstacle.CarvedMin, out obstacle.CarvedMax);
						}

						MarkTiles(obstacle.CarvedMin, obstacle.CarvedMax, null);
					}
				}
				else if (obstacle.Carved)
				{
					MarkCarvedTiles(obstacle);
					obstacle.Carved = false;
				}
			}

			if (job != null && job.IsCompleted)
			{
				Apply();
			}

			if (job == null && dirty.Count > 0 && !settling)
			{
				StartJob(NavMesh.CarveTilesPerJob, out _);
			}
		}

		#endregion

		#region PrivateMethods

		// The finished job's tiles swapped in.
		private void Apply()
		{
			List<(NavTile tile, NavMeshTileData data, bool carved)> results = job.IsFaulted ? null : job.Result;
			if (job.IsFaulted)
			{
				Debug.LogException(job.Exception?.GetBaseException() ?? job.Exception);
			}

			job = null;
			if (results == null)
			{
				return;
			}

			foreach ((NavTile tile, NavMeshTileData data, bool carved) in results)
			{
				// The tile may have been replaced or removed meanwhile.
				if (tile.Surface.Tiles.Length > tile.Index && tile.Surface.Tiles[tile.Index] == tile)
				{
					world.ReplaceTile(tile, data, carved);
				}
			}
		}

		// The colliders' footprint as it is now, where the obstacle stands (it carves this until it moves or changes).
		private static void ReadFootprint(NavMeshObstacle obstacle)
		{
			obstacle.CarvedFootprint.Clear();
			obstacle.CarvedFootprint.AddRange(obstacle.ReadFootprint());
			obstacle.FootprintOrigin = obstacle.transform.position;
			Vector2 origin = PlaneBasis.Current.ToPlane(obstacle.FootprintOrigin);
			float reach = 0f;
			foreach (Vector2[] polygon in obstacle.CarvedFootprint)
			{
				foreach (Vector2 point in polygon)
				{
					reach = Math.Max(reach, (point - origin).Length);
				}
			}

			obstacle.FootprintReach = reach;
		}

		private static void AddBoxSide(ObstacleAvoidanceQuery query, in Vector3 position, in Vector3 a, in Vector3 b)
		{
			// Only the sides facing the agent matter (same convention as the navmesh walls).
			if (NavMath.TriArea2D(position, a, b) < 0f)
			{
				query.AddSegment(a, b);
			}
			else
			{
				query.AddSegment(b, a);
			}
		}

		/// <summary>
		///     How far (world units) the obstacle's shape moved since the given transform: translation plus how far its
		///     farthest point travels by the rotation and the scale change. One distance for <see cref="NavMeshObstacle.carvingMoveThreshold" />.
		/// </summary>
		private static float Movement(NavMeshObstacle obstacle, in Vector3 position, in Quaternion rotation, in Vector3 scale)
		{
			Transform t = obstacle.transform;
			Vector3 currentScale = t.lossyScale;
			if (obstacle.shape == NavMeshObstacleShape.Colliders)
			{
				// The footprint's reach from the pivot as it was read (world units).
				float moved = (t.position - position).Length;
				float reach = obstacle.FootprintReach;
				if (t.rotation != rotation)
				{
					float turn = Math.Min(1f, Math.Abs(NavMath.QuaternionDot(t.rotation, rotation)));
					moved += 2f * (float)Math.Acos(turn) * reach;
				}

				if (currentScale != scale)
				{
					float before = Math.Max(Math.Abs(scale.X), Math.Max(Math.Abs(scale.Y), Math.Abs(scale.Z)));
					moved += before > 1e-6f ? (currentScale - scale).Length / before * reach : reach;
				}

				return moved;
			}

			// Local reach of the shape: from the pivot to its farthest point.
			Vector3 extent = obstacle.shape == NavMeshObstacleShape.Box ? obstacle.size * 0.5f : new Vector3(obstacle.radius, obstacle.height * 0.5f, obstacle.radius);
			Vector3 local = new Vector3(Math.Abs(obstacle.center.X), Math.Abs(obstacle.center.Y), Math.Abs(obstacle.center.Z)) + new Vector3(Math.Abs(extent.X), Math.Abs(extent.Y), Math.Abs(extent.Z));
			float distance = (t.position - position).Length;
			Quaternion currentRotation = t.rotation;
			if (currentRotation != rotation)
			{
				// Rotation angle times the reach: the arc the farthest point travels.
				float dot = Math.Min(1f, Math.Abs(NavMath.QuaternionDot(currentRotation, rotation)));
				float maxScale = Math.Max(Math.Abs(currentScale.X), Math.Max(Math.Abs(currentScale.Y), Math.Abs(currentScale.Z)));
				distance += 2f * (float)Math.Acos(dot) * (local * maxScale).Length;
			}

			if (currentScale != scale)
			{
				Vector3 delta = currentScale - scale;
				distance += new Vector3(Math.Abs(delta.X) * local.X, Math.Abs(delta.Y) * local.Y, Math.Abs(delta.Z) * local.Z).Length;
			}

			return distance;
		}

		private void MarkCarvedTiles(NavMeshObstacle obstacle)
		{
			// Bounds of the carved hole (the obstacle may have moved or changed shape since).
			MarkTiles(obstacle.CarvedMin, obstacle.CarvedMax, null);
		}

		private void MarkTiles(in Vector3 min, in Vector3 max, NavSurface only)
		{
			queryTiles.Clear();
			Vector3 pad = new Vector3(1f, 1f, 1f);
			world.QueryTiles(min - pad, max + pad, -1, queryTiles);
			foreach (NavTile tile in queryTiles)
			{
				if ((only == null || tile.Surface == only) && tile.LayerData != null)
				{
					dirty.Add(tile);
				}
			}

			// Empty tiles (fully carved) are not found by bounds: mark every layer of the cells in range.
			foreach (NavSurface surface in world.Surfaces)
			{
				if (surface == null || (only != null && surface != only) || !surface.CellRange(min - pad, max + pad, out int x0, out int y0, out int x1, out int y1))
				{
					continue;
				}

				for (int y = y0; y <= y1; y++)
				{
					for (int x = x0; x <= x1; x++)
					{
						List<int> cell = surface.Cells[surface.CellIndex(x, y)];
						if (cell == null)
						{
							continue;
						}

						foreach (int index in cell)
						{
							NavTile tile = surface.Tiles[index];
							if (tile.LayerData != null)
							{
								dirty.Add(tile);
							}
						}
					}
				}
			}
		}

		// Read components only on the baking thread. The parallel work sees the same surface-local inputs
		// as a runtime rebuild and never registers obstacles or changes the live navigation world.
		internal static void BakeInitialCarves(Scene scene, NavMeshData data, Quaternion rotation)
		{
			var shapes = new List<ObstacleShape>();
			foreach (NavMeshObstacle obstacle in scene.FindObjectsOfType<NavMeshObstacle>())
			{
				if (!obstacle.carving || !obstacle.enabled || !obstacle.gameObject.activeInHierarchy
					|| (obstacle.gameObject.hideFlags & HideFlags.DontSave) != 0)
				{
					continue;
				}

				ObstacleShape shape = default;
				if (obstacle.shape == NavMeshObstacleShape.Colliders)
				{
					shape.WorldCenter = obstacle.transform.position;
					List<Vector2[]> footprint = obstacle.ReadFootprint();
					NavMeshObstacle.GetFootprintBounds(shape.WorldCenter, footprint, out shape.BoundsMin, out shape.BoundsMax);
					shape.Footprint = footprint.ToArray();
				}
				else
				{
					obstacle.GetWorldShape(out shape.WorldCenter, out shape.AxisX, out shape.AxisZ, out shape.HalfExtents, out shape.Radius);
					obstacle.GetWorldBounds(out shape.BoundsMin, out shape.BoundsMax);
					shape.IsCylinder = obstacle.shape == NavMeshObstacleShape.Capsule;
				}

				shapes.Add(shape);
			}

			if (shapes.Count == 0)
			{
				data.InitialCarves = Array.Empty<NavMeshInitialCarve>();
				return;
			}

			Matrix4 matrix = Matrix4.CreateFromQuaternion(rotation);
			var surface = new NavSurface { Data = data, LocalToWorld = matrix, WorldToLocal = matrix.Inverted() };
			var carves = new List<NavMeshInitialCarve>();
			for (int i = 0; i < data.Layers.Length; i++)
			{
				List<CarveShape> local = ShapesFor(surface, data.Layers[i], shapes);
				if (local.Count > 0)
				{
					carves.Add(new NavMeshInitialCarve { TileIndex = i, Shapes = local.ToArray() });
				}
			}

			Parallel.For(0, carves.Count, i =>
			{
				NavMeshInitialCarve carve = carves[i];
				carve.Tile = NavMeshBuilder.RebuildTile(data, data.Layers[carve.TileIndex], carve.Shapes);
			});
			data.InitialCarves = carves.ToArray();
		}

		private static List<CarveShape> ShapesFor(NavSurface surface, NavMeshLayerData layer, List<ObstacleShape> shapes)
		{
			var local = new List<CarveShape>();
			Vector3 tileMin = Vector3.TransformPosition(layer.BoundsMin, surface.LocalToWorld);
			Vector3 tileMax = Vector3.TransformPosition(layer.BoundsMax, surface.LocalToWorld);
			// Up by the agent height too: a shape above the floor still blocks the agents standing on it.
			Vector3 wmin = Vector3.ComponentMin(tileMin, tileMax) - new Vector3(1f);
			Vector3 wmax = Vector3.ComponentMax(tileMin, tileMax) + new Vector3(1f, 1f + surface.Data.Settings.AgentHeight, 1f);
			foreach (ObstacleShape shape in shapes)
			{
				if (!NavMath.OverlapBounds(wmin, wmax, shape.BoundsMin, shape.BoundsMax))
				{
					continue;
				}

				if (shape.Footprint != null)
				{
					AddFootprint(shape, surface, local);
				}
				else
				{
					local.Add(ToLocal(shape, surface));
				}
			}

			return local;
		}

		private int StartJob(int tilesAtMost, out int reused)
		{
			reused = 0;
			// Snapshot the carving shapes in world space and project them into each surface's space.
			var shapes = new List<ObstacleShape>();
			foreach (NavMeshObstacle obstacle in obstacles)
			{
				if (!obstacle.Carved || obstacle.destroyed)
				{
					continue;
				}

				if (obstacle.shape == NavMeshObstacleShape.Colliders)
				{
					// The footprint read when it began to carve.
					shapes.Add(new ObstacleShape { WorldCenter = obstacle.FootprintOrigin, BoundsMin = obstacle.CarvedMin, BoundsMax = obstacle.CarvedMax, Footprint = obstacle.CarvedFootprint.ToArray() });
					continue;
				}

				// The shape taken where it began to carve (its transform is never written: moving it there and back went
				// through world space and left float noise in the local values, more far from the origin, at every job).
				shapes.Add(new ObstacleShape
				{
					WorldCenter = obstacle.CarvedCenter, AxisX = obstacle.CarvedAxisX, AxisZ = obstacle.CarvedAxisZ, HalfExtents = obstacle.CarvedHalfExtents,
					Radius = obstacle.CarvedRadius, IsCylinder = obstacle.shape == NavMeshObstacleShape.Capsule, BoundsMin = obstacle.CarvedMin, BoundsMax = obstacle.CarvedMax
				});
			}

			var batch = new List<NavTile>();
			foreach (NavTile tile in dirty)
			{
				batch.Add(tile);
				if (batch.Count >= tilesAtMost)
				{
					break;
				}
			}

			foreach (NavTile tile in batch)
			{
				dirty.Remove(tile);
			}

			// Tiles no shape touches get their baked data back right away.
			var work = new List<(NavTile tile, List<CarveShape> shapes)>();
			foreach (NavTile tile in batch)
			{
				NavSurface surface = tile.Surface;
				if (surface.Tiles.Length <= tile.Index || surface.Tiles[tile.Index] != tile)
				{
					// The surface was removed meanwhile.
					continue;
				}

				List<CarveShape> local = ShapesFor(surface, tile.LayerData, shapes);
				if (local.Count == 0)
				{
					if (tile.Carved)
					{
						world.ReplaceTile(tile, surface.Data.Tiles[tile.Index], false);
					}

					continue;
				}

				if (tile.InitialCarve != null && tile.InitialCarve.Matches(local))
				{
					NavMeshTileData cut = tile.InitialCarve.Tile;
					if (!tile.Carved || (cut == null ? tile.PolyCount != 0 : tile.Data != cut))
					{
						world.ReplaceTile(tile, cut, true);
					}

					reused++;
					continue;
				}

				work.Add((tile, local));
			}

			if (work.Count == 0)
			{
				return 0;
			}

			jobWorldVersion = world.Version;
			job = Task.Run(() =>
			{
				var results = new (NavTile tile, NavMeshTileData data, bool carved)[work.Count];
				Parallel.For(0, work.Count, i =>
				{
					(NavTile tile, List<CarveShape> local) = work[i];
					NavMeshTileData data = NavMeshBuilder.RebuildTile(tile.Surface.Data, tile.LayerData, local);
					results[i] = (tile, data, true);
				});
				return new List<(NavTile, NavMeshTileData, bool)>(results);
			});
			return work.Count;
		}

		// A colliders' footprint in the surface's space: a convex polygon each, through the depth round the plane.
		private static void AddFootprint(in ObstacleShape shape, NavSurface surface, List<CarveShape> into)
		{
			Matrix4 m = surface.WorldToLocal;
			PlaneBasis basis = PlaneBasis.Current;
			Vector3 origin = Vector3.TransformPosition(shape.WorldCenter, m);
			float half = NavMeshObstacle.FootprintDepth * Vector3.TransformVector(basis.Normal, m).Length;
			foreach (Vector2[] polygon in shape.Footprint)
			{
				if (polygon == null || polygon.Length < 3)
				{
					continue;
				}

				var local = new Vector2[polygon.Length];
				for (int i = 0; i < polygon.Length; i++)
				{
					Vector3 point = Vector3.TransformPosition(basis.FromPlane(polygon[i], shape.WorldCenter), m);
					local[i] = new Vector2(point.X, point.Z);
				}

				into.Add(new CarveShape { IsPolygon = true, Polygon = local, Center = origin, HalfExtents = new Vector3(0f, half, 0f) });
			}
		}

		private static CarveShape ToLocal(in ObstacleShape shape, NavSurface surface)
		{
			Matrix4 m = surface.WorldToLocal;
			Vector3 center = Vector3.TransformPosition(shape.WorldCenter, m);
			Vector3 ax = Vector3.TransformVector(new Vector3(shape.AxisX.X, 0f, shape.AxisX.Y), m);
			Vector3 az = Vector3.TransformVector(new Vector3(shape.AxisZ.X, 0f, shape.AxisZ.Y), m);
			float scaleX = ax.Length;
			float scaleZ = az.Length;
			Vector2 axisX = scaleX > 1e-6f ? new Vector2(ax.X, ax.Z) / scaleX : Vector2.UnitX;
			Vector2 axisZ = scaleZ > 1e-6f ? new Vector2(az.X, az.Z) / scaleZ : Vector2.UnitY;
			if (axisX.LengthSquared > 1e-8f) axisX.Normalize();
			if (axisZ.LengthSquared > 1e-8f) axisZ.Normalize();
			float scaleY = Vector3.TransformVector(Vector3.UnitY, m).Length;
			Vector3 half = new Vector3(shape.HalfExtents.X * scaleX, shape.HalfExtents.Y * scaleY, shape.HalfExtents.Z * scaleZ);
			return new CarveShape
			{
				IsCylinder = shape.IsCylinder,
				Center = center,
				Radius = shape.Radius * Math.Max(scaleX, scaleZ),
				HalfExtents = half,
				AxisX = axisX,
				AxisZ = axisZ
			};
		}

		#endregion
	}
}
