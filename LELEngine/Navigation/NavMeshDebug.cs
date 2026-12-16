using System;
using System.Collections.Generic;
using LELEngine.Rendering;
using LELEngine.Mathematics;

namespace LELEngine.Navigation
{
	/// <summary>Draws the navigation state with <see cref="DebugDraw" />: navmesh polygons, agents and obstacles.</summary>
	public static class NavMeshDebug
	{
		#region PublicFields

		/// <summary>Lift of the drawn polygons above the navmesh, so they do not fight the floor.</summary>
		public static float YOffset = 0.02f;

		public static Color4 WalkableFill = new Color4(0.1f, 0.55f, 1f, 0.2f);
		public static Color4 EdgeColor = new Color4(0.05f, 0.2f, 0.45f, 0.5f);
		public static Color4 BoundaryColor = new Color4(0.05f, 0.2f, 0.6f, 1f);
		public static Color4 AgentColor = new Color4(0.2f, 1f, 0.3f, 1f);
		public static Color4 PathColor = new Color4(1f, 0.9f, 0.2f, 1f);
		public static Color4 ObstacleColor = new Color4(1f, 0.3f, 0.2f, 1f);
		public static Color4 BakeObstacleColor = new Color4(1f, 0.55f, 0.1f, 0.9f);
		public static Color4 BoundsVolumeColor = new Color4(0.35f, 0.95f, 0.75f, 0.9f);

		/// <summary>The agent type whose navmeshes are drawn (-1: every agent type's; navmeshes of several agents overlap).</summary>
		public static int AgentTypeFilter = -1;

		#endregion

		#region PublicMethods

		/// <summary>Everything: surfaces, agents, obstacles (the bake obstacles too), modifier and bounds volumes.</summary>
		public static void DrawAll()
		{
			DrawSurfaces();
			DrawAgents();
			DrawObstacles();
			DrawBakeObstacles();
			DrawModifierVolumes();
			DrawBoundsVolumes();
		}

		/// <summary>
		///     The gizmo of one navigation component (an agent while the crowd moves it, an obstacle, a bake obstacle, a
		///     modifier or bounds volume, a surface's bounds); false for any other component. The editor draws the selected
		///     object's components that are expanded in the inspector.
		/// </summary>
		public static bool DrawComponent(Behaviour component)
		{
			switch (component)
			{
				case NavMeshBakeObstacle obstacle:
					DrawBakeObstacle(obstacle);
					return true;
				case NavMeshModifierVolume volume:
					DrawModifierVolume(volume);
					return true;
				case NavMeshBoundsVolume bounds:
					DrawBoundsVolume(bounds);
					return true;
				case NavMeshObstacle obstacle:
					DrawObstacle(obstacle);
					return true;
				case NavMeshSurface surface:
					DrawSurfaceBounds(surface);
					return true;
				case NavMeshAgent agent:
					foreach (NavMeshAgent moved in NavMesh.Crowd.Agents)
					{
						if (moved == agent)
						{
							DrawAgent(agent);
						}
					}

					return true;
				default:
					return false;
			}
		}

		/// <summary>The enabled modifier volumes of the loaded scenes, as their shapes stand, in their area's colour.</summary>
		public static void DrawModifierVolumes()
		{
			foreach (NavMeshModifierVolume volume in NavMeshModifierVolume.All)
			{
				DrawModifierVolume(volume);
			}
		}

		public static void DrawModifierVolume(NavMeshModifierVolume volume)
		{
			if (volume == null || volume.transform == null || !volume.gameObject.activeInHierarchy)
			{
				return;
			}

			Color4 color = volume.area == NavMeshArea.Walkable ? BoundaryColor : volume.area == NavMeshArea.NotWalkable ? ObstacleColor : AreaColor(volume.area);
			color.A = 0.9f;
			DrawShape(volume.transform, volume.shape, volume.center, volume.size, volume.radius, volume.height, volume.length, color);
		}

		/// <summary>The enabled bounds volumes of the loaded scenes, as their boxes stand.</summary>
		public static void DrawBoundsVolumes()
		{
			foreach (NavMeshBoundsVolume volume in NavMeshBoundsVolume.All)
			{
				DrawBoundsVolume(volume);
			}
		}

		public static void DrawBoundsVolume(NavMeshBoundsVolume volume)
		{
			if (volume == null || volume.transform == null || !volume.gameObject.activeInHierarchy)
			{
				return;
			}

			Transform t = volume.transform;
			Vector3 scale = t.lossyScale;
			Vector3 half = new Vector3(Math.Abs(volume.size.X * scale.X), Math.Abs(volume.size.Y * scale.Y), Math.Abs(volume.size.Z * scale.Z)) * 0.5f;
			DebugDraw.WireBox(t.TransformPoint(volume.center), half, t.rotation, BoundsVolumeColor);
		}

		/// <summary>The enabled bake obstacles of the loaded scenes, as their shapes stand.</summary>
		public static void DrawBakeObstacles()
		{
			foreach (NavMeshBakeObstacle obstacle in NavMeshBakeObstacle.All)
			{
				DrawBakeObstacle(obstacle);
			}
		}

		public static void DrawBakeObstacle(NavMeshBakeObstacle obstacle)
		{
			if (obstacle == null || obstacle.transform == null || !obstacle.gameObject.activeInHierarchy)
			{
				return;
			}

			DrawShape(obstacle.transform, obstacle.shape, obstacle.center, obstacle.size, obstacle.radius, obstacle.height, obstacle.length, BakeObstacleColor);
		}

		/// <summary>A navigation volume's shape as it stands: a turned box, a cylinder's rings and sides, a capsule's outline in the two planes along it.</summary>
		private static void DrawShape(Transform t, NavMeshVolumeShape shape, in Vector3 center, in Vector3 size, float radius, float height, float length, in Color4 color)
		{
			switch (shape)
			{
				case NavMeshVolumeShape.Cylinder:
				{
					NavMeshVolumeGeometry.Cylinder(t, center, radius, height, out Vector3 middle, out Vector3 halfAxis, out Vector3 across1, out Vector3 across2, out float r);
					Ring(middle - halfAxis, across1, across2, r, color);
					Ring(middle + halfAxis, across1, across2, r, color);
					foreach (Vector3 side in new[] { across1, -across1, across2, -across2 })
					{
						DebugDraw.Line(middle - halfAxis + side * r, middle + halfAxis + side * r, color);
					}

					break;
				}
				case NavMeshVolumeShape.Capsule:
				{
					NavMeshVolumeGeometry.Capsule(t, center, radius, length, out Vector3 end1, out Vector3 end2, out float r);
					Vector3 axis = t.right;
					foreach (Vector3 side in new[] { t.up, t.forward })
					{
						DebugDraw.Line(end1 + side * r, end2 + side * r, color);
						DebugDraw.Line(end1 - side * r, end2 - side * r, color);
						Arc(end1, side, -axis, r, color);
						Arc(end2, side, axis, r, color);
					}

					Ring(end1, t.up, t.forward, r, color);
					Ring(end2, t.up, t.forward, r, color);
					break;
				}
				default:
				{
					Vector3 scale = t.lossyScale;
					Vector3 half = new Vector3(Math.Abs(size.X * scale.X), Math.Abs(size.Y * scale.Y), Math.Abs(size.Z * scale.Z)) * 0.5f;
					DebugDraw.WireBox(t.TransformPoint(center), half, t.rotation, color);
					break;
				}
			}
		}

		/// <summary>A circle round <paramref name="center" /> in the plane of two unit directions.</summary>
		private static void Ring(in Vector3 center, in Vector3 u, in Vector3 v, float radius, in Color4 color, int segments = 24)
		{
			Vector3 previous = center + u * radius;
			for (int i = 1; i <= segments; i++)
			{
				float angle = i * MathF.PI * 2f / segments;
				Vector3 point = center + (u * MathF.Cos(angle) + v * MathF.Sin(angle)) * radius;
				DebugDraw.Line(previous, point, color);
				previous = point;
			}
		}

		/// <summary>Half a circle round <paramref name="center" /> from +<paramref name="side" /> over <paramref name="outward" /> to -<paramref name="side" />.</summary>
		private static void Arc(in Vector3 center, in Vector3 side, in Vector3 outward, float radius, in Color4 color, int segments = 12)
		{
			Vector3 previous = center + side * radius;
			for (int i = 1; i <= segments; i++)
			{
				float angle = i * MathF.PI / segments;
				Vector3 point = center + (side * MathF.Cos(angle) + outward * MathF.Sin(angle)) * radius;
				DebugDraw.Line(previous, point, color);
				previous = point;
			}
		}

		public static void DrawSurfaces()
		{
			Span<Vector3> verts = stackalloc Vector3[NavMeshQuery.MaxPolyVerts];
			foreach (NavSurface surface in NavMesh.World.Surfaces)
			{
				if (surface == null || (AgentTypeFilter >= 0 && surface.AgentTypeId != AgentTypeFilter))
				{
					continue;
				}

				foreach (NavTile tile in surface.Tiles)
				{
					DrawTile(tile, verts);
				}
			}
		}

		public static void DrawAgents()
		{
			foreach (NavMeshAgent agent in NavMesh.Crowd.Agents)
			{
				DrawAgent(agent);
			}
		}

		public static void DrawAgent(NavMeshAgent agent)
		{
			if (agent == null)
			{
				return;
			}

			Vector3 pos = agent.Position + new Vector3(0f, YOffset, 0f);
			Color4 color = agent.isOnNavMesh ? AgentColor : ObstacleColor;
			DebugDraw.Circle(pos, agent.radius, color);
			DebugDraw.Line(pos, pos + new Vector3(0f, agent.height, 0f), color);
			if (agent.VelocityInternal.LengthSquared > 0.001f)
			{
				DebugDraw.Arrow(pos, pos + agent.VelocityInternal * 0.5f, color);
			}

			if (agent.hasPath && agent.CornerCount > 0)
			{
				Vector3 previous = pos;
				for (int i = 0; i < agent.CornerCount; i++)
				{
					Vector3 corner = agent.CornerVerts[i] + new Vector3(0f, YOffset, 0f);
					DebugDraw.Line(previous, corner, PathColor);
					previous = corner;
				}
			}

			if (agent.hasPath || agent.pathPending)
			{
				Vector3 target = agent.TargetPos + new Vector3(0f, YOffset, 0f);
				DebugDraw.Circle(target, 0.15f, PathColor, 12);
			}
		}

		public static void DrawObstacles()
		{
			foreach (NavMeshObstacle obstacle in NavMesh.Carver.Obstacles)
			{
				DrawObstacle(obstacle);
			}
		}

		public static void DrawObstacle(NavMeshObstacle obstacle)
		{
			if (obstacle == null || obstacle.transform == null)
			{
				return;
			}

			Color4 color = obstacle.Carved ? ObstacleColor : new Color4(ObstacleColor.R, ObstacleColor.G, ObstacleColor.B, 0.5f);
			if (obstacle.shape == NavMeshObstacleShape.Colliders)
			{
				// The footprint's outlines on the plane: the one carved, else as it is now.
				bool carved = obstacle.Carved && obstacle.CarvedFootprint.Count > 0;
				Vector3 origin = carved ? obstacle.FootprintOrigin : obstacle.transform.position;
				PlaneBasis basis = PlaneBasis.Current;
				foreach (Vector2[] polygon in carved ? obstacle.CarvedFootprint : obstacle.ReadFootprint())
				{
					for (int i = 0; i < polygon.Length; i++)
					{
						DebugDraw.Line(basis.FromPlane(polygon[i], origin), basis.FromPlane(polygon[(i + 1) % polygon.Length], origin), color);
					}
				}

				return;
			}

			obstacle.GetWorldShape(out Vector3 center, out Vector2 ax, out Vector2 az, out Vector3 half, out float radius);
			if (obstacle.shape == NavMeshObstacleShape.Capsule)
			{
				DebugDraw.Cylinder(center - new Vector3(0f, half.Y, 0f), radius, half.Y * 2f, color);
			}
			else
			{
				float yaw = (float)Math.Atan2(ax.Y, ax.X);
				Quaternion rotation = Quaternion.FromAxisAngle(Vector3.UnitY, -yaw);
				DebugDraw.WireBox(center, half, rotation, color);
			}
		}

		/// <summary>The volume of a surface (Collect Objects = Volume) and its bounds when baked.</summary>
		public static void DrawSurfaceBounds(NavMeshSurface surface)
		{
			if (surface == null || surface.transform == null)
			{
				return;
			}

			Transform t = surface.transform;
			Matrix4 toWorld = surface.SurfaceToWorld;
			if (surface.collectObjects == CollectObjects.Volume)
			{
				Vector3 center = Vector3.TransformPosition(surface.center, toWorld);
				DebugDraw.WireBox(center, surface.size * 0.5f, t.rotation, new Color4(0.4f, 0.8f, 1f, 0.8f));
			}

			NavMeshData data = surface.NavMeshData;
			if (data != null && !data.IsEmpty)
			{
				Vector3 center = Vector3.TransformPosition((data.BoundsMin + data.BoundsMax) * 0.5f, toWorld);
				DebugDraw.WireBox(center, (data.BoundsMax - data.BoundsMin) * 0.5f, t.rotation, new Color4(0.3f, 0.5f, 0.9f, 0.5f));
			}
		}

		#endregion

		#region PrivateMethods

		private static void DrawTile(NavTile tile, Span<Vector3> verts)
		{
			Vector3 lift = new Vector3(0f, YOffset, 0f);
			for (int p = 0; p < tile.PolyCount; p++)
			{
				int n = tile.GetPolyVerts(p, verts);
				for (int i = 0; i < n; i++)
				{
					verts[i] += lift;
				}

				int area = tile.Area(p);
				Color4 color = area == NavMeshArea.Walkable ? WalkableFill : AreaColor(area);
				DebugDraw.Polygon(verts.Slice(0, n), color);
				for (int i = 0; i < n; i++)
				{
					bool boundary = tile.Neighbor(p, i) < 0;
					DebugDraw.Line(verts[i], verts[(i + 1) % n], boundary ? BoundaryColor : EdgeColor);
				}
			}
		}

		private static Color4 AreaColor(int area)
		{
			float hue = (area * 0.618034f) % 1f;
			float r = Math.Abs(hue * 6f - 3f) - 1f;
			float g = 2f - Math.Abs(hue * 6f - 2f);
			float b = 2f - Math.Abs(hue * 6f - 4f);
			return new Color4(Math.Clamp(r, 0f, 1f), Math.Clamp(g, 0f, 1f), Math.Clamp(b, 0f, 1f), 0.35f);
		}

		#endregion
	}
}
