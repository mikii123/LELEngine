using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using LELEngine.Interop.Vulkan;
using LELEngine.Shaders;

namespace LELEngine.Graphics.Vulkan
{
	/// <summary>
	///     The pipeline cache of the device, kept on disk with the device's caches
	///     (<see cref="ProgramBinaryCache.DeviceDriverFolder" />, a folder per driver: the program binaries' folder unless the
	///     host keeps them apart, as the editor does): a later run's pipelines come out of what the driver compiled for an
	///     earlier one. Read when the first pipeline is made, written once pipelines stop
	///     coming (a second after the last one, at a present) and when a window's context goes.
	/// </summary>
	internal sealed unsafe partial class VulkanDevice
	{
		private const string PipelineCacheFileName = "pipelines.vkcache";

		private readonly object pipelineCacheSync = new object();
		private VkPipelineCache pipelineCache;

		/// <summary>The file the cache is kept in (null: none, no program binary cache).</summary>
		private string pipelineCacheFile;

		/// <summary>Pipelines made since the cache was read or written.</summary>
		private int pipelinesMade;

		private long lastPipelineMade;
		private Task pipelineCacheSave = Task.CompletedTask;

		// Main thread only. A window can close in the middle of a preload, even if none of its
		// programs have been drawn yet. No worker may still be using the device when it is destroyed.
		private readonly List<Task> pipelinePreparations = new List<Task>();

		// Native compilers also spawn workers. Leave cores for recording, physics, the scene reader and
		// shader compilation instead of flooding the driver with the entire destination in one frame.
		private readonly ConcurrentExclusiveSchedulerPair pipelineWorkers =
			new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default, Math.Clamp(Environment.ProcessorCount / 3, 1, 6));

		internal TaskScheduler PreparationScheduler => pipelineWorkers.ConcurrentScheduler;

		internal void TrackPipelinePreparation(Task preparation)
		{
			pipelinePreparations.RemoveAll(static task => task.IsCompleted);
			pipelinePreparations.Add(preparation);
		}

		/// <summary>The device's pipeline cache: made with the first pipeline, from its file when there is one.</summary>
		internal VkPipelineCache PipelineCache
		{
			get
			{
				VkPipelineCache cache = pipelineCache;
				if (!cache.IsNull)
				{
					return cache;
				}

				lock (pipelineCacheSync)
				{
					if (pipelineCache.IsNull)
					{
						pipelineCache = CreatePipelineCache();
					}

					return pipelineCache;
				}
			}
		}

		/// <summary>A pipeline was made (on any thread): the cache is written once they stop coming.</summary>
		internal void PipelineMade()
		{
			Interlocked.Increment(ref pipelinesMade);
			Volatile.Write(ref lastPipelineMade, Stopwatch.GetTimestamp());
		}

		/// <summary>Writes the cache in the background when pipelines were made, the last one more than a second ago.</summary>
		internal void SavePipelineCacheWhenQuiet()
		{
			if (pipelineCacheFile == null || Volatile.Read(ref pipelinesMade) == 0 || !pipelineCacheSave.IsCompleted)
			{
				return;
			}

			if (Stopwatch.GetTimestamp() - Volatile.Read(ref lastPipelineMade) < Stopwatch.Frequency)
			{
				return;
			}

			pipelineCacheSave = Task.Run(SavePipelineCache);
		}

		/// <summary>Writes the cache to its file when pipelines were made since it was read or last written.</summary>
		internal void SavePipelineCache()
		{
			lock (pipelineCacheSync)
			{
				if (pipelineCacheFile == null || pipelineCache.IsNull || Interlocked.Exchange(ref pipelinesMade, 0) == 0)
				{
					return;
				}

				try
				{
					byte[] data = ReadPipelineCache();
					// Written aside and moved in: another instance never reads half a file.
					string temporary = pipelineCacheFile + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
					File.WriteAllBytes(temporary, data);
					File.Move(temporary, pipelineCacheFile, true);
				}
				catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
				{
					Console.WriteLine("[Vulkan] The pipeline cache could not be written: " + e.Message);
				}
			}
		}

		/// <summary>
		///     The cache's data as the driver gives it. Apart from <see cref="SavePipelineCache" />: a call through a function
		///     pointer inside a try block with a catch keeps the whole method from being compiled ahead of time.
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		private byte[] ReadPipelineCache()
		{
			nuint size = 0;
			Check(Vk->vkGetPipelineCacheData(Handle, pipelineCache, &size, null), "vkGetPipelineCacheData");
			byte[] data = new byte[(int)size];
			fixed (byte* pointer = data)
			{
				Check(Vk->vkGetPipelineCacheData(Handle, pipelineCache, &size, pointer), "vkGetPipelineCacheData");
			}

			return data.AsSpan(0, (int)size).ToArray();
		}

		private VkPipelineCache CreatePipelineCache()
		{
			byte[] data = null;
			try
			{
				string folder = ProgramBinaryCache.DeviceDriverFolder;
				if (folder != null)
				{
					pipelineCacheFile = Path.Combine(folder, PipelineCacheFileName);
					if (File.Exists(pipelineCacheFile))
					{
						data = File.ReadAllBytes(pipelineCacheFile);
					}
				}
			}
			catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
			{
				Console.WriteLine("[Vulkan] The pipeline cache could not be read: " + e.Message);
				data = null;
			}

			VkPipelineCache cache;
			fixed (byte* initial = data)
			{
				// The driver checks the data's header (its own identity) and starts empty with data of another driver.
				VkPipelineCacheCreateInfo info = new VkPipelineCacheCreateInfo { InitialDataSize = (nuint)(data?.Length ?? 0), InitialData = initial };
				if (data == null || Vk->vkCreatePipelineCache(Handle, &info, null, &cache) != VkResult.Success)
				{
					info = new VkPipelineCacheCreateInfo();
					Check(Vk->vkCreatePipelineCache(Handle, &info, null, &cache), "vkCreatePipelineCache");
				}
			}

			return cache;
		}
	}
}
