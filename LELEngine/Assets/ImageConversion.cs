using System;
using System.IO;
using System.IO.Compression;

namespace LELEngine
{
	/// <summary>
	///     Pixels to image files (Unity's ImageConversion): a PNG of 8-bit RGBA pixels, for code that writes images
	///     (screenshots, baked textures, generated assets).
	/// </summary>
	public static class ImageConversion
	{
		#region PrivateFields

		private static readonly uint[] crcTable = BuildCrcTable();

		#endregion

		#region PublicMethods

		/// <summary>
		///     The image as a PNG file's bytes. <paramref name="rgba" /> holds 8 bits per channel, the top row first, or the
		///     bottom row first with <paramref name="bottomUp" /> (how imported textures are stored).
		///     <para>
		///         Plain: every row unfiltered, the fastest compression (a screenshot written in a frame). With
		///         <paramref name="compact" /> each row takes the PNG filter that leaves it smallest, an image without
		///         transparency is stored as RGB and the compression works harder: several times slower, and a file a half to a
		///         fifth of the size for smooth images (what is kept in a project).
		///     </para>
		/// </summary>
		public static byte[] EncodeToPNG(byte[] rgba, int width, int height, bool bottomUp = false, bool compact = false)
		{
			if (width <= 0 || height <= 0)
			{
				throw new ArgumentException("An image needs a width and a height.");
			}

			if (rgba == null || rgba.Length < (long)width * height * 4)
			{
				throw new ArgumentException("The pixel buffer is smaller than width x height x 4.");
			}

			bool opaque = compact && IsOpaque(rgba, width * height);
			using var output = new MemoryStream();
			output.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

			byte[] header = new byte[13];
			WriteBigEndian(header, 0, (uint)width);
			WriteBigEndian(header, 4, (uint)height);
			header[8] = 8; // bit depth
			header[9] = (byte)(opaque ? 2 : 6); // RGB, or RGBA
			WriteChunk(output, "IHDR", header);

			using (var compressed = new MemoryStream())
			{
				using (var zlib = new ZLibStream(compressed, compact ? CompressionLevel.Optimal : CompressionLevel.Fastest, true))
				{
					if (compact)
					{
						WriteFilteredRows(zlib, rgba, width, height, bottomUp, opaque ? 3 : 4);
					}
					else
					{
						int row = width * 4;
						for (int y = 0; y < height; y++)
						{
							zlib.WriteByte(0);
							zlib.Write(rgba, (bottomUp ? height - 1 - y : y) * row, row);
						}
					}
				}

				WriteChunk(output, "IDAT", compressed.ToArray());
			}

			WriteChunk(output, "IEND", Array.Empty<byte>());
			return output.ToArray();
		}

		/// <summary>
		///     A texture's pixels as a PNG file's bytes, its top row first; null when it has no 8-bit pixels to read (an HDR
		///     texture, a build's compressed one).
		/// </summary>
		public static byte[] EncodeToPNG(Texture2D texture, bool compact = false)
		{
			byte[] pixels = texture?.GetRawPixels();
			return pixels != null ? EncodeToPNG(pixels, texture.width, texture.height, texture.bottomUp, compact) : null;
		}

		#endregion

		#region PrivateMethods

		private static bool IsOpaque(byte[] rgba, int pixels)
		{
			for (int i = 0; i < pixels; i++)
			{
				if (rgba[i * 4 + 3] != 255)
				{
					return false;
				}
			}

			return true;
		}

		// Every row with the filter of the five that leaves the smallest sum of its bytes read as signed (the PNG
		// specification's heuristic): smooth rows become runs of small numbers, which is what the compression is good at.
		private static void WriteFilteredRows(Stream zlib, byte[] rgba, int width, int height, bool bottomUp, int channels)
		{
			int length = width * channels;
			byte[] current = new byte[length];
			byte[] previous = new byte[length];
			byte[][] filtered = new byte[5][];
			for (int f = 0; f < 5; f++)
			{
				filtered[f] = new byte[length];
			}

			for (int y = 0; y < height; y++)
			{
				int source = (bottomUp ? height - 1 - y : y) * width * 4;
				if (channels == 4)
				{
					Buffer.BlockCopy(rgba, source, current, 0, length);
				}
				else
				{
					for (int x = 0, at = 0; x < width; x++, source += 4, at += 3)
					{
						current[at] = rgba[source];
						current[at + 1] = rgba[source + 1];
						current[at + 2] = rgba[source + 2];
					}
				}

				long[] sums = new long[5];
				for (int i = 0; i < length; i++)
				{
					int value = current[i];
					int left = i >= channels ? current[i - channels] : 0;
					int up = previous[i];
					int upLeft = i >= channels ? previous[i - channels] : 0;
					byte none = (byte)value;
					byte sub = (byte)(value - left);
					byte upward = (byte)(value - up);
					byte average = (byte)(value - ((left + up) >> 1));
					byte paeth = (byte)(value - Paeth(left, up, upLeft));
					filtered[0][i] = none;
					filtered[1][i] = sub;
					filtered[2][i] = upward;
					filtered[3][i] = average;
					filtered[4][i] = paeth;
					sums[0] += Size(none);
					sums[1] += Size(sub);
					sums[2] += Size(upward);
					sums[3] += Size(average);
					sums[4] += Size(paeth);
				}

				int best = 0;
				for (int f = 1; f < 5; f++)
				{
					if (sums[f] < sums[best])
					{
						best = f;
					}
				}

				zlib.WriteByte((byte)best);
				zlib.Write(filtered[best], 0, length);
				(current, previous) = (previous, current);
			}
		}

		// A filtered byte's size read as a signed number: 255 is one step from zero, 128 the furthest there is.
		private static int Size(byte value)
		{
			return value < 128 ? value : 256 - value;
		}

		private static int Paeth(int left, int up, int upLeft)
		{
			int estimate = left + up - upLeft;
			int toLeft = Math.Abs(estimate - left);
			int toUp = Math.Abs(estimate - up);
			int toUpLeft = Math.Abs(estimate - upLeft);
			return toLeft <= toUp && toLeft <= toUpLeft ? left : toUp <= toUpLeft ? up : upLeft;
		}

		private static void WriteChunk(Stream output, string type, byte[] data)
		{
			byte[] length = new byte[4];
			WriteBigEndian(length, 0, (uint)data.Length);
			output.Write(length);
			byte[] typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
			output.Write(typeBytes);
			output.Write(data);
			uint crc = Crc(Crc(0xFFFFFFFFu, typeBytes), data) ^ 0xFFFFFFFFu;
			byte[] crcBytes = new byte[4];
			WriteBigEndian(crcBytes, 0, crc);
			output.Write(crcBytes);
		}

		private static uint Crc(uint crc, byte[] data)
		{
			foreach (byte b in data)
			{
				crc = crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
			}

			return crc;
		}

		private static uint[] BuildCrcTable()
		{
			var table = new uint[256];
			for (uint n = 0; n < 256; n++)
			{
				uint c = n;
				for (int k = 0; k < 8; k++)
				{
					c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
				}

				table[n] = c;
			}

			return table;
		}

		private static void WriteBigEndian(byte[] buffer, int offset, uint value)
		{
			buffer[offset] = (byte)(value >> 24);
			buffer[offset + 1] = (byte)(value >> 16);
			buffer[offset + 2] = (byte)(value >> 8);
			buffer[offset + 3] = (byte)value;
		}

		#endregion
	}
}
