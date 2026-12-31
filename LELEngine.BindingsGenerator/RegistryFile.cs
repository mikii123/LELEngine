using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace LELEngine.BindingsGenerator
{
	/// <summary>
	///     One of Khronos' registries as <c>registries.json</c> pins it: downloaded once into the project's <c>obj</c> folder and
	///     read only when its SHA-256 is the pinned one.
	/// </summary>
	internal sealed class RegistryFile
	{
		public readonly string Name;
		public readonly string Source;
		public readonly string Version;
		public readonly string Url;
		public readonly XElement Root;

		/// <summary>The registry's own copyright line.</summary>
		public readonly string Copyright;

		/// <summary>The registry's own license, an SPDX expression.</summary>
		public readonly string License;

		private RegistryFile(string name, JsonElement pin, byte[] content)
		{
			Name = name;
			Source = pin.GetProperty("source").GetString();
			Version = pin.GetProperty("version").GetString();
			Url = pin.GetProperty("url").GetString();
			using (MemoryStream stream = new MemoryStream(content))
			{
				Root = XDocument.Load(stream).Root;
			}

			string notice = Root.Element("comment").Value;
			Copyright = Regex.Match(notice, @"^Copyright .*$", RegexOptions.Multiline).Value.Trim();
			License = Regex.Match(notice, @"^SPDX-License-Identifier: (.*)$", RegexOptions.Multiline).Groups[1].Value.Trim();
			if (Copyright.Length == 0 || License.Length == 0)
			{
				throw new GeneratorException(name + " names no copyright or no license.");
			}
		}

		public static RegistryFile Open(string name)
		{
			string pins = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "registries.json"));
			using JsonDocument document = JsonDocument.Parse(pins);
			JsonElement pin = document.RootElement.GetProperty(name);
			return new RegistryFile(name, pin, Read(name, pin.GetProperty("url").GetString(), pin.GetProperty("sha256").GetString()));
		}

		private static byte[] Read(string name, string url, string sha256)
		{
			// The hash is in the cached file's name: another pin never finds the old file.
			string folder = Path.Combine(EngineFolder.Path, "LELEngine.BindingsGenerator", "obj", "registries");
			string cached = Path.Combine(folder, sha256.Substring(0, 16) + "-" + name);
			if (File.Exists(cached))
			{
				byte[] content = File.ReadAllBytes(cached);
				Verify(content, sha256, cached);
				return content;
			}

			Console.WriteLine("downloading " + url);
			byte[] downloaded;
			try
			{
				using HttpClient client = new HttpClient();
				downloaded = client.GetByteArrayAsync(url).GetAwaiter().GetResult();
			}
			catch (Exception e) when (e is HttpRequestException || e is OperationCanceledException)
			{
				throw new GeneratorException("cannot download " + url + ": " + e.Message);
			}

			Verify(downloaded, sha256, url);
			Directory.CreateDirectory(folder);
			File.WriteAllBytes(cached, downloaded);
			return downloaded;
		}

		private static void Verify(byte[] content, string expected, string where)
		{
			string actual = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
			if (actual != expected)
			{
				throw new GeneratorException($"{where} is not the pinned file: its SHA-256 is {actual}, registries.json says {expected}.");
			}
		}
	}
}
