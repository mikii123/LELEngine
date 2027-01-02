using System;
using System.Collections.Generic;
using System.Text;
using LELEngine.Graphics;
using LELEngine.UIElements;

namespace LELEngine.Rendering
{
	/// <summary>
	///     The characters an <see cref="AsciiRenderer" /> draws with, as the GPU needs them: an atlas of their coverage, every
	///     character drawn at the size of a cell (its pixels are the output's: nothing is scaled), and a table of how much
	///     of each of a cell's 3 x 4 regions every character covers, against the most any of them does. The picture's
	///     characters come first, the outlines' after them. Made on the CPU when the font, the characters or the cell's size
	///     change.
	/// </summary>
	internal sealed class AsciiGlyphs
	{
		#region PublicFields

		public const int RegionColumns = 3;
		public const int RegionRows = 4;

		/// <summary>The most characters of a set (the shader compares every cell with all of them).</summary>
		public const int MaxCharacters = 512;

		/// <summary>A cell's size in output pixels: the width is the font's for the height.</summary>
		public int CellWidth { get; private set; }

		public int CellHeight { get; private set; }

		/// <summary>The picture's characters: the first rows of the table.</summary>
		public int Count { get; private set; }

		/// <summary>The outlines' characters: the rows after them.</summary>
		public int EdgeCount { get; private set; }

		/// <summary>Characters beside one another in the atlas.</summary>
		public int Columns { get; private set; }

		/// <summary>The characters' coverage (R8), a cell each, rows from the top.</summary>
		public GpuTexture Atlas { get; private set; }

		/// <summary>A row per character: three texels of regions, then the mean in the fourth's red.</summary>
		public GpuTexture Table { get; private set; }

		#endregion

		#region PrivateFields

		private const int Regions = RegionColumns * RegionRows;

		private readonly List<int> codepoints = new List<int>();
		private FontAsset font;
		private string characters;
		private string edgeCharacters;
		private int requestedHeight;
		private float glyphScale;

		#endregion

		#region PublicMethods

		/// <summary>
		///     Makes the characters' textures when anything about them changed. False when there is nothing to draw with (no
		///     font, or none of the characters is in it).
		/// </summary>
		public bool Update(FontAsset font, string characters, string edgeCharacters, int cellHeight, float glyphScale)
		{
			if (font == this.font && characters == this.characters && edgeCharacters == this.edgeCharacters && cellHeight == requestedHeight && glyphScale == this.glyphScale)
			{
				return Atlas != null;
			}

			this.font = font;
			this.characters = characters;
			this.edgeCharacters = edgeCharacters;
			requestedHeight = cellHeight;
			this.glyphScale = glyphScale;
			Release();
			if (font == null)
			{
				return false;
			}

			codepoints.Clear();
			AddCharacters(characters, 0);
			int pictures = codepoints.Count;
			AddCharacters(edgeCharacters, pictures);

			// A line of text at the font's own spacing fills the cell's height; the cell is as wide as a character then.
			CellHeight = Math.Max(1, cellHeight);
			float line = (font.ascender - font.descender) / (float)font.unitsPerEm;
			float pixelsPerEm = CellHeight * glyphScale / line;
			CellWidth = Math.Max(1, (int)MathF.Round(font.WidestAdvance(codepoints) * pixelsPerEm));
			// The line centred in the cell: a larger glyph scale cuts as much above as below.
			float baseline = CellHeight * 0.5f + (font.ascender + font.descender) * 0.5f / font.unitsPerEm * pixelsPerEm;

			int cellPixels = CellWidth * CellHeight;
			var drawn = new List<float[]>(codepoints.Count);
			for (int i = 0; i < codepoints.Count;)
			{
				var coverage = new float[cellPixels];
				if (font.RenderCell(codepoints[i], pixelsPerEm, CellWidth, CellHeight, baseline, coverage))
				{
					drawn.Add(coverage);
					i++;
					continue;
				}

				// No font has it: left out, as if it were not in the set.
				codepoints.RemoveAt(i);
				if (i < pictures)
				{
					pictures--;
				}
			}

			Count = pictures;
			EdgeCount = codepoints.Count - pictures;
			if (Count == 0)
			{
				return false;
			}

			MakeAtlas(drawn);
			MakeTable(drawn);
			return true;
		}

		/// <summary>The character of a row of the table (what a cell's texel names).</summary>
		public int CodepointOf(int index)
		{
			return index >= 0 && index < codepoints.Count ? codepoints[index] : ' ';
		}

		public void Release()
		{
			Atlas?.Dispose();
			Atlas = null;
			Table?.Dispose();
			Table = null;
			Count = 0;
			EdgeCount = 0;
		}

		#endregion

		#region PrivateMethods

		/// <summary>The characters of a text after <paramref name="from" />, each once, no control characters.</summary>
		private void AddCharacters(string text, int from)
		{
			foreach (Rune rune in (text ?? "").EnumerateRunes())
			{
				if (codepoints.Count - from >= MaxCharacters)
				{
					return;
				}

				if (!Rune.IsControl(rune) && codepoints.IndexOf(rune.Value, from) < 0)
				{
					codepoints.Add(rune.Value);
				}
			}
		}

		private void MakeAtlas(List<float[]> drawn)
		{
			Columns = Math.Max(1, (int)MathF.Ceiling(MathF.Sqrt(drawn.Count * CellHeight / (float)CellWidth)));
			int rows = (drawn.Count + Columns - 1) / Columns;
			int width = Columns * CellWidth;
			var pixels = new byte[width * rows * CellHeight];
			for (int i = 0; i < drawn.Count; i++)
			{
				int left = i % Columns * CellWidth;
				int top = i / Columns * CellHeight;
				for (int y = 0; y < CellHeight; y++)
				{
					for (int x = 0; x < CellWidth; x++)
					{
						pixels[(top + y) * width + left + x] = (byte)Math.Clamp((int)(drawn[i][y * CellWidth + x] * 255f + 0.5f), 0, 255);
					}
				}
			}

			Atlas = Gfx.Device.CreateTexture(TextureDescriptor.Texture2D(TextureFormat.R8, width, rows * CellHeight, 1, TextureUsage.Sampled, "ASCII glyph atlas"));
			Atlas.Sampler = Samplers.PointClamp;
			Atlas.SetData<byte>(0, pixels);
		}

		private void MakeTable(List<float[]> drawn)
		{
			var regions = new float[drawn.Count * Regions];
			var means = new float[drawn.Count];
			var most = new float[Regions];
			float mostMean = 0f;
			for (int i = 0; i < drawn.Count; i++)
			{
				Span<float> row = regions.AsSpan(i * Regions, Regions);
				means[i] = MeasureRegions(drawn[i], CellWidth, CellHeight, row);
				if (i < Count)
				{
					mostMean = Math.Max(mostMean, means[i]);
					for (int r = 0; r < Regions; r++)
					{
						most[r] = Math.Max(most[r], row[r]);
					}
				}
			}

			// White is what the fullest characters cover, in every region. A region none of them reaches well (above the
			// capitals, under the baseline) is not blown up into noise.
			float floor = 0f;
			foreach (float value in most)
			{
				floor = Math.Max(floor, value * 0.25f);
			}

			floor = Math.Max(floor, 1e-4f);
			var texels = new float[drawn.Count * (RegionColumns + 1) * 4];
			for (int i = 0; i < drawn.Count; i++)
			{
				int to = i * (RegionColumns + 1) * 4;
				if (i < Count)
				{
					for (int r = 0; r < Regions; r++)
					{
						texels[to + r] = regions[i * Regions + r] / Math.Max(most[r], floor);
					}

					texels[to + Regions] = means[i] / Math.Max(mostMean, 1e-4f);
				}
				else
				{
					// An outline is compared by which way its line runs, not by what it covers.
					(texels[to], texels[to + 1], texels[to + 2]) = MeasureLine(drawn[i], CellWidth, CellHeight);
				}
			}

			Table = Gfx.Device.CreateTexture(TextureDescriptor.Texture2D(TextureFormat.RGBA32F, RegionColumns + 1, drawn.Count, 1, TextureUsage.Sampled, "ASCII glyph table"));
			Table.Sampler = Samplers.PointClamp;
			Table.SetData<float>(0, texels);
		}

		/// <summary>The mean coverage of each region of a cell (a pixel across two regions counts in both, by its share); returns the cell's mean.</summary>
		internal static float MeasureRegions(ReadOnlySpan<float> coverage, int width, int height, Span<float> regions)
		{
			float total = 0f;
			for (int r = 0; r < Regions; r++)
			{
				float left = r % RegionColumns * width / (float)RegionColumns;
				float right = left + width / (float)RegionColumns;
				float top = r / RegionColumns * height / (float)RegionRows;
				float bottom = top + height / (float)RegionRows;
				float sum = 0f;
				for (int y = (int)top; y < Math.Min(height, (int)MathF.Ceiling(bottom)); y++)
				{
					float down = Math.Min(y + 1, bottom) - Math.Max(y, top);
					for (int x = (int)left; x < Math.Min(width, (int)MathF.Ceiling(right)); x++)
					{
						float across = Math.Min(x + 1, right) - Math.Max(x, left);
						sum += coverage[y * width + x] * Math.Max(across, 0f) * Math.Max(down, 0f);
					}
				}

				regions[r] = sum / ((right - left) * (bottom - top));
				total += regions[r];
			}

			return total / Regions;
		}

		/// <summary>
		///     Which way a character runs and how high it lies: the doubled angle's direction (1, 0 level; -1, 0 upright),
		///     shorter the less of a line it is, and its mean height from the cell's top in cell heights. Engine/Ascii.shader's
		///     Line is the same for what the scene shows in a cell.
		/// </summary>
		private static (float X, float Y, float Height) MeasureLine(ReadOnlySpan<float> coverage, int width, int height)
		{
			float weight = 0f, sumX = 0f, sumY = 0f, sumXX = 0f, sumYY = 0f, sumXY = 0f;
			for (int row = 0; row < height; row++)
			{
				for (int column = 0; column < width; column++)
				{
					float covered = coverage[row * width + column];
					float x = (column + 0.5f) / height;
					float y = (row + 0.5f) / height;
					weight += covered;
					sumX += covered * x;
					sumY += covered * y;
					sumXX += covered * x * x;
					sumYY += covered * y * y;
					sumXY += covered * x * y;
				}
			}

			if (weight < 1e-4f)
			{
				return (0f, 0f, 0.5f);
			}

			float meanX = sumX / weight;
			float meanY = sumY / weight;
			float xx = sumXX / weight - meanX * meanX;
			float yy = sumYY / weight - meanY * meanY;
			float xy = sumXY / weight - meanX * meanY;
			float size = Math.Max(xx + yy, 1e-6f);
			return ((xx - yy) / size, 2f * xy / size, meanY);
		}

		#endregion
	}
}
