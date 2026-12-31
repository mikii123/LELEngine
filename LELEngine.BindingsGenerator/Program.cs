using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using LELEngine.BindingsGenerator.OpenGL;
using LELEngine.BindingsGenerator.Vulkan;

namespace LELEngine.BindingsGenerator
{
	/// <summary>
	///     Writes the engine's Vulkan and OpenGL bindings from Khronos' registries (<c>registries.json</c>).
	///     <list type="bullet">
	///         <item>no argument: writes the files under <c>LELEngine/Interop</c>;</item>
	///         <item><c>--check</c>: writes nothing, fails when a committed file is not what the generator writes;</item>
	///         <item>
	///             <c>layout-check FOLDER</c>: writes a C and a C# program into the folder that print the sizes, offsets and
	///             values of everything generated for Vulkan, each from its own language's view (see
	///             <see cref="VulkanLayoutCheck" />).
	///         </item>
	///     </list>
	/// </summary>
	internal static class Program
	{
		private const string Usage = "usage: dotnet run --project LELEngine.BindingsGenerator [-- --check | -- layout-check FOLDER]";

		private static int Main(string[] arguments)
		{
			try
			{
				if (arguments.Length == 0)
				{
					Write(Generate(out _));
					return 0;
				}

				if (arguments.Length == 1 && arguments[0] == "--check")
				{
					return Check(Generate(out _)) ? 0 : 1;
				}

				if (arguments.Length == 2 && arguments[0] == "layout-check")
				{
					Generate(out VulkanRegistry vulkan);
					VulkanLayoutCheck.Write(vulkan, arguments[1]);
					return 0;
				}

				Console.Error.WriteLine(Usage);
				return 2;
			}
			catch (GeneratorException e)
			{
				Console.Error.WriteLine("error: " + e.Message);
				return 1;
			}
		}

		/// <summary>The generated files: their text (lines end with LF) by their path from the engine's folder.</summary>
		private static SortedDictionary<string, string> Generate(out VulkanRegistry vulkan)
		{
			SortedDictionary<string, string> files = new SortedDictionary<string, string>(StringComparer.Ordinal);
			vulkan = new VulkanRegistry(RegistryFile.Open("vk.xml"));
			new VulkanWriter(vulkan).Write(files);
			OpenGLRegistry openGL = new OpenGLRegistry(RegistryFile.Open("gl.xml"));
			OpenGLWriter.Write(openGL, files);
			Console.WriteLine($"Vulkan: {vulkan.Enums.Count} enums, {vulkan.Handles.Count} handles, {vulkan.Structs.Count} structs and unions, {vulkan.Commands.Count} commands. OpenGL: {openGL.Commands.Count} commands.");
			return files;
		}

		private static void Write(SortedDictionary<string, string> files)
		{
			foreach (string stale in FilesNotGenerated(files))
			{
				File.Delete(Path.Combine(EngineFolder.Path, stale));
				Console.WriteLine("deleted " + stale);
			}

			foreach (KeyValuePair<string, string> file in files)
			{
				string path = Path.Combine(EngineFolder.Path, file.Key);
				if (File.Exists(path) && ReadNormalized(path) == file.Value)
				{
					Console.WriteLine("unchanged " + file.Key);
					continue;
				}

				Directory.CreateDirectory(Path.GetDirectoryName(path));
				File.WriteAllText(path, file.Value, new UTF8Encoding(false));
				Console.WriteLine("wrote " + file.Key);
			}
		}

		private static bool Check(SortedDictionary<string, string> files)
		{
			bool same = true;
			foreach (string stale in FilesNotGenerated(files))
			{
				Console.Error.WriteLine("not generated any more: " + stale);
				same = false;
			}

			foreach (KeyValuePair<string, string> file in files)
			{
				string path = Path.Combine(EngineFolder.Path, file.Key);
				if (!File.Exists(path))
				{
					Console.Error.WriteLine("missing: " + file.Key);
					same = false;
				}
				else if (ReadNormalized(path) != file.Value)
				{
					Console.Error.WriteLine("differs: " + file.Key);
					same = false;
				}
			}

			if (same)
			{
				Console.WriteLine($"The {files.Count} generated files are up to date.");
			}
			else
			{
				Console.Error.WriteLine("error: the committed bindings are not what the generator writes; run it without --check.");
			}

			return same;
		}

		/// <summary>The source files standing in the folders of the generated files that the generator does not write.</summary>
		private static List<string> FilesNotGenerated(SortedDictionary<string, string> files)
		{
			List<string> found = new List<string>();
			SortedSet<string> folders = new SortedSet<string>(StringComparer.Ordinal);
			foreach (string file in files.Keys)
			{
				folders.Add(file.Substring(0, file.LastIndexOf('/')));
			}

			foreach (string folder in folders)
			{
				string path = Path.Combine(EngineFolder.Path, folder);
				if (!Directory.Exists(path))
				{
					continue;
				}

				foreach (string file in Directory.GetFiles(path, "*.cs"))
				{
					string relative = folder + "/" + Path.GetFileName(file);
					if (!files.ContainsKey(relative))
					{
						found.Add(relative);
					}
				}
			}

			return found;
		}

		/// <summary>A file's text with LF line ends: git checks the files out with the line ends of the platform.</summary>
		private static string ReadNormalized(string path)
		{
			return File.ReadAllText(path).Replace("\r\n", "\n");
		}
	}

	/// <summary>The input or the engine's folder is not what the generator expects: the message says what is wrong.</summary>
	internal sealed class GeneratorException : Exception
	{
		public GeneratorException(string message) : base(message)
		{
		}
	}
}
