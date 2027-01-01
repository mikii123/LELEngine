using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace LELEngine.Interop.Vulkan
{
	/// <summary>
	///     The system's Vulkan loader and the tables of functions made with it. The library is loaded once and stays for the
	///     process. The tables lie in native memory: a pointer to one is good until it is given to <c>Free</c>.
	/// </summary>
	internal static unsafe class VulkanLoader
	{
		private static readonly object Lock = new object();
		private static VkGlobalCommands* global;

		/// <summary>The functions that need no instance. Null before <see cref="TryLoad" /> has succeeded.</summary>
		public static VkGlobalCommands* Global => global;

		/// <summary>
		///     Loads the Vulkan loader, the first time it is asked for. False with the reason when this machine has none; it is
		///     looked for again at the next call.
		/// </summary>
		public static bool TryLoad(out string error)
		{
			lock (Lock)
			{
				error = null;
				if (global != null)
				{
					return true;
				}

				List<string> files = LibraryFiles();
				foreach (string file in files)
				{
					if (!NativeLibrary.TryLoad(file, out IntPtr library))
					{
						continue;
					}

					if (!NativeLibrary.TryGetExport(library, "vkGetInstanceProcAddr", out IntPtr getInstanceProcAddr))
					{
						error = "The Vulkan loader of this machine has no vkGetInstanceProcAddr.";
						NativeLibrary.Free(library);
						continue;
					}

					VkGlobalCommands* table = (VkGlobalCommands*)NativeMemory.AllocZeroed((nuint)sizeof(VkGlobalCommands));
					table->Load((delegate* unmanaged<VkInstance, byte*, nint>)getInstanceProcAddr);
					global = table;
					error = null;
					return true;
				}

				error ??= "This machine has no Vulkan loader (" + string.Join(", ", files.Select(Path.GetFileName).Distinct()) + ").";
				return false;
			}
		}

		/// <summary>
		///     vkGetInstanceProcAddr for a library that makes its own calls (GLFW's window surfaces): the same loader as the
		///     engine's, loaded when a function is first asked for. Finds nothing on a machine without one.
		/// </summary>
		[UnmanagedCallersOnly]
		public static nint GetInstanceProcAddr(nint instance, byte* name)
		{
			return TryLoad(out _) ? global->vkGetInstanceProcAddr(new VkInstance(instance), name) : 0;
		}

		/// <summary>The functions of an instance and its physical devices. <see cref="TryLoad" /> has succeeded before.</summary>
		public static VkInstanceCommands* LoadInstance(VkInstance instance)
		{
			VkInstanceCommands* table = (VkInstanceCommands*)NativeMemory.AllocZeroed((nuint)sizeof(VkInstanceCommands));
			table->Load(instance, global->vkGetInstanceProcAddr);
			return table;
		}

		/// <summary>The functions of a device, its queues and command buffers: the driver's own, without the loader's detour.</summary>
		public static VkDeviceCommands* LoadDevice(VkInstanceCommands* instanceCommands, VkDevice device)
		{
			VkDeviceCommands* table = (VkDeviceCommands*)NativeMemory.AllocZeroed((nuint)sizeof(VkDeviceCommands));
			table->Load(device, instanceCommands->vkGetDeviceProcAddr);
			return table;
		}

		/// <summary>Gives back a table when its instance is destroyed. Null is allowed.</summary>
		public static void Free(VkInstanceCommands* table)
		{
			NativeMemory.Free(table);
		}

		/// <summary>Gives back a table when its device is destroyed. Null is allowed.</summary>
		public static void Free(VkDeviceCommands* table)
		{
			NativeMemory.Free(table);
		}

		/// <summary>The files the loader may be, in the order they are tried; one without a folder is where the system looks for libraries.</summary>
		private static List<string> LibraryFiles()
		{
			if (OperatingSystem.IsWindows())
			{
				// Only where the system keeps it: a file of that name next to the program is not this machine's loader.
				return new List<string> { Path.Combine(Environment.SystemDirectory, "vulkan-1.dll") };
			}

			if (!OperatingSystem.IsMacOS())
			{
				return new List<string> { "libvulkan.so.1", "libvulkan.so" };
			}

			// Without the Vulkan SDK's loader MoltenVK stands in for it. macOS brings neither: after the machine's own, those
			// that come with the program.
			List<string> files = new List<string> { "libvulkan.1.dylib", "libvulkan.dylib", "libMoltenVK.dylib" };
			string natives = Path.Combine("runtimes", "osx-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(), "native");
			foreach (string folder in new[] { AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, natives) })
			{
				files.Add(Path.Combine(folder, "libvulkan.1.dylib"));
				files.Add(Path.Combine(folder, "libMoltenVK.dylib"));
			}

			return files;
		}
	}
}
