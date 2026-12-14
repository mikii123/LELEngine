using System;
using System.Collections.Generic;
using LELEngine.Mathematics;

namespace LELEngine.Navigation
{
	/// <summary>
	///     The walls of a navmesh round a point, as <see cref="Orca.Solve" /> takes them: the polygon edges with nothing
	///     walkable behind them, within a range, nearest first, each with the walkable side on its left (<see cref="OrcaWall" />;
	///     x and z of the query's space as x and y). Gathered for where an agent is and kept while it stays near
	///     (<see cref="Covers" />): gathering walks the polygons round the point, a few microseconds, not for every step.
	///     No allocation once its lists have grown.
	/// </summary>
	public sealed class NavMeshWalls
	{
		private const int MaxPolyWalls = 24;

		private readonly OrcaWall[] walls;
		private readonly float[] distances;
		private readonly List<PolyRef> polys;
		private readonly List<(Vector3 a, Vector3 b)> segments = new List<(Vector3, Vector3)>(MaxPolyWalls);
		private readonly int maxPolygons;
		private int count;
		private Vector2 centre;
		private float range;
		private bool gathered;

		/// <summary>
		///     <paramref name="capacity" />: the walls kept at most (the nearest). <paramref name="polygons" />: the polygons
		///     walked from the point's own at most (up to 64, the query's limit); where the navmesh is cut small (many
		///     obstacles) they reach less far than the range asked for: gather for a short range there and again once the
		///     point has moved a little (<see cref="Covers" />), not for a long range kept long.
		/// </summary>
		public NavMeshWalls(int capacity = 16, int polygons = 48)
		{
			walls = new OrcaWall[Math.Max(1, capacity)];
			distances = new float[walls.Length];
			maxPolygons = Math.Clamp(polygons, 1, 64);
			polys = new List<PolyRef>(maxPolygons);
		}

		/// <summary>The walls gathered, nearest (to where they were gathered) first.</summary>
		public ReadOnlySpan<OrcaWall> Walls => new ReadOnlySpan<OrcaWall>(walls, 0, count);

		public int Count => count;

		/// <summary>Where they were gathered (x, z).</summary>
		public Vector2 Centre => centre;

		/// <summary>The range they were gathered within.</summary>
		public float Range => range;

		/// <summary>Nothing gathered (again).</summary>
		public void Clear()
		{
			count = 0;
			gathered = false;
		}

		/// <summary>
		///     What was gathered still serves a point: it lies within <paramref name="slack" /> of where they were gathered
		///     (gather for a range that much wider than the walls are needed for).
		/// </summary>
		public bool Covers(Vector2 point, float slack)
		{
			if (!gathered)
			{
				return false;
			}

			float dx = point.X - centre.X;
			float dy = point.Y - centre.Y;
			return dx * dx + dy * dy <= slack * slack;
		}

		/// <summary>
		///     Gathers the walls within <paramref name="range" /> of <paramref name="position" />, which lies on
		///     <paramref name="polygon" /> (<see cref="NavMeshQuery.FindNearestPoly" />): those of the polygons reached from
		///     there without crossing a wall. A null polygon gathers none.
		/// </summary>
		public void Gather(NavMeshQuery query, PolyRef polygon, in Vector3 position, float range, NavMeshQueryFilter filter)
		{
			count = 0;
			gathered = true;
			centre = new Vector2(position.X, position.Z);
			this.range = range;
			if (query == null || polygon.IsNull)
			{
				return;
			}

			query.FindLocalNeighbourhood(polygon, position, range, filter, polys, null, maxPolygons);
			float rangeSq = range * range;
			for (int i = 0; i < polys.Count; i++)
			{
				segments.Clear();
				query.GetPolyWallSegments(polys[i], filter, segments, MaxPolyWalls);
				for (int k = 0; k < segments.Count; k++)
				{
					(Vector3 a, Vector3 b) = segments[k];
					float distSq = NavMath.DistancePointSegmentSqr2D(position, a, b, out _);
					if (distSq <= rangeSq)
					{
						// A polygon's edges run with the walkable side on their right in (x, z): turned round for the wall.
						Add(distSq, new OrcaWall(new Vector2(b.X, b.Z), new Vector2(a.X, a.Z)));
					}
				}
			}
		}

		private void Add(float distSq, OrcaWall wall)
		{
			if (count == walls.Length && distSq >= distances[count - 1])
			{
				return;
			}

			int place = count < walls.Length ? count++ : count - 1;
			while (place > 0 && distances[place - 1] > distSq)
			{
				walls[place] = walls[place - 1];
				distances[place] = distances[place - 1];
				place--;
			}

			walls[place] = wall;
			distances[place] = distSq;
		}
	}
}
