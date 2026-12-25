using System;
using System.Runtime.InteropServices;

namespace LELEngine.Graphics.Vulkan
{
	/// <summary>
	///     The few calls of Direct3D 11 and DXGI that presenting a Vulkan frame through a DXGI swapchain needs
	///     (<see cref="DxgiPresenter" />), Windows only: the system's functions and the COM interfaces' methods by their
	///     place in the interface's table (0-based, IUnknown's three first, every inherited method counted; checked
	///     against the interfaces' IDL, method by method). Nothing here keeps a reference: the callers release what
	///     they get.
	/// </summary>
	internal static unsafe class DxgiInterop
	{
		#region Constants

		public const uint DXGI_FORMAT_B8G8R8A8_UNORM = 87;
		public const uint DXGI_SWAP_EFFECT_FLIP_DISCARD = 4;
		public const uint DXGI_SCALING_STRETCH = 0;
		public const uint DXGI_ALPHA_MODE_IGNORE = 3;
		public const uint DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT = 0x40;
		public const uint DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING = 0x800;
		public const uint DXGI_PRESENT_ALLOW_TEARING = 0x200;
		public const uint DXGI_USAGE_RENDER_TARGET_OUTPUT = 0x20;
		public const uint DXGI_MWA_NO_WINDOW_CHANGES = 0x1;
		public const uint DXGI_MWA_NO_ALT_ENTER = 0x2;
		public const uint DXGI_FEATURE_PRESENT_ALLOW_TEARING = 0;
		public const uint DXGI_SHARED_RESOURCE_READ = 0x80000000;
		public const uint DXGI_SHARED_RESOURCE_WRITE = 0x1;
		public const uint D3D11_RESOURCE_MISC_SHARED = 0x2;
		public const uint D3D11_RESOURCE_MISC_SHARED_NTHANDLE = 0x800;
		public const uint D3D11_BIND_SHADER_RESOURCE = 0x8;
		public const uint D3D11_BIND_RENDER_TARGET = 0x20;
		public const uint D3D11_FENCE_FLAG_SHARED = 0x2;
		public const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
		public const uint D3D11_SDK_VERSION = 7;
		public const int D3D_DRIVER_TYPE_UNKNOWN = 0;
		public const int D3D_FEATURE_LEVEL_11_0 = 0xb000;
		public const int D3D_FEATURE_LEVEL_11_1 = 0xb100;
		public const uint GENERIC_ALL = 0x10000000;

		/// <summary>A present that showed nothing (the window covered or minimized): not an error.</summary>
		public const int DXGI_STATUS_OCCLUDED = 0x087A0001;

		public const uint WAIT_OBJECT_0 = 0;
		public const uint INFINITE = 0xFFFFFFFF;

		#endregion

		#region Interface ids

		public static readonly Guid IID_IDXGIFactory2 = new Guid("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
		public static readonly Guid IID_IDXGIFactory4 = new Guid("1bc6ea02-ef36-464f-bf0c-21ca39e5168a");
		public static readonly Guid IID_IDXGIFactory5 = new Guid("7632e1f5-ee65-4dca-87fd-84cd75f8838d");
		public static readonly Guid IID_IDXGIAdapter = new Guid("2411e7e1-12ac-4ccf-bd14-9798e8534dc0");
		public static readonly Guid IID_IDXGIResource1 = new Guid("30961379-4609-4a41-998e-54fe567ee0c1");
		public static readonly Guid IID_IDXGISwapChain2 = new Guid("a8be2ac4-199f-4946-b331-79599fb98de7");
		public static readonly Guid IID_ID3D11Device5 = new Guid("8ffde202-a0e7-45df-9e01-e837801b5ea0");
		public static readonly Guid IID_ID3D11DeviceContext4 = new Guid("917600da-f58c-4c33-98d8-3e15b390fa24");
		public static readonly Guid IID_ID3D11Fence = new Guid("affde9d1-1df7-4bb7-8a34-0f46251dab80");
		public static readonly Guid IID_ID3D11Texture2D = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

		#endregion

		#region Structures

		[StructLayout(LayoutKind.Sequential)]
		public struct DXGI_SWAP_CHAIN_DESC1
		{
			public uint Width;
			public uint Height;
			public uint Format;
			public int Stereo;
			public uint SampleCount;
			public uint SampleQuality;
			public uint BufferUsage;
			public uint BufferCount;
			public uint Scaling;
			public uint SwapEffect;
			public uint AlphaMode;
			public uint Flags;
		}

		/// <summary>32 bytes: three counts, four of padding, two 64 bit times.</summary>
		[StructLayout(LayoutKind.Sequential)]
		public struct DXGI_FRAME_STATISTICS
		{
			public uint PresentCount;
			public uint PresentRefreshCount;
			public uint SyncRefreshCount;
			public long SyncQPCTime;
			public long SyncGPUTime;
		}

		[StructLayout(LayoutKind.Sequential)]
		public struct D3D11_TEXTURE2D_DESC
		{
			public uint Width;
			public uint Height;
			public uint MipLevels;
			public uint ArraySize;
			public uint Format;
			public uint SampleCount;
			public uint SampleQuality;
			public uint Usage;
			public uint BindFlags;
			public uint CPUAccessFlags;
			public uint MiscFlags;
		}

		#endregion

		#region System functions

		[DllImport("dxgi.dll", ExactSpelling = true)]
		public static extern int CreateDXGIFactory2(uint flags, Guid* riid, void** factory);

		[DllImport("d3d11.dll", ExactSpelling = true)]
		public static extern int D3D11CreateDevice(void* adapter, int driverType, IntPtr software, uint flags, int* featureLevels, uint featureLevelCount, uint sdkVersion, void** device, int* featureLevel, void** immediateContext);

		[DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
		public static extern uint WaitForSingleObjectEx(IntPtr handle, uint milliseconds, int alertable);

		[DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
		public static extern int CloseHandle(IntPtr handle);

		[DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
		public static extern IntPtr CreateEventW(IntPtr attributes, int manualReset, int initialState, char* name);

		public const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x00000002;
		public const uint TIMER_ALL_ACCESS = 0x001F0003;

		/// <summary>Null for the high resolution kind before Windows 10 1803.</summary>
		[DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
		public static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, char* name, uint flags, uint access);

		/// <summary><paramref name="due" />: 100 ns units, negative from now.</summary>
		[DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
		public static extern int SetWaitableTimer(IntPtr timer, long* due, int period, IntPtr routine, IntPtr argument, int resume);

		#endregion

		#region COM

		private static void** Table(void* instance) => *(void***)instance;

		public static int QueryInterface(void* instance, Guid iid, void** result) => ((delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)Table(instance)[0])(instance, &iid, result);

		/// <summary>Releases a reference (nothing for null); the pointer is cleared.</summary>
		public static void Release(ref void* instance)
		{
			if (instance != null)
			{
				((delegate* unmanaged[Stdcall]<void*, uint>)Table(instance)[2])(instance);
				instance = null;
			}
		}

		// IDXGIFactory: 7 EnumAdapters. IDXGIAdapter: 7 EnumOutputs. IDXGIOutput: 7 GetDesc, 10 WaitForVBlank.
		public static int EnumAdapters(void* factory, uint index, void** adapter) => ((delegate* unmanaged[Stdcall]<void*, uint, void**, int>)Table(factory)[7])(factory, index, adapter);

		public static int EnumOutputs(void* adapter, uint index, void** output) => ((delegate* unmanaged[Stdcall]<void*, uint, void**, int>)Table(adapter)[7])(adapter, index, output);

		/// <summary>The output's monitor (DXGI_OUTPUT_DESC.Monitor: after the 32 characters of its name, its rectangle, two 4-byte fields).</summary>
		public static IntPtr OutputMonitor(void* output)
		{
			byte* description = stackalloc byte[96];
			if (((delegate* unmanaged[Stdcall]<void*, byte*, int>)Table(output)[7])(output, description) < 0)
			{
				return IntPtr.Zero;
			}

			return *(IntPtr*)(description + 88);
		}

		public static int WaitForVBlank(void* output) => ((delegate* unmanaged[Stdcall]<void*, int>)Table(output)[10])(output);

		public const int DXGI_ERROR_NOT_FOUND = unchecked((int)0x887A0002);
		public const uint MONITOR_DEFAULTTONEAREST = 2;
		public static readonly Guid IID_IDXGIFactory1 = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");

		[DllImport("user32.dll", ExactSpelling = true)]
		public static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

		// IDXGIFactory: 8 MakeWindowAssociation. IDXGIFactory2: 15 CreateSwapChainForHwnd. IDXGIFactory4: 26 EnumAdapterByLuid.
		// IDXGIFactory5: 28 CheckFeatureSupport.
		public static int MakeWindowAssociation(void* factory, IntPtr window, uint flags) => ((delegate* unmanaged[Stdcall]<void*, IntPtr, uint, int>)Table(factory)[8])(factory, window, flags);

		public static int CreateSwapChainForHwnd(void* factory2, void* device, IntPtr window, DXGI_SWAP_CHAIN_DESC1* description, void** swapChain) => ((delegate* unmanaged[Stdcall]<void*, void*, IntPtr, DXGI_SWAP_CHAIN_DESC1*, void*, void*, void**, int>)Table(factory2)[15])(factory2, device, window, description, null, null, swapChain);

		/// <summary><paramref name="luid" />: the adapter's LUID as 8 bytes (LowPart first), passed by value as the LUID structure is.</summary>
		public static int EnumAdapterByLuid(void* factory4, long luid, Guid iid, void** adapter) => ((delegate* unmanaged[Stdcall]<void*, long, Guid*, void**, int>)Table(factory4)[26])(factory4, luid, &iid, adapter);

		public static int CheckFeatureSupport(void* factory5, uint feature, void* data, uint size) => ((delegate* unmanaged[Stdcall]<void*, uint, void*, uint, int>)Table(factory5)[28])(factory5, feature, data, size);

		// IDXGISwapChain: 8 Present, 9 GetBuffer, 13 ResizeBuffers. IDXGISwapChain2: 31 SetMaximumFrameLatency,
		// 33 GetFrameLatencyWaitableObject.
		public static int Present(void* swapChain, uint syncInterval, uint flags) => ((delegate* unmanaged[Stdcall]<void*, uint, uint, int>)Table(swapChain)[8])(swapChain, syncInterval, flags);

		public static int GetBuffer(void* swapChain, uint index, Guid iid, void** surface) => ((delegate* unmanaged[Stdcall]<void*, uint, Guid*, void**, int>)Table(swapChain)[9])(swapChain, index, &iid, surface);

		public static int ResizeBuffers(void* swapChain, uint count, uint width, uint height, uint format, uint flags) => ((delegate* unmanaged[Stdcall]<void*, uint, uint, uint, uint, uint, int>)Table(swapChain)[13])(swapChain, count, width, height, format, flags);

		// IDXGISwapChain: 16 GetFrameStatistics, 17 GetLastPresentCount.
		public static int GetFrameStatistics(void* swapChain, DXGI_FRAME_STATISTICS* statistics) => ((delegate* unmanaged[Stdcall]<void*, DXGI_FRAME_STATISTICS*, int>)Table(swapChain)[16])(swapChain, statistics);

		public static int GetLastPresentCount(void* swapChain, uint* count) => ((delegate* unmanaged[Stdcall]<void*, uint*, int>)Table(swapChain)[17])(swapChain, count);

		public static int SetMaximumFrameLatency(void* swapChain2, uint latency) => ((delegate* unmanaged[Stdcall]<void*, uint, int>)Table(swapChain2)[31])(swapChain2, latency);

		public static IntPtr GetFrameLatencyWaitableObject(void* swapChain2) => ((delegate* unmanaged[Stdcall]<void*, IntPtr>)Table(swapChain2)[33])(swapChain2);

		// IDXGIResource1: 13 CreateSharedHandle.
		public static int CreateSharedResourceHandle(void* resource1, uint access, IntPtr* handle) => ((delegate* unmanaged[Stdcall]<void*, void*, uint, char*, IntPtr*, int>)Table(resource1)[13])(resource1, null, access, null, handle);

		// ID3D11Device: 5 CreateTexture2D. ID3D11Device5: 68 CreateFence.
		public static int CreateTexture2D(void* device, D3D11_TEXTURE2D_DESC* description, void** texture) => ((delegate* unmanaged[Stdcall]<void*, D3D11_TEXTURE2D_DESC*, void*, void**, int>)Table(device)[5])(device, description, null, texture);

		public static int CreateFence(void* device5, ulong initialValue, uint flags, Guid iid, void** fence) => ((delegate* unmanaged[Stdcall]<void*, ulong, uint, Guid*, void**, int>)Table(device5)[68])(device5, initialValue, flags, &iid, fence);

		// ID3D11Fence: 7 CreateSharedHandle, 8 GetCompletedValue, 9 SetEventOnCompletion.
		public static int CreateSharedFenceHandle(void* fence, uint access, IntPtr* handle) => ((delegate* unmanaged[Stdcall]<void*, void*, uint, char*, IntPtr*, int>)Table(fence)[7])(fence, null, access, null, handle);

		public static ulong GetCompletedValue(void* fence) => ((delegate* unmanaged[Stdcall]<void*, ulong>)Table(fence)[8])(fence);

		public static int SetEventOnCompletion(void* fence, ulong value, IntPtr @event) => ((delegate* unmanaged[Stdcall]<void*, ulong, IntPtr, int>)Table(fence)[9])(fence, value, @event);

		// ID3D11DeviceContext: 47 CopyResource, 110 ClearState, 111 Flush. ID3D11DeviceContext4: 147 Signal, 148 Wait.
		public static void CopyResource(void* context, void* destination, void* source) => ((delegate* unmanaged[Stdcall]<void*, void*, void*, void>)Table(context)[47])(context, destination, source);

		public static void ClearState(void* context) => ((delegate* unmanaged[Stdcall]<void*, void>)Table(context)[110])(context);

		public static void Flush(void* context) => ((delegate* unmanaged[Stdcall]<void*, void>)Table(context)[111])(context);

		public static int Signal(void* context4, void* fence, ulong value) => ((delegate* unmanaged[Stdcall]<void*, void*, ulong, int>)Table(context4)[147])(context4, fence, value);

		public static int Wait(void* context4, void* fence, ulong value) => ((delegate* unmanaged[Stdcall]<void*, void*, ulong, int>)Table(context4)[148])(context4, fence, value);

		#endregion

		/// <summary>Throws with the call's name and the HRESULT when it failed.</summary>
		public static void Check(int hresult, string call)
		{
			if (hresult < 0)
			{
				throw new DxgiPresentException($"{call} failed: 0x{hresult:X8}");
			}
		}
	}

	/// <summary>A step of presenting through DXGI failed: the window presents through a Vulkan swapchain instead.</summary>
	internal sealed class DxgiPresentException : Exception
	{
		public DxgiPresentException(string message)
			: base(message)
		{ }
	}
}
