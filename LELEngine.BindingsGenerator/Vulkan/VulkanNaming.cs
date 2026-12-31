using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace LELEngine.BindingsGenerator.Vulkan
{
	/// <summary>
	///     How C names read in C#. Types and functions keep theirs (<c>FlagBits</c> goes into the name of its <c>Flags</c>).
	///     Enum members lose the enum's own prefix and fields their pointer prefix; both are in PascalCase:
	///     <c>VK_IMAGE_CREATE_2D_ARRAY_COMPATIBLE_BIT</c> is <c>VkImageCreateFlags._2DArrayCompatibleBit</c>,
	///     <c>VK_PRESENT_MODE_FIFO_KHR</c> is <c>VkPresentModeKHR.FifoKHR</c>, <c>pNext</c> is <c>Next</c>.
	/// </summary>
	internal sealed class VulkanNaming
	{
		/// <summary>Words that are not written as the rule writes them.</summary>
		private static readonly Dictionary<string, string> Words = new Dictionary<string, string>(StringComparer.Ordinal)
		{
			{ "UINT", "UInt" }, { "UINT8", "UInt8" }, { "UINT16", "UInt16" }, { "UINT32", "UInt32" }, { "UINT64", "UInt64" },
			{ "SINT", "SInt" }
		};

		/// <summary>Enums whose members do not begin with the enum's name.</summary>
		private static readonly Dictionary<string, string> Prefixes = new Dictionary<string, string>(StringComparer.Ordinal)
		{
			{ "VkResult", "VK_" }
		};

		private readonly HashSet<string> vendors;

		public VulkanNaming(HashSet<string> vendors)
		{
			this.vendors = vendors;
		}

		/// <summary>The enum of a <c>Flags</c> type and of its <c>FlagBits</c>.</summary>
		public static string Flags(string bits)
		{
			return bits.Replace("FlagBits", "Flags");
		}

		public string Member(string type, string constant)
		{
			string prefix = Prefix(type);
			if (!constant.StartsWith(prefix, StringComparison.Ordinal))
			{
				throw new GeneratorException($"{constant} of {type} does not begin with {prefix}: VulkanNaming needs an exception.");
			}

			string[] words = constant.Substring(prefix.Length).Split('_');
			StringBuilder name = new StringBuilder();
			for (int i = 0; i < words.Length; i++)
			{
				// A vendor's tag is the last word and stays as it is.
				bool isVendor = i == words.Length - 1 && vendors.Contains(words[i]);
				name.Append(isVendor ? words[i] : Word(words[i]));
			}

			return char.IsAsciiDigit(name[0]) ? "_" + name : name.ToString();
		}

		/// <summary>
		///     What the constants of an enum begin with: <c>VkPipelineStageFlagBits2</c> has <c>VK_PIPELINE_STAGE_2_</c>.
		/// </summary>
		private string Prefix(string type)
		{
			if (Prefixes.TryGetValue(type, out string prefix))
			{
				return prefix;
			}

			string name = type;
			foreach (string vendor in vendors)
			{
				if (name.EndsWith(vendor, StringComparison.Ordinal))
				{
					name = name.Substring(0, name.Length - vendor.Length);
					break;
				}
			}

			name = Regex.Replace(name, @"Flags(\d*)$", "$1");
			return Regex.Replace(name, @"(?<=[a-z0-9])(?=[A-Z])|(?<=[a-z])(?=[0-9])", "_").ToUpperInvariant() + "_";
		}

		/// <summary>One word of a constant: a letter after a digit stays as it is (<c>2D</c>, <c>D3D11</c>, <c>R8G8B8A8</c>).</summary>
		private static string Word(string word)
		{
			if (Words.TryGetValue(word, out string exception))
			{
				return exception;
			}

			StringBuilder name = new StringBuilder(word.Length);
			for (int i = 0; i < word.Length; i++)
			{
				name.Append(i == 0 || char.IsAsciiDigit(word[i - 1]) ? word[i] : char.ToLowerInvariant(word[i]));
			}

			return name.ToString();
		}

		/// <summary>
		///     The names of a struct's fields. Where two would be the same without their pointer prefixes
		///     (<c>pGeometries</c>, <c>ppGeometries</c>), the longer prefix stays: <c>Geometries</c>, <c>PpGeometries</c>.
		/// </summary>
		public static void NameFields(List<VulkanField> fields)
		{
			Dictionary<string, VulkanField> named = new Dictionary<string, VulkanField>(StringComparer.Ordinal);
			foreach (VulkanField field in fields)
			{
				field.Name = Pascal(Regex.Replace(field.CName, "^(p{1,3}|pfn)(?=[A-Z])", ""));
				if (named.TryGetValue(field.Name, out VulkanField other))
				{
					VulkanField longer = field.CName.Length > other.CName.Length ? field : other;
					VulkanField shorter = longer == field ? other : field;
					named[field.Name] = shorter;
					longer.Name = Pascal(longer.CName);
					named.Add(longer.Name, longer);
				}
				else
				{
					named.Add(field.Name, field);
				}
			}
		}

		public static string Pascal(string name)
		{
			return char.ToUpperInvariant(name[0]) + name.Substring(1);
		}
	}
}
