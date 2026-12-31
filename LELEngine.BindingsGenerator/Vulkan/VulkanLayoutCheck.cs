using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LELEngine.BindingsGenerator.Vulkan
{
	/// <summary>
	///     Two programs that print the same lines when the bindings are laid out as C's headers are: <c>layout.c</c> takes the
	///     sizes, offsets and values from <c>vulkan.h</c>, <c>LayoutCheck.cs</c> from the generated files. Compile the first
	///     with the headers of the registry's version (on Windows, for the types of <c>windows.h</c>), the second together with
	///     <c>LELEngine/Interop/Vulkan</c>, and compare what they print.
	/// </summary>
	internal static class VulkanLayoutCheck
	{
		public static void Write(VulkanRegistry registry, string folder)
		{
			Directory.CreateDirectory(folder);
			CodeWriter c = new CodeWriter();
			CodeWriter cs = new CodeWriter();
			c.Line("#define VK_USE_PLATFORM_WIN32_KHR");
			c.Line("#include <vulkan/vulkan.h>");
			c.Line("#include <stddef.h>");
			c.Line("#include <stdio.h>");
			c.Line("#include <string.h>");
			c.Line();
			c.Open("static void bits(const char* what, const void* value, size_t size)");
			c.Line("printf(\"bits %s \", what);");
			c.Line("for (size_t i = 0; i < size; i++) printf(\"%02X\", ((const unsigned char*)value)[i]);");
			c.Line("printf(\"\\n\");");
			c.Close();
			c.Line();
			cs.Line("using System;");
			cs.Line("using System.IO;");
			cs.Line("using System.Runtime.CompilerServices;");
			cs.Line("using LELEngine.Interop.Vulkan;");
			cs.Line();
			cs.Open("internal static unsafe class LayoutCheck");
			cs.Open("private static void Bits(TextWriter output, string what, void* value, int size)");
			cs.Line("output.Write(\"bits \" + what + \" \" + Convert.ToHexString(new ReadOnlySpan<byte>(value, size)) + \"\\n\");");
			cs.Close();
			cs.Line();

			List<string> calls = new List<string>();
			foreach (VulkanEnum type in registry.Enums)
			{
				Begin(c, cs, calls, type.Name);
				c.Line($"printf(\"size {type.Name} %d\\n\", (int)sizeof({type.Name}));");
				cs.Line($"output.Write(\"size {type.Name} \" + sizeof({type.Name}) + \"\\n\");");
				foreach (VulkanConstant constant in type.Constants.Where(constant => constant.CName != null))
				{
					c.Line($"printf(\"value {constant.CName} %lld\\n\", (long long){constant.CName});");
					cs.Line($"output.Write(\"value {constant.CName} \" + (long){type.Name}.{constant.Name} + \"\\n\");");
				}

				End(c, cs);
			}

			foreach (string type in registry.Handles.Append("VkBool32"))
			{
				Begin(c, cs, calls, type);
				c.Line($"printf(\"size {type} %d\\n\", (int)sizeof({type}));");
				cs.Line($"output.Write(\"size {type} \" + Unsafe.SizeOf<{type}>() + \"\\n\");");
				End(c, cs);
			}

			foreach (VulkanStruct type in registry.Structs)
			{
				Begin(c, cs, calls, type.Name);
				WriteStruct(c, cs, type);
				End(c, cs);
			}

			c.Open("int main(void)");
			cs.Open("public static void Print(TextWriter output)");
			foreach (string call in calls)
			{
				c.Line($"check_{call}();");
				cs.Line($"Check_{call}(output);");
			}

			c.Line("return 0;");
			c.Close();
			cs.Close();
			cs.Close();
			File.WriteAllText(Path.Combine(folder, "layout.c"), c.ToString());
			File.WriteAllText(Path.Combine(folder, "LayoutCheck.cs"), cs.ToString());
			Console.WriteLine("wrote layout.c and LayoutCheck.cs into " + folder);
		}

		private static void Begin(CodeWriter c, CodeWriter cs, List<string> calls, string type)
		{
			calls.Add(type);
			c.Open($"static void check_{type}(void)");
			cs.Open($"private static void Check_{type}(TextWriter output)");
		}

		private static void End(CodeWriter c, CodeWriter cs)
		{
			c.Close();
			c.Line();
			cs.Close();
			cs.Line();
		}

		private static void WriteStruct(CodeWriter c, CodeWriter cs, VulkanStruct type)
		{
			string name = type.Name;
			c.Line($"printf(\"size {name} %d\\n\", (int)sizeof({name}));");
			cs.Line($"output.Write(\"size {name} \" + Unsafe.SizeOf<{name}>() + \"\\n\");");
			cs.Line($"{name} value = default;");
			cs.Line("byte* start = (byte*)&value;");
			foreach (VulkanField field in type.Fields)
			{
				string what = name + "." + field.CName;
				if (field.Bits > 0)
				{
					// A bit field has no address: all of its bits set, the struct's bytes show where they are.
					c.Line($"{{ {name} set; memset(&set, 0, sizeof(set)); set.{field.CName} = -1; bits(\"{what}\", &set, sizeof(set)); }}");
					cs.Line($"value = default; value.{field.Name} = ({field.Type})(-1); Bits(output, \"{what}\", &value, sizeof({name}));");
					continue;
				}

				string address = VulkanWriter.IsFixed(field) ? "value." + field.Name : "&value." + field.Name;
				string size = field.Length == 0 ? $"sizeof({field.Type})"
					: VulkanWriter.IsFixed(field) ? $"{field.Length} * sizeof({field.Type})"
					: $"sizeof({VulkanWriter.InlineArray(field.Type, field.Length)})";
				c.Line($"printf(\"field {what} %d %d\\n\", (int)offsetof({name}, {field.CName}), (int)sizeof((({name}*)0)->{field.CName}));");
				cs.Line($"output.Write(\"field {what} \" + ((byte*)({address}) - start) + \" \" + {size} + \"\\n\");");
			}

			if (type.StructureType != null)
			{
				c.Line($"printf(\"stype {name} %d\\n\", (int){type.StructureType});");
				cs.Line($"output.Write(\"stype {name} \" + (int)new {name}().SType + \"\\n\");");
			}
		}
	}
}
