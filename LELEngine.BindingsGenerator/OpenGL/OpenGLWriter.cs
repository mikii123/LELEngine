using System.Collections.Generic;

namespace LELEngine.BindingsGenerator.OpenGL
{
	/// <summary>Writes the OpenGL bindings: one class with a function pointer for each function.</summary>
	internal static class OpenGLWriter
	{
		public static void Write(OpenGLRegistry registry, IDictionary<string, string> files)
		{
			CodeWriter code = new CodeWriter();
			code.Header($"The functions of OpenGL {OpenGLRegistry.CoreVersion}'s core profile and of {string.Join(", ", OpenGLRegistry.Extensions)}.", registry.File);
			code.Line("using System;");
			code.Line();
			code.Open("namespace LELEngine.Interop.OpenGL");
			code.Line("/// <summary>OpenGL's functions, loaded for the current context. One the driver does not have is null.</summary>");
			code.Open("internal static unsafe class GL");
			foreach (KeyValuePair<string, string> command in registry.Commands)
			{
				code.Line($"public static {command.Value} {command.Key};");
			}

			code.Line();
			code.Line("/// <summary>Loads the functions of the context current on the calling thread. False when there is none: OpenGL names no version.</summary>");
			code.Open("public static bool Load(delegate*<byte*, nint> getProcAddress)");
			foreach (KeyValuePair<string, string> command in registry.Commands)
			{
				code.Line($"{command.Key} = ({command.Value})Find(getProcAddress, \"{command.Key}\"u8);");
			}

			code.Line();
			code.Line("const uint GL_VERSION = 0x1F02;");
			code.Line("return glGetString != null && glGetString(GL_VERSION) != null;");
			code.Close();
			code.Line();
			code.Open("private static nint Find(delegate*<byte*, nint> getProcAddress, ReadOnlySpan<byte> name)");
			code.Line("// The compiler ends every UTF-8 literal with a zero.");
			code.Open("fixed (byte* first = name)");
			code.Line("return getProcAddress(first);");
			code.Close();
			code.Close();
			code.Close();
			code.Close();
			files.Add("LELEngine/Interop/OpenGL/Generated/GL.cs", code.ToString());
		}
	}
}
