using System;
using System.Runtime.CompilerServices;
using LELEngine.Mathematics;

namespace LELEngine.Navigation
{
	/// <summary>The disc whose velocity <see cref="Orca.Solve" /> finds.</summary>
	public struct OrcaAgent
	{
		public Vector2 Position;

		/// <summary>How it moves now.</summary>
		public Vector2 Velocity;

		/// <summary>How it would move with nothing in its way: the answer is the permitted velocity nearest to it.</summary>
		public Vector2 PreferredVelocity;

		/// <summary>Its radius against neighbours (theirs is added to it).</summary>
		public float Radius;

		/// <summary>The answer is never faster.</summary>
		public float MaxSpeed;

		/// <summary>Its radius against walls (0: only its middle stays off them).</summary>
		public float WallRadius;

		/// <summary>Seconds ahead reaching a wall is avoided.</summary>
		public float WallHorizon;

		/// <summary>
		///     How far behind a wall (on its right, beside the wall itself) the agent is still held by it: it got pushed through
		///     and may go no further in, only back or along. 0: a wall holds nothing behind it. For walls that bound an
		///     obstacle's margin: the margin's width (behind a wall by more is another place, not that wall's).
		/// </summary>
		public float WallDepth;

		/// <summary>
		///     The preferred velocity is safe from walls as it is (it follows a path found among them): a wall then never
		///     holds the agent back from it, only from being pushed further into the wall than it goes. Without it an agent
		///     heading for a corner of the walls slows down as it nears it. Not behind a wall (<see cref="WallDepth" />):
		///     there the agent goes no further in, whatever it prefers.
		/// </summary>
		public bool PreferredClearsWalls;
	}

	/// <summary>Something that moves in the agent's way: a disc, or a capsule (a long body) from <see cref="Position" /> to <see cref="End" />.</summary>
	public struct OrcaNeighbour
	{
		/// <summary>The disc's middle, or the capsule's first end.</summary>
		public Vector2 Position;

		/// <summary>The capsule's second end; read only with <see cref="Capsule" />.</summary>
		public Vector2 End;

		public Vector2 Velocity;

		/// <summary>The disc's radius, or the capsule's (half its width).</summary>
		public float Radius;

		/// <summary>Seconds ahead a collision with it is avoided.</summary>
		public float Horizon;

		/// <summary>
		///     The share of the avoiding the agent takes: 0.5 when the neighbour avoids the agent alike (two shares have to add
		///     up to 1 at least), 1 for one that does not avoid at all. A neighbour with a share of 1 (or more) is passed on
		///     the side the agent's preferred velocity leans to, whichever way the agent moves now: steer the preferred
		///     velocity to choose the side.
		/// </summary>
		public float Share;

		public bool Capsule;
	}

	/// <summary>
	///     A wall from <see cref="A" /> to <see cref="B" /> that nothing crosses: it keeps an agent on its left (looking from A
	///     to B, x to the right and y up); an agent on its right is behind it and not held by it (unless just behind it:
	///     <see cref="OrcaAgent.WallDepth" />).
	/// </summary>
	public struct OrcaWall
	{
		public Vector2 A;
		public Vector2 B;

		public OrcaWall(Vector2 a, Vector2 b)
		{
			A = a;
			B = b;
		}
	}

	/// <summary>A half plane of permitted velocities: those with (v - <see cref="Point" />) · <see cref="Normal" /> >= 0.</summary>
	public struct OrcaLine
	{
		public Vector2 Point;

		/// <summary>Unit length, into the permitted side.</summary>
		public Vector2 Normal;
	}

	/// <summary>
	///     Optimal reciprocal collision avoidance for discs on a plane (van den Berg, Guy, Lin, Manocha: "Reciprocal n-body
	///     collision avoidance"), written for this engine. For one agent: every neighbour forbids the velocities that would
	///     bring the two together within its horizon (a cone in velocity space, cut off near its apex); the agent keeps out
	///     of it by a half plane that lies its <see cref="OrcaNeighbour.Share" /> of the way out of the cone from the
	///     velocities the two have now, so two agents that each take half pass each other without talking (a neighbour that
	///     takes none is kept clear of from the agent's preferred velocity instead: the nearest way round it). The answer is the
	///     velocity nearest the preferred one inside every half plane and the top speed's circle (a linear program in two
	///     dimensions, solved one half plane at a time); when the half planes leave nothing, the velocity that breaks the
	///     neighbours' by the least (the walls' are never broken: standing still always satisfies them).
	///     <para>
	///         Beyond the paper: a neighbour may be a capsule (the same rule: the nearest point of the forbidden cone's edge,
	///         and the cone over any convex shape is convex), each neighbour has its own horizon and share, and a wall is a
	///         one-sided segment whose nearest point may be approached no faster than would reach it at the end of the wall
	///         horizon (the wall taken for everything behind the line that parts it from the agent: safe where walls join,
	///         at any corner, with no knowledge of which wall follows which).
	///     </para>
	///     <para>
	///         Pure and without allocation (the half planes live on the stack): any number of agents may be solved at once
	///         from several threads, each from the positions and velocities of the step before. Cost: one square root and a
	///         division or two per neighbour or wall, then a pass over the half planes; a preferred velocity that breaks
	///         none is returned after that pass.
	///     </para>
	/// </summary>
	public static class Orca
	{
		/// <summary>Half planes one agent is solved with at most (walls first, then neighbours in the order given: pass the nearest first).</summary>
		public const int MaxLines = 64;

		/// <summary>
		///     How far to its left an agent takes a neighbour that shares the avoiding to be, as a share of the two radii's
		///     sum (the radii's sum grows by as much): what makes two agents exactly head on keep right.
		/// </summary>
		public const float SideBias = 0.05f;

		private const float Epsilon = 1e-5f;

		/// <summary>
		///     The velocity for <paramref name="agent" />: the nearest to its preferred one that keeps it off the
		///     <paramref name="neighbours" /> for their horizons and off the <paramref name="walls" />.
		///     <paramref name="deltaTime" />: the step the answer is flown for (an agent already overlapping a neighbour gets
		///     out of it within one step).
		/// </summary>
		[SkipLocalsInit]
		public static Vector2 Solve(in OrcaAgent agent, ReadOnlySpan<OrcaNeighbour> neighbours, ReadOnlySpan<OrcaWall> walls, float deltaTime)
		{
			int capacity = Math.Min(MaxLines, neighbours.Length + walls.Length);
			if (capacity == 0)
			{
				return Capped(agent.PreferredVelocity, agent.MaxSpeed);
			}

			Span<OrcaLine> lines = stackalloc OrcaLine[capacity];
			return Solve(agent, neighbours, walls, deltaTime, lines, out _);
		}

		/// <summary>
		///     As <see cref="Solve(in OrcaAgent, ReadOnlySpan{OrcaNeighbour}, ReadOnlySpan{OrcaWall}, float)" />, with the half
		///     planes it made left in <paramref name="lines" /> (the walls' first; as many as it has room for, at most
		///     <see cref="MaxLines" />): for drawing them, or for checking an answer.
		/// </summary>
		[SkipLocalsInit]
		public static Vector2 Solve(in OrcaAgent agent, ReadOnlySpan<OrcaNeighbour> neighbours, ReadOnlySpan<OrcaWall> walls, float deltaTime, Span<OrcaLine> lines, out int lineCount)
		{
			if (lines.Length > MaxLines)
			{
				lines = lines.Slice(0, MaxLines);
			}

			float positionX = agent.Position.X;
			float positionY = agent.Position.Y;
			float velocityX = agent.Velocity.X;
			float velocityY = agent.Velocity.Y;
			float preferredX = agent.PreferredVelocity.X;
			float preferredY = agent.PreferredVelocity.Y;
			float maxSpeed = MathF.Max(0f, agent.MaxSpeed);
			int count = 0;

			// Walls: hard half planes, the same whatever the agent's velocity.
			if (walls.Length > 0)
			{
				float invWallHorizon = 1f / MathF.Max(agent.WallHorizon, 1e-3f);
				float wallRadius = MathF.Max(0f, agent.WallRadius);
				float wallDepth = agent.WallDepth;
				bool yield = agent.PreferredClearsWalls;
				for (int i = 0; i < walls.Length && count < lines.Length; i++)
				{
					ref readonly OrcaWall wall = ref walls[i];
					float ax = wall.A.X - positionX;
					float ay = wall.A.Y - positionY;
					float ex = wall.B.X - wall.A.X;
					float ey = wall.B.Y - wall.A.Y;
					// (b - a) x (agent - a) = a x e, the agent at the origin: over the wall's length, how far left of it.
					float left = ax * ey - ay * ex;
					float lengthSq = ex * ex + ey * ey;
					if (left < 0f)
					{
						// Behind the wall (on its right): not held by it, unless just behind the wall itself (pushed through
						// it): then no further in.
						float along = -(ax * ex + ay * ey);
						if (wallDepth <= 0f || lengthSq <= Epsilon || along < 0f || along > lengthSq || left * left > wallDepth * wallDepth * lengthSq)
						{
							continue;
						}

						// Whatever it prefers: a preferred velocity that clears walls was found on their other side.
						float invLength = 1f / MathF.Sqrt(lengthSq);
						ref OrcaLine back = ref lines[count++];
						back.Point = Vector2.Zero;
						back.Normal = new Vector2(-ey * invLength, ex * invLength);
						continue;
					}

					// The wall's point nearest the agent, and the way from it to the agent.
					float t = lengthSq > Epsilon ? Math.Clamp(-(ax * ex + ay * ey) / lengthSq, 0f, 1f) : 0f;
					float cx = ax + t * ex;
					float cy = ay + t * ey;
					float distSq = cx * cx + cy * cy;
					float nx, ny, distance;
					if (distSq > Epsilon * Epsilon)
					{
						distance = MathF.Sqrt(distSq);
						nx = -cx / distance;
						ny = -cy / distance;
					}
					else if (lengthSq > Epsilon)
					{
						// On the wall itself: to its left.
						float inv = 1f / MathF.Sqrt(lengthSq);
						distance = 0f;
						nx = -ey * inv;
						ny = ex * inv;
					}
					else
					{
						continue;
					}

					// Towards it no faster than gets there when the horizon ends (touching it: not at all).
					float bound = -MathF.Max(0f, distance - wallRadius) * invWallHorizon;
					if (yield)
					{
						bound = MathF.Min(bound, preferredX * nx + preferredY * ny);
					}

					ref OrcaLine line = ref lines[count++];
					line.Point = new Vector2(nx * bound, ny * bound);
					line.Normal = new Vector2(nx, ny);
				}
			}

			int wallLines = count;
			float invStep = 1f / MathF.Max(deltaTime, 1e-4f);
			for (int i = 0; i < neighbours.Length && count < lines.Length; i++)
			{
				ref readonly OrcaNeighbour other = ref neighbours[i];
				float radius = agent.Radius + other.Radius;
				float invHorizon = 1f / MathF.Max(other.Horizon, 1e-3f);
				// A neighbour that shares the avoiding is answered from the velocity the agent has (what the neighbour sees
				// of it: the two half planes then fit together). One that takes no share has nothing to fit: its cone is left
				// at the point nearest the velocity the agent prefers, on the side that one leans to.
				bool shared = other.Share < 1f;
				float fromX = shared ? velocityX : preferredX;
				float fromY = shared ? velocityY : preferredY;
				float relativeX = fromX - other.Velocity.X;
				float relativeY = fromY - other.Velocity.Y;
				float px = other.Position.X - positionX;
				float py = other.Position.Y - positionY;
				float ex = other.End.X - positionX;
				float ey = other.End.Y - positionY;
				if (shared)
				{
					// The rule of the road: the neighbour is taken to be a little to the left of where it is (and that much
					// larger, so it still covers where it is). Two agents exactly head on would otherwise only slow down
					// for each other, with no side to pick; with it each sees the other on its left and both keep right.
					float distSq = px * px + py * py;
					if (distSq > Epsilon)
					{
						float shift = SideBias * radius / MathF.Sqrt(distSq);
						float shiftX = -py * shift;
						float shiftY = px * shift;
						px += shiftX;
						py += shiftY;
						ex += shiftX;
						ey += shiftY;
						radius *= 1f + SideBias;
					}
				}

				float nx, ny, ux, uy;
				if (other.Capsule)
				{
					Capsule(px, py, ex, ey, relativeX, relativeY, radius, invHorizon, invStep, out nx, out ny, out ux, out uy);
				}
				else
				{
					Disc(px, py, relativeX, relativeY, radius, invHorizon, invStep, out nx, out ny, out ux, out uy);
				}

				ref OrcaLine line = ref lines[count++];
				line.Point = new Vector2(fromX + other.Share * ux, fromY + other.Share * uy);
				line.Normal = new Vector2(nx, ny);
			}

			lineCount = count;
			float resultX = 0f;
			float resultY = 0f;
			int failed = Program(lines, count, maxSpeed, preferredX, preferredY, false, ref resultX, ref resultY);
			if (failed < count)
			{
				Relax(lines, count, wallLines, failed, maxSpeed, ref resultX, ref resultY);
			}

			return new Vector2(resultX, resultY);
		}

		/// <summary>How far <paramref name="velocity" /> is inside the half plane (negative: outside it, by that much).</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static float Inside(in OrcaLine line, Vector2 velocity) => (velocity.X - line.Point.X) * line.Normal.X + (velocity.Y - line.Point.Y) * line.Normal.Y;

		private static Vector2 Capped(Vector2 velocity, float maxSpeed)
		{
			float lengthSq = velocity.X * velocity.X + velocity.Y * velocity.Y;
			if (lengthSq <= maxSpeed * maxSpeed)
			{
				return velocity;
			}

			float scale = MathF.Max(0f, maxSpeed) / MathF.Sqrt(lengthSq);
			return new Vector2(velocity.X * scale, velocity.Y * scale);
		}

		// ---- The forbidden velocities' edge.
		// In velocity space, relative to the other: a body at p (relative position) with the radii's sum r forbids, for a
		// horizon T, every velocity v that has |p - v t| < r for some t in (0, T]: the disc of radius r/T round p/T and all
		// of it scaled up from the origin, a cone with a round near end. It is convex, so the tangent at the point of its
		// edge nearest to v leaves it wholly on one side: n is that tangent's normal out of the cone, u the way from v to
		// the edge (out of the cone when v is in it, towards it when v is clear).

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		private static void Disc(float px, float py, float vx, float vy, float radius, float invHorizon, float invStep, out float nx, out float ny, out float ux, out float uy)
		{
			float distSq = px * px + py * py;
			float radiusSq = radius * radius;
			if (distSq > radiusSq)
			{
				// From the near end's middle to v.
				float wx = vx - px * invHorizon;
				float wy = vy - py * invHorizon;
				float wSq = wx * wx + wy * wy;
				float along = wx * px + wy * py;
				if (along < 0f && along * along > radiusSq * wSq)
				{
					// In front of the near end, within the angle its two tangent points make at its middle: nearest the arc.
					float wLength = MathF.Sqrt(wSq);
					nx = wx / wLength;
					ny = wy / wLength;
					float push = radius * invHorizon - wLength;
					ux = nx * push;
					uy = ny * push;
					return;
				}

				// Nearest a leg: the tangents from the origin, at asin(r / |p|) either side of p. The leg on v's side.
				float leg = MathF.Sqrt(distSq - radiusSq);
				float invDistSq = 1f / distSq;
				if (px * wy - py * wx > 0f)
				{
					// The left one runs along p turned left by that angle; out of the cone is to its left.
					nx = -(px * radius + py * leg) * invDistSq;
					ny = (px * leg - py * radius) * invDistSq;
				}
				else
				{
					nx = (py * leg - px * radius) * invDistSq;
					ny = -(px * leg + py * radius) * invDistSq;
				}

				float outside = vx * nx + vy * ny;
				ux = -outside * nx;
				uy = -outside * ny;
				return;
			}

			// Overlapping already: there is no cone. Out of the disc of one step (apart by the end of it).
			float sx = vx - px * invStep;
			float sy = vy - py * invStep;
			float sLength = MathF.Sqrt(sx * sx + sy * sy);
			if (sLength > Epsilon)
			{
				nx = sx / sLength;
				ny = sy / sLength;
			}
			else if (distSq > Epsilon * Epsilon)
			{
				float inv = 1f / MathF.Sqrt(distSq);
				nx = -px * inv;
				ny = -py * inv;
			}
			else
			{
				nx = 1f;
				ny = 0f;
			}

			float apart = radius * invStep - sLength;
			ux = nx * apart;
			uy = ny * apart;
		}

		// A capsule from a to b (relative positions) with the radii's sum: the same cone over a stadium. From within the
		// strip the stadium lies in (past one of its ends) the near end hides the rest: a disc. From outside the strip the
		// left tangent touches the left end and the right one the right end, and between them the cone's near end is the
		// left end's arc, the stadium's side that faces the origin, the right end's arc.
		private static void Capsule(float ax, float ay, float bx, float by, float vx, float vy, float radius, float invHorizon, float invStep, out float nx, out float ny, out float ux, out float uy)
		{
			float ex = bx - ax;
			float ey = by - ay;
			float lengthSq = ex * ex + ey * ey;
			if (lengthSq < Epsilon)
			{
				Disc(ax, ay, vx, vy, radius, invHorizon, invStep, out nx, out ny, out ux, out uy);
				return;
			}

			// a x b: twice the area the origin makes with the capsule's middle line: its sign says which end is on the left,
			// its size over the length how far the origin is from that line.
			float cross = ax * by - ay * bx;
			if (cross * cross <= radius * radius * lengthSq)
			{
				// Within the strip: overlapping, or past an end. Either way the nearest point's disc.
				float t = Math.Clamp(-(ax * ex + ay * ey) / lengthSq, 0f, 1f);
				Disc(ax + t * ex, ay + t * ey, vx, vy, radius, invHorizon, invStep, out nx, out ny, out ux, out uy);
				return;
			}

			bool swap = cross > 0f;
			float lx = swap ? bx : ax;
			float ly = swap ? by : ay;
			float rx = swap ? ax : bx;
			float ry = swap ? ay : by;
			if (!Stadium(lx, ly, rx, ry, vx, vy, radius, invHorizon, out nx, out ny, out float outside))
			{
				// No piece of the edge claimed v (numbers on a border between two): the nearest point's disc.
				float t = Math.Clamp(-(ax * ex + ay * ey) / lengthSq, 0f, 1f);
				Disc(ax + t * ex, ay + t * ey, vx, vy, radius, invHorizon, invStep, out nx, out ny, out ux, out uy);
				return;
			}

			ux = -outside * nx;
			uy = -outside * ny;
		}

		// The cone over a stadium whose left end (as seen from the origin) is at l and right end at r, the origin outside
		// the strip it lies in. The edge's outward normal at the point nearest v, and how far outside the cone v is
		// (negative: inside). The edge's pieces join smoothly, so a v outside is claimed by one piece; a v inside may be
		// claimed by several: the nearest counts.
		private static bool Stadium(float lx, float ly, float rx, float ry, float vx, float vy, float radius, float invHorizon, out float nx, out float ny, out float outside)
		{
			nx = 0f;
			ny = 0f;
			outside = 0f;
			float best = float.MaxValue;
			float radiusSq = radius * radius;
			// In velocity space: the ends' middles and the radius over the horizon.
			float rho = radius * invHorizon;
			float wlx = vx - lx * invHorizon;
			float wly = vy - ly * invHorizon;
			float wrx = vx - rx * invHorizon;
			float wry = vy - ry * invHorizon;
			// The side that faces the origin: along it from the left end to the right one, the origin on its right.
			float sx = rx - lx;
			float sy = ry - ly;
			float invSide = 1f / MathF.Sqrt(sx * sx + sy * sy);
			sx *= invSide;
			sy *= invSide;
			float mx = sy;
			float my = -sx;
			if (wlx * sx + wly * sy >= 0f && wrx * sx + wry * sy <= 0f)
			{
				float distance = wlx * mx + wly * my - rho;
				best = MathF.Abs(distance);
				outside = distance;
				nx = mx;
				ny = my;
			}

			// The left end: its tangent from the origin (its middle turned left by asin(r / distance)), out of the cone on
			// that leg's left; its arc from the tangent point round to the side (counter-clockwise from the leg's normal to
			// the side's).
			{
				float distSq = lx * lx + ly * ly;
				float leg = MathF.Sqrt(MathF.Max(0f, distSq - radiusSq));
				float inv = 1f / distSq;
				float tx = (lx * leg - ly * radius) * inv;
				float ty = (lx * radius + ly * leg) * inv;
				float legNx = -ty;
				float legNy = tx;
				if (vx * tx + vy * ty >= leg * invHorizon)
				{
					float distance = vx * legNx + vy * legNy;
					if (MathF.Abs(distance) < best)
					{
						best = MathF.Abs(distance);
						outside = distance;
						nx = legNx;
						ny = legNy;
					}
				}

				if (legNx * wly - legNy * wlx >= 0f && wlx * my - wly * mx >= 0f)
				{
					float length = MathF.Sqrt(wlx * wlx + wly * wly);
					float distance = length - rho;
					if (length > Epsilon && MathF.Abs(distance) < best)
					{
						best = MathF.Abs(distance);
						outside = distance;
						nx = wlx / length;
						ny = wly / length;
					}
				}
			}

			// The right end, mirrored: out of the cone on its leg's right, its arc from the side round to the tangent point.
			{
				float distSq = rx * rx + ry * ry;
				float leg = MathF.Sqrt(MathF.Max(0f, distSq - radiusSq));
				float inv = 1f / distSq;
				float tx = (rx * leg + ry * radius) * inv;
				float ty = (ry * leg - rx * radius) * inv;
				float legNx = ty;
				float legNy = -tx;
				if (vx * tx + vy * ty >= leg * invHorizon)
				{
					float distance = vx * legNx + vy * legNy;
					if (MathF.Abs(distance) < best)
					{
						best = MathF.Abs(distance);
						outside = distance;
						nx = legNx;
						ny = legNy;
					}
				}

				if (mx * wry - my * wrx >= 0f && wrx * legNy - wry * legNx >= 0f)
				{
					float length = MathF.Sqrt(wrx * wrx + wry * wry);
					float distance = length - rho;
					if (length > Epsilon && MathF.Abs(distance) < best)
					{
						best = MathF.Abs(distance);
						outside = distance;
						nx = wrx / length;
						ny = wry / length;
					}
				}
			}

			return best < float.MaxValue;
		}

		// ---- The linear program: the point nearest a target (or furthest along a direction) inside every half plane and the
		// circle of the top speed. Incremental: the answer so far stays while it satisfies the next half plane; when it does
		// not, the new answer lies on that half plane's edge, found there among the half planes before it.

		// The best point on line `index`'s edge within the circle and the lines before it; false when they leave none of it.
		private static bool OnEdge(ReadOnlySpan<OrcaLine> lines, int index, float radius, float targetX, float targetY, bool direction, ref float resultX, ref float resultY)
		{
			ref readonly OrcaLine line = ref lines[index];
			float px = line.Point.X;
			float py = line.Point.Y;
			// Along the edge: the normal turned right, so the permitted side is on its left.
			float dx = line.Normal.Y;
			float dy = -line.Normal.X;
			float along = px * dx + py * dy;
			float inCircle = along * along + radius * radius - (px * px + py * py);
			if (inCircle < 0f)
			{
				return false;
			}

			float root = MathF.Sqrt(inCircle);
			float low = -along - root;
			float high = -along + root;
			for (int i = 0; i < index; i++)
			{
				ref readonly OrcaLine other = ref lines[i];
				float nx = other.Normal.X;
				float ny = other.Normal.Y;
				// Inside the other: (p + t d - q) . n >= 0, so t (d . n) >= (q - p) . n.
				float denominator = dx * nx + dy * ny;
				float numerator = (other.Point.X - px) * nx + (other.Point.Y - py) * ny;
				if (denominator > Epsilon)
				{
					float t = numerator / denominator;
					if (t > low)
					{
						low = t;
					}
				}
				else if (denominator < -Epsilon)
				{
					float t = numerator / denominator;
					if (t < high)
					{
						high = t;
					}
				}
				else if (numerator > 0f)
				{
					// Parallel, and this edge wholly outside the other.
					return false;
				}
				else
				{
					continue;
				}

				if (low > high)
				{
					return false;
				}
			}

			float at;
			if (direction)
			{
				at = dx * targetX + dy * targetY > 0f ? high : low;
			}
			else
			{
				at = Math.Clamp(dx * (targetX - px) + dy * (targetY - py), low, high);
			}

			resultX = px + at * dx;
			resultY = py + at * dy;
			return true;
		}

		// Returns `count` when every line was satisfied, else the index of the first line that could not be: the result is
		// then the answer for the lines before it.
		private static int Program(ReadOnlySpan<OrcaLine> lines, int count, float radius, float targetX, float targetY, bool direction, ref float resultX, ref float resultY)
		{
			if (direction)
			{
				resultX = targetX * radius;
				resultY = targetY * radius;
			}
			else
			{
				float lengthSq = targetX * targetX + targetY * targetY;
				if (lengthSq > radius * radius)
				{
					float scale = radius / MathF.Sqrt(lengthSq);
					resultX = targetX * scale;
					resultY = targetY * scale;
				}
				else
				{
					resultX = targetX;
					resultY = targetY;
				}
			}

			for (int i = 0; i < count; i++)
			{
				ref readonly OrcaLine line = ref lines[i];
				if ((resultX - line.Point.X) * line.Normal.X + (resultY - line.Point.Y) * line.Normal.Y >= 0f)
				{
					continue;
				}

				float keptX = resultX;
				float keptY = resultY;
				if (!OnEdge(lines, i, radius, targetX, targetY, direction, ref resultX, ref resultY))
				{
					resultX = keptX;
					resultY = keptY;
					return i;
				}
			}

			return count;
		}

		// Nothing satisfies every line: the point that breaks the neighbours' lines by the least (the largest breach as
		// small as it gets), the first `hard` lines (walls) still kept. For each line broken by more than the worst so
		// far: among the points that break no earlier line by more than this one (for each earlier line that is a half
		// plane: its edge is where the two breaches are equal), the one deepest into this line.
		[SkipLocalsInit]
		private static void Relax(ReadOnlySpan<OrcaLine> lines, int count, int hard, int from, float radius, ref float resultX, ref float resultY)
		{
			Span<OrcaLine> equal = stackalloc OrcaLine[count];
			lines.Slice(0, hard).CopyTo(equal);
			float worst = 0f;
			for (int i = Math.Max(from, hard); i < count; i++)
			{
				ref readonly OrcaLine line = ref lines[i];
				float nx = line.Normal.X;
				float ny = line.Normal.Y;
				float offset = line.Point.X * nx + line.Point.Y * ny;
				if (offset - (resultX * nx + resultY * ny) <= worst)
				{
					continue;
				}

				int made = hard;
				for (int j = hard; j < i; j++)
				{
					ref readonly OrcaLine other = ref lines[j];
					// Breach of the other <= breach of this one: v . (n_other - n) >= q . n_other - p . n.
					float ex = other.Normal.X - nx;
					float ey = other.Normal.Y - ny;
					float lengthSq = ex * ex + ey * ey;
					if (lengthSq < Epsilon)
					{
						// The same way: their breaches differ by a constant, one of them never decides.
						continue;
					}

					float inv = 1f / MathF.Sqrt(lengthSq);
					float distance = (other.Point.X * other.Normal.X + other.Point.Y * other.Normal.Y - offset) * inv;
					ex *= inv;
					ey *= inv;
					ref OrcaLine edge = ref equal[made++];
					edge.Normal = new Vector2(ex, ey);
					edge.Point = new Vector2(ex * distance, ey * distance);
				}

				float keptX = resultX;
				float keptY = resultY;
				if (Program(equal, made, radius, nx, ny, true, ref resultX, ref resultY) < made)
				{
					// Only by rounding: the answer so far stands.
					resultX = keptX;
					resultY = keptY;
				}

				worst = offset - (resultX * nx + resultY * ny);
			}
		}
	}
}
