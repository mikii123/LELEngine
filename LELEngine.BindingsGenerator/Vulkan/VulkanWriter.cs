using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace LELEngine.BindingsGenerator.Vulkan
{
	/// <summary>Writes the Vulkan bindings: enums, handles, structs and the tables of functions.</summary>
	internal sealed class VulkanWriter
	{
		private const string Folder = "LELEngine/Interop/Vulkan/Generated/";

		private readonly VulkanRegistry registry;

		public VulkanWriter(VulkanRegistry registry)
		{
			this.registry = registry;
		}

		public void Write(IDictionary<string, string> files)
		{
			files.Add(Folder + "VkEnums.cs", File("enums", WriteEnums));
			files.Add(Folder + "VkHandles.cs", File("handles (and VkBool32)", WriteHandles));
			files.Add(Folder + "VkStructs.cs", File("structs and unions", WriteStructs));
			files.Add(Folder + "VkCommands.cs", File("functions", WriteCommands));
		}

		private string File(string what, Action<CodeWriter> write)
		{
			CodeWriter code = new CodeWriter();
			code.Header($"The {what} of Vulkan 1.0 to {VulkanScope.CoreVersion} and of the extensions listed in VulkanScope.cs.", registry.File);
			write(code);
			return code.ToString();
		}

		private void WriteEnums(CodeWriter code)
		{
			code.Line("using System;");
			code.Line();
			code.Open("namespace LELEngine.Interop.Vulkan");
			Separated(code, registry.Enums, type =>
			{
				if (type.IsFlags)
				{
					code.Line("[Flags]");
				}

				code.Open($"internal enum {type.Name}{(type.Is64Bit ? " : ulong" : "")}");
				for (int i = 0; i < type.Constants.Count; i++)
				{
					VulkanConstant constant = type.Constants[i];
					string value = type.IsFlags && constant.Value != 0
						? "0x" + constant.Value.ToString(type.Is64Bit ? "X16" : "X8", CultureInfo.InvariantCulture)
						: constant.Value.ToString(CultureInfo.InvariantCulture);
					code.Line($"{constant.Name} = {value}{(i < type.Constants.Count - 1 ? "," : "")}");
				}

				code.Close();
			});
			code.Close();
		}

		private void WriteHandles(CodeWriter code)
		{
			code.Line("using System;");
			code.Line();
			code.Open("namespace LELEngine.Interop.Vulkan");
			WriteValueType(code, "VkBool32", "int", "Value", () =>
			{
				code.Line("public static implicit operator bool(VkBool32 value) => value.Value != 0;");
				code.Line("public static implicit operator VkBool32(bool value) => new VkBool32(value ? 1 : 0);");
			});
			foreach (string handle in registry.Handles)
			{
				code.Line();
				WriteValueType(code, handle, "nint", "Handle", () => code.Line("public bool IsNull => Handle == 0;"));
			}

			code.Close();
		}

		/// <summary>A struct around one value, equal by it.</summary>
		private static void WriteValueType(CodeWriter code, string name, string type, string field, Action writeMembers)
		{
			string parameter = char.ToLowerInvariant(field[0]) + field.Substring(1);
			code.Open($"internal readonly struct {name} : IEquatable<{name}>");
			code.Line($"public readonly {type} {field};");
			code.Line($"public {name}({type} {parameter}) => {field} = {parameter};");
			writeMembers();
			code.Line($"public bool Equals({name} other) => {field} == other.{field};");
			code.Line($"public override bool Equals(object other) => other is {name} same && {field} == same.{field};");
			code.Line($"public override int GetHashCode() => {field}.GetHashCode();");
			code.Line($"public static bool operator ==({name} left, {name} right) => left.{field} == right.{field};");
			code.Line($"public static bool operator !=({name} left, {name} right) => left.{field} != right.{field};");
			code.Close();
		}

		#region Structs

		private void WriteStructs(CodeWriter code)
		{
			code.Line("using System.Runtime.CompilerServices;");
			code.Line("using System.Runtime.InteropServices;");
			code.Line();
			code.Open("namespace LELEngine.Interop.Vulkan");
			Separated(code, registry.Structs, type => WriteStruct(code, type));

			// The arrays in structs that a fixed buffer cannot hold.
			foreach ((string type, int length) in registry.Structs.SelectMany(type => type.Fields)
				.Where(field => field.Length > 0 && !IsFixed(field)).Select(field => (field.Type, field.Length))
				.Distinct().OrderBy(array => array.Type, StringComparer.Ordinal).ThenBy(array => array.Length))
			{
				code.Line();
				code.Line($"[InlineArray({length})]");
				code.Open("internal struct " + InlineArray(type, length));
				code.Line($"private {type} first;");
				code.Close();
			}

			code.Close();
		}

		private void WriteStruct(CodeWriter code, VulkanStruct type)
		{
			if (type.IsUnion)
			{
				code.Line("[StructLayout(LayoutKind.Explicit)]");
			}

			code.Open($"internal {(IsUnsafe(type) ? "unsafe " : "")}struct {type.Name}");
			for (int i = 0; i < type.Fields.Count; i++)
			{
				VulkanField field = type.Fields[i];
				if (field.Bits > 0)
				{
					i = WriteBitFields(code, type, i);
				}
				else
				{
					code.Line((type.IsUnion ? "[FieldOffset(0)] " : "") + "public " + FieldDeclaration(field) + ";");
				}
			}

			if (type.StructureType != null)
			{
				code.Line();
				code.Line($"public {type.Name}() => SType = VkStructureType.{StructureTypeOf(type)};");
			}

			code.Close();
		}

		/// <summary>Bit fields that share 32 bits: the bits as one field, lowest first, and a property for each. Returns the last one's index.</summary>
		private static int WriteBitFields(CodeWriter code, VulkanStruct type, int first)
		{
			int last = first;
			int bits = type.Fields[first].Bits;
			while (bits < 32)
			{
				bits += type.Fields[++last].Bits;
			}

			if (bits != 32)
			{
				throw new GeneratorException($"the bit fields of {type.Name} do not fill 32 bits.");
			}

			List<VulkanField> fields = type.Fields.GetRange(first, last - first + 1);
			string backing = fields[0].CName + string.Concat(fields.Skip(1).Select(field => "And" + VulkanNaming.Pascal(field.CName)));
			code.Line($"private uint {backing};");
			code.Line();
			int shift = 0;
			foreach (VulkanField field in fields)
			{
				string mask = "0x" + ((1L << field.Bits) - 1).ToString("X", CultureInfo.InvariantCulture) + "u";
				string shifted = "0x" + (((1L << field.Bits) - 1) << shift).ToString("X8", CultureInfo.InvariantCulture) + "u";
				string read = shift == 0 ? backing : $"{backing} >> {shift}";
				string written = shift == 0 ? $"(uint)value & {mask}" : $"((uint)value & {mask}) << {shift}";
				code.Open($"public {field.Type} {field.Name}");
				code.Line($"readonly get => ({field.Type})({read} & {mask});");
				code.Line($"set => {backing} = {backing} & ~{shifted} | {written};");
				code.Close();
				code.Line();
				shift += field.Bits;
			}

			return last;
		}

		private static string FieldDeclaration(VulkanField field)
		{
			if (field.Length == 0)
			{
				return field.Type + " " + field.Name;
			}

			return IsFixed(field) ? $"fixed {field.Type} {field.Name}[{field.Length}]" : InlineArray(field.Type, field.Length) + " " + field.Name;
		}

		/// <summary>An array of a type a fixed buffer can hold.</summary>
		internal static bool IsFixed(VulkanField field)
		{
			return field.Length > 0 && field.Type is "byte" or "sbyte" or "short" or "ushort" or "int" or "uint" or "long" or "ulong" or "float" or "double";
		}

		internal static string InlineArray(string type, int length)
		{
			return type + "_" + length;
		}

		private static bool IsUnsafe(VulkanStruct type)
		{
			return type.Fields.Any(field => field.Type.Contains('*') || IsFixed(field));
		}

		private string StructureTypeOf(VulkanStruct type)
		{
			VulkanConstant constant = registry.Enums.First(candidate => candidate.Name == "VkStructureType").Constants
				.FirstOrDefault(candidate => candidate.CName == type.StructureType);
			return constant?.Name ?? throw new GeneratorException($"{type.StructureType} of {type.Name} is not in the scope.");
		}

		#endregion

		#region Commands

		private void WriteCommands(CodeWriter code)
		{
			code.Line("using System;");
			code.Line();
			code.Open("namespace LELEngine.Interop.Vulkan");
			WriteTable(code, "VkGlobalCommands", "Vulkan's functions that need no instance.", VulkanCommandLevel.Global,
				"delegate* unmanaged<VkInstance, byte*, nint> getInstanceProcAddr", "0, (delegate* unmanaged<nint, byte*, nint>)getInstanceProcAddr", "vkGetInstanceProcAddr = getInstanceProcAddr;");
			code.Line();
			WriteTable(code, "VkInstanceCommands", "Vulkan's functions of an instance and its physical devices.", VulkanCommandLevel.Instance,
				"VkInstance instance, delegate* unmanaged<VkInstance, byte*, nint> getInstanceProcAddr", "instance.Handle, (delegate* unmanaged<nint, byte*, nint>)getInstanceProcAddr", null);
			code.Line();
			WriteTable(code, "VkDeviceCommands", "Vulkan's functions of a device, its queues and command buffers.", VulkanCommandLevel.Device,
				"VkDevice device, delegate* unmanaged<VkDevice, byte*, nint> getDeviceProcAddr", "device.Handle, (delegate* unmanaged<nint, byte*, nint>)getDeviceProcAddr", null);
			code.Line();

			code.Line("/// <summary>Fills a table: its fields are the functions of the names, in the same order.</summary>");
			code.Open("internal static unsafe class VkCommandNames");
			code.Open("public static void Load(nint* table, ReadOnlySpan<byte> names, nint handle, delegate* unmanaged<nint, byte*, nint> getProcAddr)");
			code.Open("fixed (byte* first = names)");
			code.Line("byte* end = first + names.Length;");
			code.Open("for (byte* name = first; name < end; name++)");
			code.Line("*table++ = getProcAddr(handle, name);");
			code.Open("while (*name != 0)");
			code.Line("name++;");
			code.Close();
			code.Close();
			code.Close();
			code.Close();
			code.Close();
			code.Close();
		}

		private void WriteTable(CodeWriter code, string name, string summary, VulkanCommandLevel level, string parameters, string arguments, string after)
		{
			List<VulkanCommand> commands = registry.Commands.Where(command => command.Level == level).ToList();
			code.Line($"/// <summary>{summary} One the driver does not have is null.</summary>");
			code.Open($"internal unsafe struct {name}");
			foreach (VulkanCommand command in commands)
			{
				code.Line($"public {command.FunctionPointer} {command.Name};");
			}

			code.Line();
			code.Open($"public void Load({parameters})");
			code.Open($"fixed ({name}* table = &this)");
			code.Line($"VkCommandNames.Load((nint*)table, Names, {arguments});");
			code.Close();
			if (after != null)
			{
				code.Line();
				code.Line(after);
			}

			code.Close();
			code.Line();
			code.Line("private static ReadOnlySpan<byte> Names =>");
			for (int i = 0; i < commands.Count; i++)
			{
				code.Line($"\t\"{commands[i].Name}\\0\"u8{(i < commands.Count - 1 ? " +" : ";")}");
			}

			code.Close();
		}

		#endregion

		private static void Separated<T>(CodeWriter code, List<T> items, Action<T> write)
		{
			for (int i = 0; i < items.Count; i++)
			{
				if (i > 0)
				{
					code.Line();
				}

				write(items[i]);
			}
		}
	}
}
