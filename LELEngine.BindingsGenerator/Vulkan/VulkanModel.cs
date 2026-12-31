using System.Collections.Generic;

namespace LELEngine.BindingsGenerator.Vulkan
{
	internal sealed class VulkanEnum
	{
		/// <summary>The C# enum: C's name, for flags the one of the <c>Flags</c> type.</summary>
		public string Name;

		/// <summary>The C type the constants belong to (<c>FlagBits</c> for flags); null for flags without any.</summary>
		public string ConstantsType;

		public bool IsFlags;
		public bool Is64Bit;
		public readonly List<VulkanConstant> Constants = new List<VulkanConstant>();
	}

	internal sealed class VulkanConstant
	{
		/// <summary>The C constant; null for the <c>None</c> added to flags that have no zero of their own.</summary>
		public string CName;

		public string Name;
		public long Value;
	}

	internal sealed class VulkanStruct
	{
		public string Name;
		public bool IsUnion;

		/// <summary>The constant of <c>sType</c>; null when the struct has none.</summary>
		public string StructureType;

		public readonly List<VulkanField> Fields = new List<VulkanField>();
	}

	internal sealed class VulkanField
	{
		public string CName;
		public string Name;

		/// <summary>The C# type; of an array the type of its elements.</summary>
		public string Type;

		/// <summary>The number of elements of an array (all dimensions together), 0 for a plain field.</summary>
		public int Length;

		/// <summary>The width of a bit field, 0 for a plain field.</summary>
		public int Bits;
	}

	/// <summary>Which object a function is asked from, and so which table holds it.</summary>
	internal enum VulkanCommandLevel
	{
		Global,
		Instance,
		Device
	}

	internal sealed class VulkanCommand
	{
		public string Name;
		public VulkanCommandLevel Level;

		/// <summary>The C# types of the parameters, the result's last.</summary>
		public readonly List<string> Signature = new List<string>();

		public string FunctionPointer => "delegate* unmanaged<" + string.Join(", ", Signature) + ">";
	}
}
