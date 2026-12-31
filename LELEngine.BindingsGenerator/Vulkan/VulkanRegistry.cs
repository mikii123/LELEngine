using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace LELEngine.BindingsGenerator.Vulkan
{
	/// <summary>
	///     <c>vk.xml</c> reduced to <see cref="VulkanScope" />: the types, constants and functions its versions and extensions
	///     bring, with everything their members and parameters name. Aliases (an extension's names of what core Vulkan took
	///     over) are followed to the names they stand for.
	/// </summary>
	internal sealed class VulkanRegistry
	{
		/// <summary>C's types that are not declared by the registry's own enums, structs, handles and function pointers.</summary>
		private static readonly Dictionary<string, string> BasicTypes = new Dictionary<string, string>(StringComparer.Ordinal)
		{
			{ "void", "void" },
			{ "char", "byte" },
			{ "int8_t", "sbyte" },
			{ "uint8_t", "byte" },
			{ "int16_t", "short" },
			{ "uint16_t", "ushort" },
			// The engine counts in int; the bits are the same.
			{ "int", "int" },
			{ "int32_t", "int" },
			{ "uint32_t", "int" },
			{ "int64_t", "long" },
			{ "uint64_t", "ulong" },
			{ "size_t", "nuint" },
			{ "float", "float" },
			{ "double", "double" },
			{ "VkBool32", "VkBool32" },
			{ "VkFlags", "int" },
			{ "VkFlags64", "ulong" },
			{ "VkSampleMask", "uint" },
			{ "VkDeviceSize", "ulong" },
			{ "VkDeviceAddress", "ulong" },
			{ "PFN_vkVoidFunction", "nint" },
			// windows.h
			{ "HANDLE", "nint" },
			{ "HWND", "nint" },
			{ "HINSTANCE", "nint" },
			{ "HMONITOR", "nint" },
			{ "DWORD", "uint" },
			{ "LPCWSTR", "char*" },
			{ "SECURITY_ATTRIBUTES", "void" }
		};

		public readonly RegistryFile File;
		public readonly VulkanNaming Naming;
		public readonly List<VulkanEnum> Enums = new List<VulkanEnum>();
		public readonly List<string> Handles = new List<string>();
		public readonly List<VulkanStruct> Structs = new List<VulkanStruct>();
		public readonly List<VulkanCommand> Commands = new List<VulkanCommand>();

		private readonly Dictionary<string, XElement> types = new Dictionary<string, XElement>(StringComparer.Ordinal);
		private readonly Dictionary<string, XElement> commands = new Dictionary<string, XElement>(StringComparer.Ordinal);

		// Every constant of the registry by its name, with the number of the extension that declares it.
		private readonly Dictionary<string, (XElement Element, int Extension)> constants = new Dictionary<string, (XElement, int)>(StringComparer.Ordinal);
		private readonly HashSet<string> requiredTypes = new HashSet<string>(StringComparer.Ordinal);
		private readonly HashSet<string> requiredCommands = new HashSet<string>(StringComparer.Ordinal);

		// The constants versions and extensions of the scope add to an enum, by the enum.
		private readonly Dictionary<string, List<string>> addedConstants = new Dictionary<string, List<string>>(StringComparer.Ordinal);

		public VulkanRegistry(RegistryFile file)
		{
			File = file;
			Naming = new VulkanNaming(file.Root.Element("tags").Elements("tag").Select(tag => (string)tag.Attribute("name")).ToHashSet(StringComparer.Ordinal));
			ReadDeclarations();
			foreach (XElement block in ScopeBlocks())
			{
				Require(block);
			}

			// By name, whatever the registry's order.
			foreach (string type in requiredTypes.OrderBy(name => name, StringComparer.Ordinal))
			{
				AddType(type);
			}

			foreach (string command in requiredCommands.OrderBy(name => name, StringComparer.Ordinal))
			{
				AddCommand(command);
			}
		}

		#region Declarations

		private void ReadDeclarations()
		{
			foreach (XElement type in File.Root.Elements("types").Elements("type").Where(type => VulkanScope.IsVulkan(type)))
			{
				string category = (string)type.Attribute("category");
				if (category == "include" || category == "define")
				{
					continue;
				}

				types.Add(NameOf(type), type);
			}

			foreach (XElement command in File.Root.Elements("commands").Elements("command").Where(command => VulkanScope.IsVulkan(command)))
			{
				commands.Add(NameOf(command), command);
			}

			foreach (XElement constant in File.Root.Elements("enums").Elements("enum"))
			{
				AddConstant(constant, 0);
			}

			foreach (XElement constant in File.Root.Elements("feature").Elements("require").Elements("enum"))
			{
				AddConstant(constant, 0);
			}

			foreach (XElement extension in File.Root.Elements("extensions").Elements("extension"))
			{
				foreach (XElement constant in extension.Elements("require").Elements("enum"))
				{
					AddConstant(constant, (int)extension.Attribute("number"));
				}
			}
		}

		private static string NameOf(XElement declaration)
		{
			return (string)declaration.Attribute("name")
				?? (string)declaration.Element("name")
				?? (string)declaration.Element("proto").Element("name");
		}

		private void AddConstant(XElement constant, int extension)
		{
			// An <enum> with a name alone only refers to a constant declared elsewhere.
			bool declares = constant.Attribute("value") != null || constant.Attribute("bitpos") != null
				|| constant.Attribute("offset") != null || constant.Attribute("alias") != null;
			if (declares && VulkanScope.IsVulkan(constant))
			{
				constants.TryAdd((string)constant.Attribute("name"), (constant, extension));
			}
		}

		private string FollowType(string name)
		{
			while (types.TryGetValue(name, out XElement type) && type.Attribute("alias") != null)
			{
				name = (string)type.Attribute("alias");
			}

			return name;
		}

		private string FollowConstant(string name)
		{
			while (constants[name].Element.Attribute("alias") != null)
			{
				name = (string)constants[name].Element.Attribute("alias");
			}

			return name;
		}

		/// <summary>A constant's value; the numbers extensions add follow from the extension's (Vulkan's style guide, "Enum values").</summary>
		private long ValueOf(string name)
		{
			(XElement element, int extension) = constants[FollowConstant(name)];
			if (element.Attribute("bitpos") != null)
			{
				return 1L << (int)element.Attribute("bitpos");
			}

			if (element.Attribute("offset") != null)
			{
				int number = (int?)element.Attribute("extnumber") ?? extension;
				long value = 1000000000L + (number - 1) * 1000L + (int)element.Attribute("offset");
				return (string)element.Attribute("dir") == "-" ? -value : value;
			}

			string text = (string)element.Attribute("value");
			return text.StartsWith("0x", StringComparison.Ordinal)
				? long.Parse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)
				: long.Parse(text, CultureInfo.InvariantCulture);
		}

		#endregion

		#region Scope

		/// <summary>The <c>require</c> blocks that hold in the scope: of the core versions, of the extensions as listed, of both together.</summary>
		private List<XElement> ScopeBlocks()
		{
			List<XElement> parts = File.Root.Elements("feature")
				.Where(feature => VulkanScope.IsVulkan(feature) && Version.Parse((string)feature.Attribute("number")) <= VulkanScope.CoreVersion)
				.ToList();
			foreach (string name in VulkanScope.Extensions)
			{
				XElement extension = File.Root.Elements("extensions").Elements("extension").FirstOrDefault(element => (string)element.Attribute("name") == name);
				if (extension == null || !VulkanScope.IsVulkan(extension, "supported"))
				{
					throw new GeneratorException("the registry has no Vulkan extension " + name + ".");
				}

				parts.Add(extension);
			}

			HashSet<string> scope = parts.Select(part => (string)part.Attribute("name")).ToHashSet(StringComparer.Ordinal);
			List<XElement> blocks = parts.Elements("require")
				.Where(block => VulkanScope.IsVulkan(block) && VulkanScope.Holds((string)block.Attribute("depends"), scope))
				.ToList();

			// What core Vulkan took over from an extension together with an extension of the scope stayed with the former:
			// VK_KHR_synchronization2 holds the stage and the accesses of acceleration structures. Such a block names the latter.
			IEnumerable<XElement> promoted = File.Root.Elements("extensions").Elements("extension")
				.Where(extension => VulkanScope.IsVulkan(extension, "supported") && scope.Contains((string)extension.Attribute("promotedto") ?? ""));
			blocks.AddRange(promoted.Elements("require").Where(block =>
			{
				string depends = (string)block.Attribute("depends");
				return depends != null && VulkanScope.IsVulkan(block) && Array.Exists(VulkanScope.Extensions, depends.Split('+', ',', '(', ')').Contains)
					&& VulkanScope.Holds(depends, scope);
			}));
			return blocks;
		}

		private void Require(XElement block)
		{
			foreach (XElement type in block.Elements("type").Where(type => VulkanScope.IsVulkan(type)))
			{
				// Includes, macros and C's own types come with the blocks too.
				string name = (string)type.Attribute("name");
				if (types.ContainsKey(name))
				{
					RequireType(name);
				}
			}

			foreach (XElement command in block.Elements("command").Where(command => VulkanScope.IsVulkan(command)))
			{
				RequireCommand((string)command.Attribute("name"));
			}

			foreach (XElement constant in block.Elements("enum").Where(constant => constant.Attribute("extends") != null && VulkanScope.IsVulkan(constant)))
			{
				string type = FollowType((string)constant.Attribute("extends"));
				if (!addedConstants.TryGetValue(type, out List<string> added))
				{
					addedConstants.Add(type, added = new List<string>());
				}

				added.Add((string)constant.Attribute("name"));
			}
		}

		private void RequireCommand(string name)
		{
			while (commands[name].Attribute("alias") != null)
			{
				name = (string)commands[name].Attribute("alias");
			}

			if (requiredCommands.Add(name))
			{
				RequireTypesOf(commands[name]);
			}
		}

		/// <summary>Takes a type into the scope with the types it is made of.</summary>
		private void RequireType(string name)
		{
			name = FollowType(name);
			if (BasicTypes.ContainsKey(name))
			{
				return;
			}

			if (!types.TryGetValue(name, out XElement type))
			{
				throw new GeneratorException("the registry declares no type " + name + ".");
			}

			if ((string)type.Attribute("category") == "enum" && name.Contains("FlagBits"))
			{
				name = VulkanNaming.Flags(name);
				type = types[name];
			}

			if (requiredTypes.Add(name))
			{
				RequireTypesOf(type);
			}
		}

		private void RequireTypesOf(XElement declaration)
		{
			foreach (XElement part in PartsOf(declaration))
			{
				RequireType((string)part.Element("type"));
			}
		}

		/// <summary>The result, parameters or members of a command, a function pointer or a struct.</summary>
		private static IEnumerable<XElement> PartsOf(XElement declaration)
		{
			return declaration.Elements().Where(part => part.Name.LocalName is "proto" or "param" or "member" && VulkanScope.IsVulkan(part));
		}

		#endregion

		#region Types and commands of the scope

		private void AddType(string name)
		{
			XElement type = types[name];
			switch ((string)type.Attribute("category"))
			{
				case "handle":
					Handles.Add(name);
					break;
				case "enum":
					AddEnum(name, name, false, false);
					break;
				case "bitmask":
					string bits = (string)type.Attribute("requires") ?? (string)type.Attribute("bitvalues");
					if (bits != null && VulkanNaming.Flags(bits) != name)
					{
						throw new GeneratorException(name + " has its bits in " + bits + ".");
					}

					AddEnum(name, bits, true, (string)type.Element("type") == "VkFlags64");
					break;
				case "struct":
				case "union":
					AddStruct(name, type);
					break;
				case "funcpointer":
					// Written out where it is used.
					break;
				default:
					throw new GeneratorException($"{name} is of the category {type.Attribute("category")}, which the generator does not know.");
			}
		}

		private void AddEnum(string name, string constantsType, bool isFlags, bool is64Bit)
		{
			VulkanEnum result = new VulkanEnum { Name = name, ConstantsType = constantsType, IsFlags = isFlags, Is64Bit = is64Bit };
			List<string> names = new List<string>();
			if (constantsType != null)
			{
				names.AddRange(File.Root.Elements("enums")
					.Where(block => (string)block.Attribute("name") == constantsType).Elements("enum")
					.Where(constant => VulkanScope.IsVulkan(constant))
					.Select(constant => (string)constant.Attribute("name")));
				if (addedConstants.TryGetValue(constantsType, out List<string> added))
				{
					names.AddRange(added);
				}
			}

			HashSet<string> members = new HashSet<string>(StringComparer.Ordinal);
			foreach (string constant in names.Select(FollowConstant).Distinct(StringComparer.Ordinal))
			{
				VulkanConstant member = new VulkanConstant { CName = constant, Name = Naming.Member(name, constant), Value = ValueOf(constant) };
				if (!members.Add(member.Name))
				{
					throw new GeneratorException($"{name} has two members {member.Name}.");
				}

				if (!is64Bit && member.Value != (int)member.Value)
				{
					throw new GeneratorException($"{constant} does not fit into 32 bits.");
				}

				result.Constants.Add(member);
			}

			if (isFlags && members.Add("None"))
			{
				result.Constants.Insert(0, new VulkanConstant { Name = "None", Value = 0 });
			}

			Enums.Add(result);
		}

		private void AddStruct(string name, XElement type)
		{
			VulkanStruct result = new VulkanStruct { Name = name, IsUnion = (string)type.Attribute("category") == "union" };
			foreach (XElement member in PartsOf(type))
			{
				Declaration declaration = new Declaration(this, member);
				result.Fields.Add(new VulkanField
				{
					CName = (string)member.Element("name"),
					Type = declaration.Type,
					Length = declaration.Length,
					Bits = declaration.Bits
				});
				if ((string)member.Element("name") == "sType" && member.Attribute("values") != null)
				{
					result.StructureType = FollowConstant((string)member.Attribute("values"));
				}
			}

			VulkanNaming.NameFields(result.Fields);
			Structs.Add(result);
		}

		private void AddCommand(string name)
		{
			XElement command = commands[name];
			VulkanCommand result = new VulkanCommand { Name = name, Level = LevelOf(command) };
			AddSignature(command, result.Signature);
			Commands.Add(result);
		}

		private void AddSignature(XElement function, List<string> signature)
		{
			foreach (XElement parameter in PartsOf(function).Where(part => part.Name.LocalName == "param"))
			{
				Declaration declaration = new Declaration(this, parameter);
				// An array as a parameter is a pointer to its first element.
				signature.Add(declaration.Type + (declaration.Length > 0 ? "*" : ""));
			}

			signature.Add(new Declaration(this, function.Element("proto")).Type);
		}

		/// <summary>A function belongs to the object it takes first; the two that find functions one level above.</summary>
		private static VulkanCommandLevel LevelOf(XElement command)
		{
			switch (NameOf(command))
			{
				case "vkGetInstanceProcAddr":
					return VulkanCommandLevel.Global;
				case "vkGetDeviceProcAddr":
					return VulkanCommandLevel.Instance;
			}

			switch ((string)PartsOf(command).First(part => part.Name.LocalName == "param").Element("type"))
			{
				case "VkInstance":
				case "VkPhysicalDevice":
					return VulkanCommandLevel.Instance;
				case "VkDevice":
				case "VkQueue":
				case "VkCommandBuffer":
					return VulkanCommandLevel.Device;
				default:
					return VulkanCommandLevel.Global;
			}
		}

		/// <summary>The C# type of a C type's name.</summary>
		private string TypeOf(string name)
		{
			name = FollowType(name);
			if (BasicTypes.TryGetValue(name, out string basic))
			{
				return basic;
			}

			XElement type = types[name];
			switch ((string)type.Attribute("category"))
			{
				case "enum":
					return name.Contains("FlagBits") ? VulkanNaming.Flags(name) : name;
				case "funcpointer":
					List<string> signature = new List<string>();
					AddSignature(type, signature);
					return "delegate* unmanaged<" + string.Join(", ", signature) + ">";
				default:
					return name;
			}
		}

		/// <summary>What a member or a parameter is declared as: <c>const</c> TYPE <c>* const*</c> NAME <c>[4]</c> or <c>:24</c>.</summary>
		private readonly struct Declaration
		{
			public readonly string Type;
			public readonly int Length;
			public readonly int Bits;

			public Declaration(VulkanRegistry registry, XElement element)
			{
				StringBuilder rest = new StringBuilder();
				foreach (XNode node in element.Nodes())
				{
					if (node is XText text)
					{
						rest.Append(text.Value);
					}
					else if (node is XElement child && child.Name.LocalName == "enum")
					{
						// The length of an array, a constant.
						rest.Append(registry.ValueOf(child.Value).ToString(CultureInfo.InvariantCulture));
					}
				}

				string declaration = rest.ToString();
				Type = registry.TypeOf((string)element.Element("type")) + new string('*', declaration.Count(character => character == '*'));
				Length = 0;
				foreach (Match dimension in Regex.Matches(declaration, @"\[(\d+)\]"))
				{
					Length = Math.Max(Length, 1) * int.Parse(dimension.Groups[1].Value, CultureInfo.InvariantCulture);
				}

				Match bits = Regex.Match(declaration, @":\s*(\d+)");
				Bits = bits.Success ? int.Parse(bits.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
				if (!Regex.IsMatch(declaration, @"^(\s|\*|const|struct|\[\d+\]|:\s*\d+)*$"))
				{
					throw new GeneratorException($"cannot read the declaration \"{element.Value}\".");
				}
			}
		}

		#endregion
	}
}
