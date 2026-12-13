using System;
using System.Collections.Generic;
using LELEngine.Mathematics;

namespace LELEngine.Navigation
{
	/// <summary>
	///     A box a scene's navmesh bake always reaches (Unreal's NavMesh Bounds Volume): with Auto Bounds the baked area
	///     wraps what the scene holds, widened by Padding, and every enabled bounds volume as it stands (no padding added:
	///     the box is the reach asked for). For places agents must reach that no collider marks (open space round a gate,
	///     a lane, the edge of a map), and inside prefabs: a placed prefab brings its reach with it. No collider, nothing at
	///     runtime, only the scene's bake reads it (layers do not apply); with Auto Bounds off the box of Center and Size is
	///     the whole area. Its footprint counts on the simulation plane whatever its height.
	/// </summary>
	[ExecuteAlways]
	[InspectorColor(InspectorColorKind.Navigation)]
	public sealed class NavMeshBoundsVolume : Behaviour
	{
		#region PublicFields

		[Tooltip("Center of the box in the object's local space.")]
		public Vector3 center;

		[Tooltip("Size of the box in the object's local space (it turns and scales with the object).")]
		public Vector3 size = new Vector3(100f, 10f, 100f);

		/// <summary>The enabled bounds volumes of every loaded scene (edit mode too: the scene view draws them).</summary>
		public static IReadOnlyList<NavMeshBoundsVolume> All => all;

		#endregion

		#region PrivateFields

		private static readonly List<NavMeshBoundsVolume> all = new List<NavMeshBoundsVolume>();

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

		/// <summary>Added in the editor: the box fits the meshes of the object and its children, if it has any.</summary>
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
		}

		#endregion

		#region InternalMethods

		/// <summary>Widens <paramref name="min" />..<paramref name="max" /> (a surface's space) over the box's eight corners.</summary>
		internal void Extend(in Matrix4 worldToSurface, ref Vector3 min, ref Vector3 max)
		{
			if (transform == null)
			{
				return;
			}

			Matrix4 toSurface = transform.LocalToWorld * worldToSurface;
			for (int i = 0; i < 8; i++)
			{
				Vector3 p = Vector3.TransformPosition(Corner(i), toSurface);
				min = Vector3.ComponentMin(min, p);
				max = Vector3.ComponentMax(max, p);
			}
		}

		/// <summary>Adds the box's eight corners, seen along a surface's up (its x and z), to <paramref name="points" />.</summary>
		internal void AddCorners(in Matrix4 worldToSurface, List<Vector2> points)
		{
			if (transform == null)
			{
				return;
			}

			Matrix4 toSurface = transform.LocalToWorld * worldToSurface;
			for (int i = 0; i < 8; i++)
			{
				Vector3 p = Vector3.TransformPosition(Corner(i), toSurface);
				points.Add(new Vector2(p.X, p.Z));
			}
		}

		private Vector3 Corner(int i)
		{
			Vector3 half = new Vector3(Math.Abs(size.X), Math.Abs(size.Y), Math.Abs(size.Z)) * 0.5f;
			return center + new Vector3((i & 1) != 0 ? half.X : -half.X, (i & 2) != 0 ? half.Y : -half.Y, (i & 4) != 0 ? half.Z : -half.Z);
		}

		#endregion
	}
}
