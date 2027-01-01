using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace LELEngine
{
	/// <summary>
	///     What a file holds, for the stamps of the Library's caches, the same in every checkout of a project: git may write a
	///     text file with CRLF in one and with LF in another (a worktree beside an older clone, two machines), and gives it
	///     another time in each. A text file counts as its text with LF; a file with a zero byte among its first 8000 is
	///     binary, as git decides it, and counts as it is.
	/// </summary>
	internal static class FileContents
	{
		#region PublicMethods

		/// <summary>
		///     The size and SHA-256 of the contents: first the one that counts, then those the same text has with other line
		///     ends (CRLF, and as it is when it mixes them), which stamps written before this took. One for a binary file.
		/// </summary>
		public static List<(long Length, string Hash)> Forms(string file)
		{
			using FileStream stream = File.OpenRead(file);
			var start = new byte[(int)Math.Min(stream.Length, 8000)];
			stream.ReadExactly(start);
			stream.Position = 0;
			if (Array.IndexOf(start, (byte)0) >= 0)
			{
				return new List<(long, string)> { (stream.Length, Convert.ToHexString(SHA256.HashData(stream))) };
			}

			var bytes = new byte[stream.Length];
			stream.ReadExactly(bytes);
			return Forms(bytes);
		}

		/// <summary><see cref="Forms(string)" /> of a text file's bytes.</summary>
		public static List<(long Length, string Hash)> Forms(byte[] text)
		{
			byte[] unix = WithLF(text);
			var forms = new List<(long, string)>();
			Add(unix);
			Add(WithCRLF(unix));
			Add(text);
			return forms;

			void Add(byte[] bytes)
			{
				(long, string) form = (bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)));
				if (!forms.Contains(form))
				{
					forms.Add(form);
				}
			}
		}

		/// <summary>A text with LF for every CRLF.</summary>
		public static byte[] WithLF(byte[] text)
		{
			int length = 0;
			var result = new byte[text.Length];
			for (int i = 0; i < text.Length; i++)
			{
				if (text[i] != (byte)'\r' || i + 1 == text.Length || text[i + 1] != (byte)'\n')
				{
					result[length++] = text[i];
				}
			}

			return result.AsSpan(0, length).ToArray();
		}

		#endregion

		#region PrivateMethods

		private static byte[] WithCRLF(byte[] unix)
		{
			var result = new byte[unix.Length + unix.AsSpan().Count((byte)'\n')];
			int length = 0;
			foreach (byte b in unix)
			{
				if (b == (byte)'\n')
				{
					result[length++] = (byte)'\r';
				}

				result[length++] = b;
			}

			return result;
		}

		#endregion
	}
}
