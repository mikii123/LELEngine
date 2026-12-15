using System;
using System.Diagnostics;
using System.Threading.Tasks;
using LELEngine.Mathematics;
using LELEngine.Navigation;

namespace LELEngine.Benchmarks
{
	/// <summary>
	///     <see cref="Orca" /> on crowds of discs that take the velocity it gives at once, with no window: each scenario is
	///     stepped until every agent arrived (or the steps ran out) and reports what the avoidance cost (the neighbour
	///     grid's build, the queries and the solves, per step and per agent) and whether it held: the deepest overlap of
	///     two agents, of an agent and a capsule, how far an agent got past a wall.
	///     Scenarios: circle (agents round a circle, each to the point opposite: all meet in the middle), crossing (two
	///     streams at right angles), gap (two crowds swapping sides through a gap in a wall), capsules (a crowd through
	///     long bodies that do not give way, some of them moving).
	/// </summary>
	public static class OrcaBenchmark
	{
		private const float Step = 1f / 60f;
		private const float Radius = 1f;
		private const float Speed = 10f;
		private const float Horizon = 2f;
		private const float WallHorizon = 0.5f;
		private const int MaxNeighbours = 10;
		private const float Range = 2f * Radius + Speed * Horizon;

		// The grid's cells: a few agents wide, a little more than how far the tenth nearest is in a crowd (with its extent):
		// a query then ends after the cells next to its own.
		private const float Cell = 8f * Radius;

		public static int Threads = 1;

		private static Vector2[] positions;
		private static Vector2[] velocities;
		private static Vector2[] next;
		private static Vector2[] goals;
		private static OrcaWall[] walls = Array.Empty<OrcaWall>();
		private static OrcaNeighbour[] capsules = Array.Empty<OrcaNeighbour>();
		private static readonly NeighbourGrid grid = new NeighbourGrid();

		public static void Run(string only, int agents, int steps)
		{
			Console.WriteLine($"ORCA benchmark, {agents} agents, at most {steps} steps at 60 Hz, {Environment.ProcessorCount} logical CPUs, .NET {Environment.Version}, threads {Threads}");
			var scenarios = new (string name, Action<int> build)[] { ("circle", Circle), ("crossing", Crossing), ("gap", Gap), ("capsules", Capsules) };
			foreach ((string name, Action<int> build) in scenarios)
			{
				if (only != null && only != name)
				{
					continue;
				}

				// Once to warm the JIT, then measured.
				build(Math.Min(agents, 64));
				Simulate(name, Math.Min(steps, 200), false);
				build(agents);
				Simulate(name, steps, true);
			}
		}

		private static void Circle(int count)
		{
			Allocate(count);
			walls = Array.Empty<OrcaWall>();
			capsules = Array.Empty<OrcaNeighbour>();
			float ring = MathF.Max(20f, count * 3f * Radius / MathF.Tau);
			for (int i = 0; i < count; i++)
			{
				float angle = MathF.Tau * i / count;
				positions[i] = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * ring;
				goals[i] = -positions[i];
			}
		}

		private static void Crossing(int count)
		{
			Allocate(count);
			walls = Array.Empty<OrcaWall>();
			capsules = Array.Empty<OrcaNeighbour>();
			int side = Math.Max(1, (int)MathF.Ceiling(MathF.Sqrt(count / 2f)));
			float spacing = 3f * Radius;
			float away = side * spacing + 10f;
			for (int i = 0; i < count; i++)
			{
				int k = i / 2;
				float along = (k % side - (side - 1) * 0.5f) * spacing;
				float back = k / side * spacing;
				if (i % 2 == 0)
				{
					positions[i] = new Vector2(-away - back, along);
					goals[i] = new Vector2(away + back, along);
				}
				else
				{
					positions[i] = new Vector2(along, -away - back);
					goals[i] = new Vector2(along, away + back);
				}
			}
		}

		private static void Gap(int count)
		{
			Allocate(count);
			capsules = Array.Empty<OrcaNeighbour>();
			int side = Math.Max(1, (int)MathF.Ceiling(MathF.Sqrt(count / 2f)));
			float spacing = 3f * Radius;
			float half = MathF.Max(4f * Radius, side * spacing * 0.2f);
			float reach = side * spacing + 40f;
			// A wall along the y axis with a gap round the origin, each piece two-sided (one wall for either side), cut into
			// lengths as a navmesh's edges are.
			var pieces = new System.Collections.Generic.List<OrcaWall>();
			for (float y = half; y < reach; y += 8f)
			{
				float end = MathF.Min(reach, y + 8f);
				pieces.Add(new OrcaWall(new Vector2(0f, y), new Vector2(0f, end)));
				pieces.Add(new OrcaWall(new Vector2(0f, end), new Vector2(0f, y)));
				pieces.Add(new OrcaWall(new Vector2(0f, -y), new Vector2(0f, -end)));
				pieces.Add(new OrcaWall(new Vector2(0f, -end), new Vector2(0f, -y)));
			}

			walls = pieces.ToArray();
			for (int i = 0; i < count; i++)
			{
				int k = i / 2;
				float along = (k % side - (side - 1) * 0.5f) * spacing;
				float back = 10f + k / side * spacing;
				float sign = i % 2 == 0 ? -1f : 1f;
				positions[i] = new Vector2(sign * back, along);
				goals[i] = new Vector2(-sign * back, along);
			}
		}

		private static void Capsules(int count)
		{
			Allocate(count);
			walls = Array.Empty<OrcaWall>();
			int side = Math.Max(1, (int)MathF.Ceiling(MathF.Sqrt(count)));
			float spacing = 3f * Radius;
			float width = side * spacing;
			int bodies = Math.Max(2, side / 3);
			capsules = new OrcaNeighbour[bodies];
			for (int i = 0; i < bodies; i++)
			{
				float y = (i - (bodies - 1) * 0.5f) * (width / bodies);
				float angle = i * 1.1f;
				var along = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * 6f;
				var middle = new Vector2(i % 2 == 0 ? 0f : 12f, y);
				capsules[i] = new OrcaNeighbour
				{
					Position = middle - along,
					End = middle + along,
					// Every other one drifts across the crowd's way.
					Velocity = i % 2 == 0 ? Vector2.Zero : new Vector2(0f, i % 4 == 1 ? 1.5f : -1.5f),
					Radius = 2f,
					Horizon = Horizon,
					Share = 1f,
					Capsule = true
				};
			}

			for (int i = 0; i < count; i++)
			{
				float along = (i % side - (side - 1) * 0.5f) * spacing;
				float back = 25f + i / side * spacing;
				positions[i] = new Vector2(-back, along);
				goals[i] = new Vector2(back + 20f, along);
			}
		}

		private static void Allocate(int count)
		{
			positions = new Vector2[count];
			velocities = new Vector2[count];
			next = new Vector2[count];
			goals = new Vector2[count];
		}

		private static void Simulate(string name, int steps, bool report)
		{
			int count = positions.Length;
			long buildTicks = 0;
			long solveTicks = 0;
			long queryTicks = 0;
			long neighbourTotal = 0;
			float deepest = 0f;
			float deepestCapsule = 0f;
			float pastWall = 0f;
			int taken = 0;
			int arrivedAt = -1;
			long before = GC.GetAllocatedBytesForCurrentThread();
			// Out of the loop: a stackalloc in it took more of the stack every step until the method returned.
			Span<int> again = stackalloc int[MaxNeighbours];
			Span<float> againDistances = stackalloc float[MaxNeighbours];
			for (int step = 0; step < steps; step++)
			{
				long start = Stopwatch.GetTimestamp();
				grid.Clear(Cell);
				for (int i = 0; i < count; i++)
				{
					grid.Add(positions[i], Radius);
				}

				grid.Build();
				long built = Stopwatch.GetTimestamp();
				if (Threads > 1)
				{
					Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = Threads }, Solve);
				}
				else
				{
					for (int i = 0; i < count; i++)
					{
						Solve(i);
					}
				}

				long solved = Stopwatch.GetTimestamp();
				// The queries alone, once more: their share of the above.
				for (int i = 0; i < count; i++)
				{
					neighbourTotal += grid.Nearest(positions[i], Range, i, again, againDistances);
				}

				queryTicks += Stopwatch.GetTimestamp() - solved;
				buildTicks += built - start;
				solveTicks += solved - built;
				taken++;

				bool all = true;
				for (int i = 0; i < count; i++)
				{
					Vector2 from = positions[i];
					velocities[i] = next[i];
					positions[i] = from + next[i] * Step;
					all &= (goals[i] - positions[i]).LengthSquared < 1f;
					// The wall lies on the y axis outside the gap: a step that crossed it there.
					for (int w = 0; w < walls.Length; w += 2)
					{
						float low = MathF.Min(walls[w].A.Y, walls[w].B.Y);
						float high = MathF.Max(walls[w].A.Y, walls[w].B.Y);
						if (from.X * positions[i].X < 0f && positions[i].Y > low && positions[i].Y < high)
						{
							pastWall = MathF.Max(pastWall, MathF.Abs(positions[i].X));
						}
					}
				}

				for (int c = 0; c < capsules.Length; c++)
				{
					capsules[c].Position += capsules[c].Velocity * Step;
					capsules[c].End += capsules[c].Velocity * Step;
				}

				Measure(ref deepest, ref deepestCapsule);
				if (all)
				{
					arrivedAt = step + 1;
					break;
				}
			}

			long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
			if (!report)
			{
				return;
			}

			double toMs = 1000.0 / Stopwatch.Frequency;
			double build = buildTicks * toMs / taken;
			double solve = solveTicks * toMs / taken;
			double queries = queryTicks * toMs / taken;
			Console.WriteLine($"{name,-9} {count,6} agents  step {build + solve,8:F4} ms (grid {build:F4}, queries and solves {solve:F4}; the queries alone {queries:F4}, {(double)neighbourTotal / taken / count:F1} neighbours each)  {(build + solve) * 1e6 / count,7:F0} ns/agent  " +
			                  $"{(arrivedAt > 0 ? "all arrived after " + arrivedAt + " steps" : "NOT all arrived in " + taken + " steps")}  deepest overlap {deepest:F3}" +
			                  (capsules.Length > 0 ? $", with a capsule {deepestCapsule:F3}" : "") + (walls.Length > 0 ? $", past a wall {pastWall:F3}" : "") +
			                  (Threads == 1 ? $"  allocated {allocated} B" : ""));
		}

		private static void Solve(int index)
		{
			Span<int> found = stackalloc int[MaxNeighbours];
			Span<float> distances = stackalloc float[MaxNeighbours];
			Span<OrcaNeighbour> neighbours = stackalloc OrcaNeighbour[MaxNeighbours + capsules.Length];
			Vector2 position = positions[index];
			int near = grid.Nearest(position, Range, index, found, distances);
			for (int i = 0; i < near; i++)
			{
				int other = found[i];
				neighbours[i] = new OrcaNeighbour { Position = positions[other], Velocity = velocities[other], Radius = Radius, Horizon = Horizon, Share = 0.5f };
			}

			for (int c = 0; c < capsules.Length; c++)
			{
				neighbours[near++] = capsules[c];
			}

			Vector2 toGoal = goals[index] - position;
			float distance = toGoal.Length;
			Vector2 preferred = distance > 1e-3f ? toGoal / distance * MathF.Min(Speed, distance / Step) : Vector2.Zero;
			var agent = new OrcaAgent
			{
				Position = position,
				Velocity = velocities[index],
				PreferredVelocity = preferred,
				Radius = Radius,
				MaxSpeed = Speed,
				WallHorizon = WallHorizon
			};
			next[index] = Orca.Solve(agent, neighbours.Slice(0, near), walls, Step);
		}

		private static void Measure(ref float deepest, ref float deepestCapsule)
		{
			int count = positions.Length;
			Span<int> found = stackalloc int[4];
			Span<float> distances = stackalloc float[4];
			grid.Clear(Range);
			for (int i = 0; i < count; i++)
			{
				grid.Add(positions[i]);
			}

			grid.Build();
			for (int i = 0; i < count; i++)
			{
				int near = grid.Nearest(positions[i], 2f * Radius, i, found, distances);
				if (near > 0)
				{
					deepest = MathF.Max(deepest, 2f * Radius - distances[0]);
				}

				for (int c = 0; c < capsules.Length; c++)
				{
					Vector2 a = capsules[c].Position;
					Vector2 e = capsules[c].End - a;
					float t = Math.Clamp(Vector2.Dot(positions[i] - a, e) / e.LengthSquared, 0f, 1f);
					float gap = (positions[i] - (a + e * t)).Length - Radius - capsules[c].Radius;
					deepestCapsule = MathF.Max(deepestCapsule, -gap);
				}
			}
		}
	}
}
