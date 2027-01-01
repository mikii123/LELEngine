using System;
using System.Collections.Generic;
using System.Xml.Linq;

namespace LELEngine.BindingsGenerator.Vulkan
{
	/// <summary>
	///     What of the registry is generated: Vulkan's core up to a version and the extensions the engine asks for or reads.
	///     A new extension in the engine starts with a line here. VK_KHR_portability_subset has none: the registry keeps only
	///     its name (it lists the extension as disabled), which is all the engine enables it by.
	/// </summary>
	internal static class VulkanScope
	{
		public static readonly Version CoreVersion = new Version(1, 3);

		public static readonly string[] Extensions =
		{
			"VK_KHR_surface",
			"VK_KHR_swapchain",
			"VK_EXT_debug_utils",
			"VK_EXT_depth_clip_control",
			"VK_EXT_image_2d_view_of_3d",
			"VK_EXT_provoking_vertex",
			"VK_KHR_acceleration_structure",
			"VK_KHR_ray_query",
			"VK_KHR_deferred_host_operations",
			"VK_KHR_ray_tracing_position_fetch",
			"VK_EXT_conservative_rasterization",
			"VK_EXT_graphics_pipeline_library",
			"VK_KHR_pipeline_library",
			"VK_KHR_global_priority",
			"VK_EXT_global_priority",
			"VK_EXT_global_priority_query",
			"VK_AMD_shader_info",
			"VK_KHR_external_memory_win32",
			"VK_KHR_external_semaphore_win32",
			"VK_EXT_memory_budget",
			"VK_KHR_portability_enumeration"
		};

		/// <summary>An element of the registry stands for Vulkan itself: some are Vulkan SC's or another variant's alone.</summary>
		public static bool IsVulkan(XElement element, string attribute = "api")
		{
			string apis = (string)element.Attribute(attribute);
			return apis == null || Array.IndexOf(apis.Split(','), "vulkan") >= 0;
		}

		/// <summary>
		///     Whether a <c>depends</c> expression holds with the versions and extensions of the scope: names joined with
		///     <c>+</c> (and) and <c>,</c> (or), the same precedence for both, grouped with parentheses.
		/// </summary>
		public static bool Holds(string expression, HashSet<string> scope)
		{
			if (string.IsNullOrEmpty(expression))
			{
				return true;
			}

			int position = 0;
			bool holds = Sequence(expression, ref position, scope);
			if (position != expression.Length)
			{
				throw new GeneratorException("cannot read the dependency \"" + expression + "\".");
			}

			return holds;
		}

		private static bool Sequence(string expression, ref int position, HashSet<string> scope)
		{
			bool holds = Term(expression, ref position, scope);
			while (position < expression.Length && (expression[position] == '+' || expression[position] == ','))
			{
				bool both = expression[position++] == '+';
				bool next = Term(expression, ref position, scope);
				holds = both ? holds && next : holds || next;
			}

			return holds;
		}

		private static bool Term(string expression, ref int position, HashSet<string> scope)
		{
			if (position < expression.Length && expression[position] == '(')
			{
				position++;
				bool holds = Sequence(expression, ref position, scope);
				if (position >= expression.Length || expression[position++] != ')')
				{
					throw new GeneratorException("cannot read the dependency \"" + expression + "\".");
				}

				return holds;
			}

			int start = position;
			while (position < expression.Length && "+,()".IndexOf(expression[position]) < 0)
			{
				position++;
			}

			return scope.Contains(expression.Substring(start, position - start));
		}
	}
}
