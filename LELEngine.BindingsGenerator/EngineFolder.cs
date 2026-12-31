using System;
using System.IO;

namespace LELEngine.BindingsGenerator
{
	/// <summary>The engine's folder on this machine (the one with <c>LELEngine.sln</c>), found from where the generator was built.</summary>
	internal static class EngineFolder
	{
		public static readonly string Path = Find();

		private static string Find()
		{
			for (DirectoryInfo folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
			{
				if (File.Exists(System.IO.Path.Combine(folder.FullName, "LELEngine.sln")))
				{
					return folder.FullName;
				}
			}

			throw new GeneratorException("LELEngine.sln is in no folder above " + AppContext.BaseDirectory + ".");
		}
	}
}
