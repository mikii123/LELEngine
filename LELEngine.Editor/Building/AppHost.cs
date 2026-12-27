using System;
using System.IO;
using System.Text;

namespace LELEngine.Editor
{
	/// <summary>
	///     The player's app host: the native executable that starts LELEngine.Player.dll. The SDK writes the assembly's
	///     path, relative to the executable, into a fixed buffer of it (1024 bytes, zero filled); a build changes that path,
	///     so the executable stands alone in the game's folder and what it starts lies in a folder of its own.
	/// </summary>
	internal static class AppHost
	{
		#region PrivateFields

		private const int PathCapacity = 1024;

		#endregion

		#region PublicMethods

		/// <summary>
		///     Whether the path in the app host can be changed: a Windows or a Linux one. A macOS executable is signed when it
		///     is published, and a changed one no longer starts.
		/// </summary>
		public static bool CanRedirect(string host)
		{
			var magic = new byte[4];
			using (FileStream stream = File.OpenRead(host))
			{
				if (stream.ReadAtLeast(magic, magic.Length, false) < magic.Length)
				{
					return false;
				}
			}

			return IsWindows(magic) || (magic[0] == 0x7F && magic[1] == 'E' && magic[2] == 'L' && magic[3] == 'F');
		}

		/// <summary>Makes the app host start <paramref name="assembly" /> from <paramref name="folder" /> next to it.</summary>
		public static void Redirect(string host, string assembly, string folder)
		{
			byte[] image = File.ReadAllBytes(host);
			int at = FindPath(image, Encoding.UTF8.GetBytes(assembly));
			if (at < 0)
			{
				throw new InvalidDataException($"{Path.GetFileName(host)} does not hold the path of {assembly} where the .NET SDK writes it");
			}

			byte[] path = Encoding.UTF8.GetBytes(folder + (IsWindows(image) ? '\\' : '/') + assembly);
			if (path.Length >= PathCapacity)
			{
				throw new InvalidDataException($"the path {folder}/{assembly} is too long for {Path.GetFileName(host)}");
			}

			path.CopyTo(image, at);
			// Written over the file: a copy keeps its permissions (executable on Linux).
			File.WriteAllBytes(host, image);
		}

		#endregion

		#region PrivateMethods

		private static bool IsWindows(byte[] image)
		{
			return image[0] == 'M' && image[1] == 'Z';
		}

		/// <summary>Where the path's buffer starts: the name with zeros up to the buffer's end (the name alone also stands in the resources).</summary>
		private static int FindPath(byte[] image, byte[] name)
		{
			for (int start = 0; start + PathCapacity <= image.Length;)
			{
				int found = image.AsSpan(start).IndexOf(name);
				if (found < 0)
				{
					return -1;
				}

				int at = start + found;
				if (at + PathCapacity <= image.Length && image.AsSpan(at + name.Length, PathCapacity - name.Length).IndexOfAnyExcept((byte)0) < 0)
				{
					return at;
				}

				start = at + 1;
			}

			return -1;
		}

		#endregion
	}
}
