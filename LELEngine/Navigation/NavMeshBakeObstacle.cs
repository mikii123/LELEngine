using System;
using System.Collections.Generic;
using LELEngine.Mathematics;

namespace LELEngine.Navigation
{
	/// <summary>
	///     An obstacle only navmesh bakes see: its box, cylinder or capsule (<see cref="NavMeshVolumeShape" />) is cut out
	///     of the navmesh, with the agent's radius kept off it as off solid geometry, and nothing else happens. No collider,
	///     no carving while the game runs, no cost at all outside a bake: for places agents should keep away from that
	///     physics does not block (the space in front of a gate, a lane kept clear). A scene's bake
	///     (<see cref="SceneNavigation" />) and a <see cref="NavMeshSurface" /> both read it; with the Physics Colliders
	///     geometry its outline seen along the simulation plane's normal cuts the plane whatever its height. The shape turns
	///     and scales with the object.
	/// </summary>
	[ExecuteAlways]
	[InspectorColor(InspectorColorKind.Navigation)]
	public sealed class NavMeshBakeObstacle : Behaviour
	{
		#region PublicFields

		[Tooltip("Box; Cylinder: along the object's Y axis, flat ends; Capsule: along the object's X axis, round ends.")]
		public NavMeshVolumeShape shape = NavMeshVolumeShape.Box;

		[Tooltip("Center of the shape in the object's local space.")]
		public Vector3 center;

		[Tooltip("Box size in local space.")]
		[ShowIf(nameof(shape), NavMeshVolumeShape.Box)]
		public Vector3 size = Vector3.One;

		[Tooltip("Radius in local space (Cylinder: scaled by the larger of the object's X and Z scales; Capsule: of its Y and Z).")]
		[HideIf(nameof(shape), NavMeshVolumeShape.Box)]
		public float radius = 0.5f;

		[Tooltip("Cylinder height along the object's Y axis, in local space.")]
		[ShowIf(nameof(shape), NavMeshVolumeShape.Cylinder)]
		public float height = 2f;

		[Tooltip("Capsule length along the object's X axis, the round ends included, in local space (at least twice the radius: a sphere).")]
		[ShowIf(nameof(shape), NavMeshVolumeShape.Capsule)]
		public float length = 2f;

		[Tooltip("The agent type it is cut out for (Project Settings > Navigation), or every agent type.")]
		[NavAgentType("All Agent Types")]
		public int affectedAgentTypeId = -1;

		/// <summary>The enabled bake obstacles of every loaded scene (edit mode too: the scene view draws them).</summary>
		public static IReadOnlyList<NavMeshBakeObstacle> All => all;

		#endregion

		#region PrivateFields

		private static readonly List<NavMeshBakeObstacle> all = new List<NavMeshBakeObstacle>();

		#endregion

		#region UnityMethods

		public override void OnEnable()
		{
			if (!all.Contains(this))
			{
				all.Add(this);
			}
		}

		public override void OnDisable()
		{
			all.Remove(this);
		}

		protected internal override void ReleaseResources()
		{
			all.Remove(this);
		}

		/// <summary>Added in the editor: the shapes fit the object's mesh, if it has one.</summary>
		public override void Reset()
		{
			Mesh mesh = GetComponent<MeshRenderer>()?.Mesh;
			if (mesh == null)
			{
				return;
			}

			Vector3 min = mesh.BoundsMin;
			Vector3 max = mesh.BoundsMax;
			center = (min + max) * 0.5f;
			size = max - min;
			radius = Math.Max(size.X, size.Z) * 0.5f;
			height = size.Y;
			length = size.X;
		}

		#endregion

		#region PublicMethods

		/// <summary>True when it is cut out of the navmesh of <paramref name="agentTypeId" />.</summary>
		public bool Affects(int agentTypeId)
		{
			return affectedAgentTypeId < 0 || affectedAgentTypeId == agentTypeId;
		}

		#endregion

		#region InternalMethods

		/// <summary>
		///     Its footprint in a surface's space as an obstacle volume: the shape's outline seen from the surface's up,
		///     widened by <paramref name="margin" />; its height range, or <paramref name="minY" />..<paramref name="maxY" />
		///     when <paramref name="throughPlane" /> (it cuts the plane whatever its height). False when it has no area.
		/// </summary>
		internal bool GetFootprint(in Matrix4 worldToSurface, float margin, float tolerance, bool throughPlane, float minY, float maxY, out NavMeshAreaVolume volume)
		{
			volume = default;
			if (transform == null
			    || !NavMeshVolumeGeometry.Footprint(transform, shape, center, size, radius, height, length, worldToSurface, margin, tolerance, out Vector2[] polygon, out float low, out float high))
			{
				return false;
			}

			volume = new NavMeshAreaVolume
			{
				Polygon = polygon,
				MinY = throughPlane ? minY : low,
				MaxY = throughPlane ? maxY : high,
				Area = NavMeshArea.NotWalkable,
				Obstacle = true
			};
			return true;
		}

		#endregion
	}
}
