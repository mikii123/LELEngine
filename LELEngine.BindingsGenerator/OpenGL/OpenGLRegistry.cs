using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace LELEngine.BindingsGenerator.OpenGL
{
	/// <summary><c>gl.xml</c> reduced to what the engine's bindings hold: the functions of a core profile and of a few extensions.</summary>
	internal sealed class OpenGLRegistry
	{
		public static readonly Version CoreVersion = new Version(4, 6);

		public static readonly string[] Extensions =
		{
			"GL_KHR_parallel_shader_compile",
			"GL_ARB_parallel_shader_compile",
			"GL_ARB_indirect_parameters"
		};

		private static readonly Dictionary<string, string> Types = new Dictionary<string, string>(StringComparer.Ordinal)
		{
			{ "GLenum", "uint" },
			{ "GLbitfield", "uint" },
			{ "GLuint", "uint" },
			{ "GLint", "int" },
			{ "GLsizei", "int" },
			{ "GLboolean", "byte" },
			{ "GLchar", "byte" },
			{ "GLubyte", "byte" },
			{ "GLbyte", "sbyte" },
			{ "GLshort", "short" },
			{ "GLushort", "ushort" },
			{ "GLfloat", "float" },
			{ "GLdouble", "double" },
			{ "GLint64", "long" },
			{ "GLuint64", "ulong" },
			{ "GLintptr", "nint" },
			{ "GLsizeiptr", "nint" },
			{ "GLsync", "nint" },
			// void (GLenum source, GLenum type, GLuint id, GLenum severity, GLsizei length, const GLchar *message, const void *userParam)
			{ "GLDEBUGPROC", "delegate* unmanaged<uint, uint, uint, uint, int, byte*, void*, void>" }
		};

		public readonly RegistryFile File;

		/// <summary>The functions by name with their types as C# function pointers, in the order of the names.</summary>
		public readonly SortedDictionary<string, string> Commands = new SortedDictionary<string, string>(StringComparer.Ordinal);

		public OpenGLRegistry(RegistryFile file)
		{
			File = file;
			Dictionary<string, XElement> commands = file.Root.Elements("commands").Elements("command")
				.ToDictionary(command => (string)command.Element("proto").Element("name"), StringComparer.Ordinal);
			foreach (string name in RequiredCommands())
			{
				IEnumerable<string> signature = commands[name].Elements("param").Append(commands[name].Element("proto")).Select(TypeOf);
				Commands.Add(name, "delegate* unmanaged<" + string.Join(", ", signature) + ">");
			}
		}

		private HashSet<string> RequiredCommands()
		{
			HashSet<string> required = new HashSet<string>(StringComparer.Ordinal);
			foreach (XElement version in File.Root.Elements("feature")
				.Where(feature => (string)feature.Attribute("api") == "gl" && Version.Parse((string)feature.Attribute("number")) <= CoreVersion)
				.OrderBy(feature => Version.Parse((string)feature.Attribute("number"))))
			{
				required.UnionWith(CommandsOf(version, "require"));
				required.ExceptWith(CommandsOf(version, "remove"));
			}

			foreach (string name in Extensions)
			{
				XElement extension = File.Root.Elements("extensions").Elements("extension").FirstOrDefault(element => (string)element.Attribute("name") == name);
				if (extension == null)
				{
					throw new GeneratorException("the registry has no OpenGL extension " + name + ".");
				}

				required.UnionWith(CommandsOf(extension, "require"));
			}

			return required;
		}

		private static IEnumerable<string> CommandsOf(XElement part, string block)
		{
			return part.Elements(block)
				.Where(element => (string)element.Attribute("api") is null or "gl" or "glcore" && (string)element.Attribute("profile") is null or "core")
				.Elements("command").Select(command => (string)command.Attribute("name"));
		}

		/// <summary>The C# type of a parameter or, for the <c>proto</c>, of the result.</summary>
		private static string TypeOf(XElement declaration)
		{
			string text = string.Concat(declaration.Nodes().OfType<XText>().Select(node => node.Value));
			string name = (string)declaration.Element("ptype");
			if (name == null && !text.Contains("void", StringComparison.Ordinal))
			{
				throw new GeneratorException($"cannot read the declaration \"{declaration.Value}\".");
			}

			string type = name == null ? "void" : Types.TryGetValue(name, out string known) ? known : throw new GeneratorException("no C# type for " + name + ".");
			return type + new string('*', text.Count(character => character == '*'));
		}
	}
}
