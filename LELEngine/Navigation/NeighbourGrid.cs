using System;
using System.Runtime.CompilerServices;
using LELEngine.Mathematics;

namespace LELEngine.Navigation
{
	/// <summary>
	///     Bodies on a plane, for "the nearest few within a range" without looking at every one (the neighbours
	///     <see cref="Orca.Solve" /> is given): each a point with an extent (its size round the point; the distance to a body
	///     is the distance to the point less the extent). Filled anew each step: <see cref="Clear" />, <see cref="Add" /> for
	///     every body, <see cref="Build" />, then any number of <see cref="Nearest" /> queries, which only read (they may run
	///     on several threads at once).
	///     <para>
	///         Square cells, hashed (the plane has no bounds), the bodies sorted by cell with a counting sort: no allocation
	///         once the arrays have grown to the largest count. A query looks at the cells ring by ring outwards from its
	///         point and stops as soon as it holds as many as asked for and no further ring could hold a nearer one: in a
	///         dense crowd it sees a few dozen bodies, whatever the range. With few bodies (up to <see cref="LinearBelow" />),
	///         or a range that covers more cells than there are bodies, it looks at all of them instead: cheaper than the
	///         cells. The answer is the same either way, whatever order the bodies were met in.
	///     </para>
	/// </summary>
	public sealed class NeighbourGrid
	{
		/// <summary>Up to this many bodies no cells are built: every query looks at all of them.</summary>
		public const int LinearBelow = 24;

		private float[] xs = new float[32];
		private float[] ys = new float[32];
		private float[] extents = new float[32];
		private int[] cellX = new int[32];
		private int[] cellY = new int[32];
		private int[] order = new int[32];
		private int[] starts = Array.Empty<int>();
		private int count;
		private int mask;
		private float cellSize = 1f;
		private float invCell = 1f;
		private float maxExtent;
		private bool cells;

		/// <summary>Bodies added since the last <see cref="Clear" />.</summary>
		public int Count => count;

		/// <summary>The cells' size, from the last <see cref="Clear" />.</summary>
		public float CellSize => cellSize;

		/// <summary>
		///     Empties it. <paramref name="cellSize" />: about how far the nearest few usually are (a few times the bodies'
		///     spacing in a crowd; the queries' range when bodies are sparse): smaller cells cost empty ones looked at, larger
		///     ones bodies looked at that are too far.
		/// </summary>
		public void Clear(float cellSize)
		{
			count = 0;
			maxExtent = 0f;
			cells = false;
			this.cellSize = MathF.Max(1e-3f, cellSize);
			invCell = 1f / this.cellSize;
		}

		/// <summary>Adds a body; returns its index (0, 1, 2, ... in the order added).</summary>
		public int Add(Vector2 position, float extent = 0f)
		{
			if (count == xs.Length)
			{
				int size = count * 2;
				Array.Resize(ref xs, size);
				Array.Resize(ref ys, size);
				Array.Resize(ref extents, size);
				Array.Resize(ref cellX, size);
				Array.Resize(ref cellY, size);
				Array.Resize(ref order, size);
			}

			int index = count++;
			xs[index] = position.X;
			ys[index] = position.Y;
			extents[index] = extent;
			if (extent > maxExtent)
			{
				maxExtent = extent;
			}

			cells = false;
			return index;
		}

		/// <summary>Where body <paramref name="index" /> was added.</summary>
		public Vector2 Position(int index) => new Vector2(xs[index], ys[index]);

		/// <summary>Sorts the bodies into their cells; after the last <see cref="Add" />, before the queries.</summary>
		public void Build()
		{
			cells = false;
			if (count <= LinearBelow)
			{
				return;
			}

			int buckets = 16;
			while (buckets < count * 2)
			{
				buckets <<= 1;
			}

			if (starts.Length < buckets + 1)
			{
				starts = new int[buckets + 1];
			}
			else
			{
				Array.Clear(starts, 0, buckets + 1);
			}

			mask = buckets - 1;
			for (int i = 0; i < count; i++)
			{
				int x = (int)MathF.Floor(xs[i] * invCell);
				int y = (int)MathF.Floor(ys[i] * invCell);
				cellX[i] = x;
				cellY[i] = y;
				starts[Bucket(x, y)]++;
			}

			// Counts to ends, then each body placed from the back: the starts are left, and a bucket keeps its bodies in the
			// order they were added.
			int total = 0;
			for (int i = 0; i < buckets; i++)
			{
				total += starts[i];
				starts[i] = total;
			}

			starts[buckets] = count;
			for (int i = count - 1; i >= 0; i--)
			{
				order[--starts[Bucket(cellX[i], cellY[i])]] = i;
			}

			cells = true;
		}

		/// <summary>
		///     The bodies within <paramref name="range" /> of <paramref name="at" /> (to their extents), nearest first, as many
		///     as <paramref name="found" /> holds; <paramref name="distances" /> (as long at least) gets each one's distance,
		///     0 for a body whose extent holds the point. <paramref name="skip" />: an index left out (the asker's own), or -1.
		///     Returns how many.
		/// </summary>
		public int Nearest(Vector2 at, float range, int skip, Span<int> found, Span<float> distances)
		{
			int capacity = Math.Min(found.Length, distances.Length);
			if (capacity == 0 || count == 0)
			{
				return 0;
			}

			int taken = 0;
			float reach = range + maxExtent;
			if (cells)
			{
				// A body within reach lies at most this many cells from the point's own.
				float span = MathF.Ceiling(reach * invCell);
				if ((2f * span + 1f) * (2f * span + 1f) < count)
				{
					int rings = (int)span;
					int cx = (int)MathF.Floor(at.X * invCell);
					int cy = (int)MathF.Floor(at.Y * invCell);
					Visit(cx, cy, at, range, skip, found, distances, capacity, ref taken);
					for (int ring = 1; ring <= rings; ring++)
					{
						// Whatever the rings from here on hold is at least (ring - 1) cells away, less its extent.
						if (taken == capacity && distances[taken - 1] + maxExtent < (ring - 1) * cellSize)
						{
							break;
						}

						for (int x = cx - ring; x <= cx + ring; x++)
						{
							Visit(x, cy - ring, at, range, skip, found, distances, capacity, ref taken);
							Visit(x, cy + ring, at, range, skip, found, distances, capacity, ref taken);
						}

						for (int y = cy - ring + 1; y < cy + ring; y++)
						{
							Visit(cx - ring, y, at, range, skip, found, distances, capacity, ref taken);
							Visit(cx + ring, y, at, range, skip, found, distances, capacity, ref taken);
						}
					}

					return taken;
				}
			}

			for (int index = 0; index < count; index++)
			{
				if (index != skip)
				{
					Take(index, at, range, found, distances, capacity, ref taken);
				}
			}

			return taken;
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		private int Bucket(int x, int y) => ((x * 73856093) ^ (y * 19349663)) & mask;

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		private void Visit(int x, int y, Vector2 at, float range, int skip, Span<int> found, Span<float> distances, int capacity, ref int taken)
		{
			// Most cells are empty: only that is decided here, in the caller's loop.
			int bucket = Bucket(x, y);
			int start = starts[bucket];
			int end = starts[bucket + 1];
			if (start != end)
			{
				VisitBucket(start, end, x, y, at, range, skip, found, distances, capacity, ref taken);
			}
		}

		private void VisitBucket(int start, int end, int x, int y, Vector2 at, float range, int skip, Span<int> found, Span<float> distances, int capacity, ref int taken)
		{
			for (int k = start; k < end; k++)
			{
				int index = order[k];
				// A bucket may hold other cells' bodies too (the hash): each is taken with its own cell only.
				if (cellX[index] == x && cellY[index] == y && index != skip)
				{
					Take(index, at, range, found, distances, capacity, ref taken);
				}
			}
		}

		private void Take(int index, Vector2 at, float range, Span<int> found, Span<float> distances, int capacity, ref int taken)
		{
			float dx = xs[index] - at.X;
			float dy = ys[index] - at.Y;
			float extent = extents[index];
			// Once as many as asked for are found, only one nearer than the furthest of them counts: most are turned away
			// here, by their squared distance, with no square root.
			float limit = (taken == capacity ? MathF.Min(range, distances[taken - 1]) : range) + extent;
			float distSq = dx * dx + dy * dy;
			if (distSq > limit * limit)
			{
				return;
			}

			float distance = MathF.Max(0f, MathF.Sqrt(distSq) - extent);
			if (taken == capacity && (distance > distances[taken - 1] || (distance == distances[taken - 1] && index > found[taken - 1])))
			{
				return;
			}

			// Into its place by distance (equal distances: the lower index first, whatever order the cells gave them in).
			int place = taken < capacity ? taken++ : taken - 1;
			while (place > 0 && (distances[place - 1] > distance || (distances[place - 1] == distance && found[place - 1] > index)))
			{
				found[place] = found[place - 1];
				distances[place] = distances[place - 1];
				place--;
			}

			found[place] = index;
			distances[place] = distance;
		}
	}
}
