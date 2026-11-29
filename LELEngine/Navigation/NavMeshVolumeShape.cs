using System;
using System.Collections.Generic;
using LELEngine.Mathematics;

namespace LELEngine.Navigation
{
	/// <summary>
	///     The shape of a navigation volume (<see cref="NavMeshBakeObstacle" />, <see cref="NavMeshModifierVolume" />), in
	///     its object's local space: it turns and scales with the object. Files written when Cylinder was called Capsule read
	///     as Cylinder (the same value).
	/// </summary>
	public enum NavMeshVolumeShape
	{
		/// <summary>A cylinder along the object's Y axis (upright when the object is not turned): Radius, Height, flat ends.</summary>
		Cylinder = 0,

		/// <summary>A box of Size.</summary>
		Box = 1,

		/// <summary>A capsule along the object's X axis (lying in the plane when the object is not turned): Radius, Length (the round ends included).</summary>
		Capsule = 2
	}

	/// <summary>A navigation volume's shape in the world and its outline seen from a surface's up.</summary>
	internal static class NavMeshVolumeGeometry
	{
		#region PublicMethods

		/// <summary>
		///     A cylinder in the world: its middle, half its axis (from the middle to the middle of an end: the object's Y,
		///     scaled), the two directions across it (the object's X and Z, unit length) and its radius (scaled by the larger
		///     of the object's X and Z scales).
		/// </summary>
		public static void Cylinder(Transform t, in Vector3 center, float radius, float height, out Vector3 middle, out Vector3 halfAxis, out Vector3 across1, out Vector3 across2, out float worldRadius)
		{
			Vector3 scale = t.lossyScale;
			middle = t.TransformPoint(center);
			halfAxis = t.up * (Math.Abs(height * scale.Y) * 0.5f);
			across1 = t.right;
			across2 = t.forward;
			worldRadius = Math.Abs(radius) * Math.Max(Math.Abs(scale.X), Math.Abs(scale.Z));
		}

		/// <summary>
		///     A capsule in the world: the middles of its two round ends (along the object's X; the same point when it is a
		///     sphere) and its radius (scaled by the larger of the object's Y and Z scales).
		/// </summary>
		public static void Capsule(Transform t, in Vector3 center, float radius, float length, out Vector3 end1, out Vector3 end2, out float worldRadius)
		{
			Vector3 scale = t.lossyScale;
			worldRadius = Math.Abs(radius) * Math.Max(Math.Abs(scale.Y), Math.Abs(scale.Z));
			float half = Math.Max(0f, Math.Abs(length * scale.X) * 0.5f - worldRadius);
			Vector3 middle = t.TransformPoint(center);
			Vector3 axis = t.right * half;
			end1 = middle - axis;
			end2 = middle + axis;
		}

		/// <summary>
		///     The shape's outline seen from a surface's up (its x and z), widened by <paramref name="margin" /> (corners
		///     rounded within <paramref name="tolerance" />), and its height range in the surface's space. A cylinder's ends
		///     are polygons that hold their circles. False when it has no area.
		/// </summary>
		public static bool Footprint(Transform t, NavMeshVolumeShape shape, in Vector3 center, in Vector3 size, float radius, float height, float length, in Matrix4 worldToSurface, float margin, float tolerance, out Vector2[] polygon, out float low, out float high)
		{
			var points = new List<Vector2>(64);
			float lo = float.MaxValue;
			float hi = float.MinValue;
			float rounding = margin;
			Matrix4 surface = worldToSurface;

			void Add(in Vector3 world, float lift)
			{
				Vector3 p = Vector3.TransformPosition(world, surface);
				points.Add(new Vector2(p.X, p.Z));
				lo = Math.Min(lo, p.Y - lift);
				hi = Math.Max(hi, p.Y + lift);
			}

			switch (shape)
			{
				case NavMeshVolumeShape.Cylinder:
				{
					// Both ends' circles: their outline from above is the cylinder's, whichever way it is turned (upright a
					// circle, lying down a rectangle).
					Cylinder(t, center, radius, height, out Vector3 middle, out Vector3 halfAxis, out Vector3 across1, out Vector3 across2, out float r);
					int segments = r > 1e-6f ? (int)MathF.Ceiling(MathF.PI / MathF.Acos(Math.Clamp(1f - Math.Max(tolerance, 1e-4f) / r, -1f, 1f))) : 1;
					segments = Math.Clamp(segments, 16, 128);
					float outer = r / MathF.Cos(MathF.PI / segments);
					for (int i = 0; i < segments; i++)
					{
						float angle = i * MathF.PI * 2f / segments;
						Vector3 offset = (across1 * MathF.Cos(angle) + across2 * MathF.Sin(angle)) * outer;
						Add(middle - halfAxis + offset, 0f);
						Add(middle + halfAxis + offset, 0f);
					}

					break;
				}
				case NavMeshVolumeShape.Capsule:
				{
					// The segment between the round ends' middles, widened by the radius (a sphere looks round from every side).
					Capsule(t, center, radius, length, out Vector3 end1, out Vector3 end2, out float r);
					Add(end1, r);
					Add(end2, r);
					rounding += r;
					break;
				}
				default:
				{
					Vector3 half = size * 0.5f;
					for (int i = 0; i < 8; i++)
					{
						Vector3 corner = center + new Vector3((i & 1) != 0 ? half.X : -half.X, (i & 2) != 0 ? half.Y : -half.Y, (i & 4) != 0 ? half.Z : -half.Z);
						Add(t.TransformPoint(corner), 0f);
					}

					break;
				}
			}

			low = lo;
			high = hi;
			polygon = NavMeshShapes.Rounded(NavMeshShapes.ConvexHull(points), rounding, tolerance);
			return polygon.Length >= 3;
		}

		#endregion
	}
}
