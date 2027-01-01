using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using LELEngine.Graphics;

namespace LELEngine.Shaders
{
	/// <summary>
	///     Linked programs kept as the driver's own binaries (glGetProgramBinary, GL 4.1) on this machine: a program whose
	///     stage sources this driver has linked before loads its binary instead of compiling (a game's later starts
	///     compile nothing). A file per program, named by a hash of its stage sources (preamble included, so every
	///     variant and GPU feature has its own), in a folder per driver (vendor, renderer, version); a binary the driver
	///     refuses (an update the name does not show) is compiled again and replaced. Files unused for
	///     <see cref="UnusedDays" /> days and the folders of all but the last few drivers are deleted when the cache starts.
	///     Off until <see cref="Folder" /> is set (the player sets it, the editor to the open project's Library;
	///     <see cref="ShaderProgram" /> uses it for every program: loaded from files, generated, built in).
	/// </summary>
	public static class ProgramBinaryCache
	{
		#region PublicFields

		/// <summary>Days a binary stays without being loaded.</summary>
		public const int UnusedDays = 60;

		/// <summary>
		///     The cache's root folder (null: no cache). Set before the first program is built; set to another folder later
		///     (the editor opening a project: its binaries are the project's Library's) the cache starts over there with the
		///     next program. Main thread, while no program builds.
		/// </summary>
		public static string Folder
		{
			get => folder;
			set
			{
				lock (startLock)
				{
					if (string.Equals(folder, value, StringComparison.OrdinalIgnoreCase))
					{
						return;
					}

					folder = value;
					started = false;
					DriverFolder = null;
				}
			}
		}

		/// <summary>
		///     The root of the device's own caches, which keep what the driver made of programs rather than the programs
		///     (Vulkan's pipeline cache), in a folder per driver like the binaries; null: the binaries' folder. The editor
		///     keeps them per machine and the binaries per project: they depend on no project, and the device reads them once,
		///     with its first pipeline.
		/// </summary>
		public static string DeviceCacheFolder { get; set; }

		/// <summary>The current driver's folder of the device's caches (<see cref="DeviceCacheFolder" />); null: none.</summary>
		public static string DeviceDriverFolder
		{
			get
			{
				if (DeviceCacheFolder == null)
				{
					return Enabled ? DriverFolder : null;
				}

				try
				{
					DeviceCapabilities capabilities = GraphicsDevice.Current.Capabilities;
					string driverFolder = Path.Combine(DeviceCacheFolder, FolderNameOf(capabilities.DriverIdentity));
					Directory.CreateDirectory(driverFolder);
					// Dates the folder's last use, as the binaries' folders (their clean-up keeps the last few drivers').
					File.WriteAllText(Path.Combine(driverFolder, "driver.txt"), capabilities.DriverIdentity + "\n");
					return driverFolder;
				}
				catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
				{
					Debug.LogWarning("[ShaderCache] Cannot use " + DeviceCacheFolder + ": " + e.Message);
					return null;
				}
			}
		}

		/// <summary>Programs loaded from the cache since the start.</summary>
		public static int Loaded => loaded;

		/// <summary>Programs compiled and saved to the cache since the start.</summary>
		public static int Saved => saved;

		/// <summary>Binaries the driver no longer accepted (compiled again).</summary>
		public static int Refused => refused;

		/// <summary>The current driver's folder once the cache started (null: off or not available).</summary>
		public static string DriverFolder { get; private set; }

		#endregion

		#region PrivateFields

		private static readonly byte[] Magic = Encoding.ASCII.GetBytes("LELPBIN1");

		// Link state a binary carries besides the sources: the fixed attribute locations (VertexLayout). Bump when it changes.
		private const string LinkState = "attributes 1";

		// Driver folders kept (a laptop switching between its GPUs uses two).
		private const int KeptDrivers = 3;

		private static string folder;
		private static volatile bool started;
		private static bool warned;
		private static int loaded;
		private static int saved;
		private static int refused;

		// The start (driver folder, clean-up) once: the main thread and the shader compile thread both build programs.
		private static readonly object startLock = new object();

		#endregion

		#region PublicMethods

		/// <summary>The cache works: a folder is set and the driver offers a binary format (call with the GL context current).</summary>
		public static bool Enabled
		{
			get
			{
				Start();
				return DriverFolder != null;
			}
		}

		/// <summary>The cache key of a program: a hash of its stages' types and final sources.</summary>
		public static string Key(IEnumerable<KeyValuePair<ShaderStage, string>> stages)
		{
			using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
			{
				hash.AppendData(Encoding.UTF8.GetBytes(LinkState));
				foreach (KeyValuePair<ShaderStage, string> stage in stages)
				{
					hash.AppendData(Encoding.UTF8.GetBytes("\n" + (int)stage.Key + "\n"));
					hash.AppendData(Encoding.UTF8.GetBytes(stage.Value));
				}

				return Convert.ToHexString(hash.GetHashAndReset());
			}
		}

		/// <summary>
		///     A finished, linked program from the binary saved under <paramref name="key" />; null when there is none or
		///     the device refused it or could not link it (the file is deleted).
		/// </summary>
		public static GpuProgram TryLoad(ProgramDescriptor descriptor, string key)
		{
			string file = FileOf(key);
			if (file == null || !File.Exists(file))
			{
				return null;
			}

			try
			{
				byte[] data = File.ReadAllBytes(file);
				if (data.Length < Magic.Length + 8 || !data.AsSpan(0, Magic.Length).SequenceEqual(Magic))
				{
					File.Delete(file);
					return null;
				}

				int length = BitConverter.ToInt32(data, Magic.Length + 4);
				if (length <= 0 || length > data.Length - Magic.Length - 8)
				{
					File.Delete(file);
					return null;
				}

				// The device's binary: the four bytes of its format, then the bytes (the file keeps the length between).
				byte[] binary = new byte[length + 4];
				Array.Copy(data, Magic.Length, binary, 0, 4);
				Array.Copy(data, Magic.Length + 8, binary, 4, length);
				GpuProgram program = GraphicsDevice.Current.CreateProgramFromBinary(descriptor, binary);
				if (program != null)
				{
					// A device may link a binary on its own threads: the caller reads the uniforms at once, and a binary
					// that does not link after all compiles from its sources.
					program.Finish();
					if (!program.IsLinked)
					{
						program.Dispose();
						program = null;
					}
				}

				if (program == null)
				{
					System.Threading.Interlocked.Increment(ref refused);
					File.Delete(file);
					return null;
				}

				// Used now: kept by the clean-up of old binaries.
				File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
				System.Threading.Interlocked.Increment(ref loaded);
				return program;
			}
			catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
			{
				Warn("cannot read " + file + ": " + e.Message);
				return null;
			}
		}

		/// <summary>A binary is saved under <paramref name="key" /> (whether the driver still takes it shows when it loads).</summary>
		internal static bool Has(string key)
		{
			string file = FileOf(key);
			return file != null && File.Exists(file);
		}

		/// <summary>
		///     Saves a linked program's binary under <paramref name="key" />. <paramref name="later" />: it is read back now and
		///     its file written by a pool thread (a frame does not wait for the disk).
		/// </summary>
		public static void Save(GpuProgram program, string key, bool later = false)
		{
			string file = FileOf(key);
			if (file == null || program == null)
			{
				return;
			}

			// The device's binary: the four bytes of its format, then the bytes.
			byte[] binary = program.GetBinary();
			if (binary == null || binary.Length <= 4)
			{
				return;
			}

			if (later)
			{
				System.Threading.Tasks.Task.Run(() => Write(file, binary));
			}
			else
			{
				Write(file, binary);
			}
		}

		#endregion

		#region PrivateMethods

		private static void Write(string file, byte[] binary)
		{
			try
			{
				int written = binary.Length - 4;
				using (var stream = new MemoryStream(Magic.Length + 8 + written))
				{
					stream.Write(Magic, 0, Magic.Length);
					stream.Write(binary, 0, 4);
					stream.Write(BitConverter.GetBytes(written), 0, 4);
					stream.Write(binary, 4, written);

					// Written aside and moved in: another instance of the game never reads half a file.
					string temporary = file + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
					File.WriteAllBytes(temporary, stream.ToArray());
					File.Move(temporary, file, true);
				}

				System.Threading.Interlocked.Increment(ref saved);
			}
			catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
			{
				Warn("cannot write " + file + ": " + e.Message);
			}
		}

		private static string FileOf(string key)
		{
			return Enabled && key != null ? Path.Combine(DriverFolder, key + ".bin") : null;
		}

		// On first use (with the GL context): the driver's folder, and the clean-up of old binaries and drivers.
		private static void Start()
		{
			if (started || Folder == null)
			{
				return;
			}

			lock (startLock)
			{
				if (!started)
				{
					StartLocked();
					started = true;
				}
			}
		}

		private static void StartLocked()
		{
			try
			{
				DeviceCapabilities capabilities = GraphicsDevice.Current.Capabilities;
				if (!capabilities.ProgramBinaries)
				{
					Console.WriteLine("[ShaderCache] The driver offers no program binary format: shaders compile at every start");
					return;
				}

				string driver = capabilities.DriverIdentity;
				string driverFolder = Path.Combine(Folder, FolderNameOf(driver));
				Directory.CreateDirectory(driverFolder);
				File.WriteAllText(Path.Combine(driverFolder, "driver.txt"), driver + "\n");
				DriverFolder = driverFolder;
			}
			catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
			{
				Warn("cannot use " + Folder + ": " + e.Message);
				DriverFolder = null;
				return;
			}

			try
			{
				CleanUp();
			}
			catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
			{
				Debug.LogWarning("[ShaderCache] Cannot clean up " + Folder + ": " + e.Message);
			}
		}

		// A driver's folder: a hash of its identity.
		private static string FolderNameOf(string driverIdentity)
		{
			return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(driverIdentity))).Substring(0, 16);
		}

		private static void CleanUp()
		{
			DateTime oldest = DateTime.UtcNow.AddDays(-UnusedDays);
			foreach (string file in Directory.EnumerateFiles(DriverFolder, "*.bin"))
			{
				if (File.GetLastWriteTimeUtc(file) < oldest)
				{
					File.Delete(file);
				}
			}

			foreach (string temporary in Directory.EnumerateFiles(DriverFolder, "*.tmp"))
			{
				if (File.GetLastWriteTimeUtc(temporary) < DateTime.UtcNow.AddHours(-1))
				{
					File.Delete(temporary);
				}
			}

			// Only the cache's own driver folders (with a driver.txt, written at every start, which dates their last use);
			// this driver's counts as just used.
			IEnumerable<string> others = Directory.GetDirectories(Folder)
				.Where(folder => File.Exists(Path.Combine(folder, "driver.txt")))
				.Where(folder => !string.Equals(Path.GetFullPath(folder), Path.GetFullPath(DriverFolder), StringComparison.OrdinalIgnoreCase))
				.OrderByDescending(folder => File.GetLastWriteTimeUtc(Path.Combine(folder, "driver.txt")))
				.Skip(KeptDrivers - 1);
			foreach (string folder in others)
			{
				Directory.Delete(folder, true);
			}
		}

		private static void Warn(string message)
		{
			if (!warned)
			{
				warned = true;
				Debug.LogWarning("[ShaderCache] " + message + " (shaders compile instead)");
			}
		}

		#endregion
	}
}
