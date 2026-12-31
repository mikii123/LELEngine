using System;
using System.Runtime.InteropServices;

namespace LELEngine.Interop.Glfw
{
	/// <summary>A window with its context (<c>GLFWwindow*</c>); null: none.</summary>
	internal readonly struct GlfwWindow : IEquatable<GlfwWindow>
	{
		public nint Handle { get; }

		public GlfwWindow(nint handle)
		{
			Handle = handle;
		}

		public bool IsNull => Handle == 0;

		public bool Equals(GlfwWindow other) => Handle == other.Handle;
		public override bool Equals(object obj) => obj is GlfwWindow other && Equals(other);
		public override int GetHashCode() => Handle.GetHashCode();
		public override string ToString() => $"GLFWwindow 0x{Handle:X}";
		public static bool operator ==(GlfwWindow left, GlfwWindow right) => left.Handle == right.Handle;
		public static bool operator !=(GlfwWindow left, GlfwWindow right) => left.Handle != right.Handle;
	}

	/// <summary>A connected monitor (<c>GLFWmonitor*</c>); null: none. Gone once the monitor is disconnected.</summary>
	internal readonly struct GlfwMonitor : IEquatable<GlfwMonitor>
	{
		public nint Handle { get; }

		public GlfwMonitor(nint handle)
		{
			Handle = handle;
		}

		public bool IsNull => Handle == 0;

		public bool Equals(GlfwMonitor other) => Handle == other.Handle;
		public override bool Equals(object obj) => obj is GlfwMonitor other && Equals(other);
		public override int GetHashCode() => Handle.GetHashCode();
		public override string ToString() => $"GLFWmonitor 0x{Handle:X}";
		public static bool operator ==(GlfwMonitor left, GlfwMonitor right) => left.Handle == right.Handle;
		public static bool operator !=(GlfwMonitor left, GlfwMonitor right) => left.Handle != right.Handle;
	}

	/// <summary>A mouse cursor image (<c>GLFWcursor*</c>); null: the system's arrow.</summary>
	internal readonly struct GlfwCursor : IEquatable<GlfwCursor>
	{
		public nint Handle { get; }

		public GlfwCursor(nint handle)
		{
			Handle = handle;
		}

		public bool IsNull => Handle == 0;

		public bool Equals(GlfwCursor other) => Handle == other.Handle;
		public override bool Equals(object obj) => obj is GlfwCursor other && Equals(other);
		public override int GetHashCode() => Handle.GetHashCode();
		public override string ToString() => $"GLFWcursor 0x{Handle:X}";
		public static bool operator ==(GlfwCursor left, GlfwCursor right) => left.Handle == right.Handle;
		public static bool operator !=(GlfwCursor left, GlfwCursor right) => left.Handle != right.Handle;
	}

	/// <summary>A mode of a monitor (<c>GLFWvidmode</c>).</summary>
	[StructLayout(LayoutKind.Sequential)]
	internal struct GlfwVidMode
	{
		public int Width;
		public int Height;
		public int RedBits;
		public int GreenBits;
		public int BlueBits;
		public int RefreshRate;
	}

	/// <summary>A gamepad's buttons and axes in the standard layout (<c>GLFWgamepadstate</c>).</summary>
	[StructLayout(LayoutKind.Sequential)]
	internal unsafe struct GlfwGamepadState
	{
		public fixed byte Buttons[15];
		public fixed float Axes[6];
	}

	/// <summary>What went wrong (<c>GLFW_NO_ERROR</c> and the error codes after it).</summary>
	internal enum GlfwErrorCode
	{
		NoError = 0,
		NotInitialized = 0x00010001,
		NoCurrentContext = 0x00010002,
		InvalidEnum = 0x00010003,
		InvalidValue = 0x00010004,
		OutOfMemory = 0x00010005,
		ApiUnavailable = 0x00010006,
		VersionUnavailable = 0x00010007,
		PlatformError = 0x00010008,
		FormatUnavailable = 0x00010009,
		NoWindowContext = 0x0001000A,
		CursorUnavailable = 0x0001000B,
		FeatureUnavailable = 0x0001000C,
		FeatureUnimplemented = 0x0001000D,
		PlatformUnavailable = 0x0001000E
	}

	/// <summary>
	///     What the next windows are created with (<see cref="Glfw.WindowHint" />). A hint stays set until it is set again.
	/// </summary>
	internal enum GlfwWindowHint
	{
		Focused = 0x00020001,
		Resizable = 0x00020003,
		Visible = 0x00020004,
		Decorated = 0x00020005,
		AutoIconify = 0x00020006,
		Floating = 0x00020007,
		Maximized = 0x00020008,
		CenterCursor = 0x00020009,
		TransparentFramebuffer = 0x0002000A,
		FocusOnShow = 0x0002000C,
		MousePassthrough = 0x0002000D,
		PositionX = 0x0002000E,
		PositionY = 0x0002000F,
		RedBits = 0x00021001,
		GreenBits = 0x00021002,
		BlueBits = 0x00021003,
		AlphaBits = 0x00021004,
		DepthBits = 0x00021005,
		StencilBits = 0x00021006,
		Samples = 0x0002100D,
		SrgbCapable = 0x0002100E,
		RefreshRate = 0x0002100F,
		DoubleBuffer = 0x00021010,
		ClientApi = 0x00022001,
		ContextVersionMajor = 0x00022002,
		ContextVersionMinor = 0x00022003,
		ContextRobustness = 0x00022005,
		OpenGLForwardCompat = 0x00022006,
		OpenGLDebugContext = 0x00022007,
		OpenGLProfile = 0x00022008,
		ContextReleaseBehavior = 0x00022009,
		ContextNoError = 0x0002200A,
		ContextCreationApi = 0x0002200B,
		ScaleToMonitor = 0x0002200C,
		ScaleFramebuffer = 0x0002200D
	}

	/// <summary>What a window is right now (<see cref="Glfw.GetWindowAttrib" />); some can be changed (<see cref="Glfw.SetWindowAttrib" />).</summary>
	internal enum GlfwWindowAttrib
	{
		Focused = 0x00020001,
		Iconified = 0x00020002,
		Resizable = 0x00020003,
		Visible = 0x00020004,
		Decorated = 0x00020005,
		AutoIconify = 0x00020006,
		Floating = 0x00020007,
		Maximized = 0x00020008,
		TransparentFramebuffer = 0x0002000A,
		Hovered = 0x0002000B,
		FocusOnShow = 0x0002000C,
		MousePassthrough = 0x0002000D
	}

	/// <summary>What <see cref="Glfw.GetInputMode" /> and <see cref="Glfw.SetInputMode" /> read and set.</summary>
	internal enum GlfwInputMode
	{
		Cursor = 0x00033001,
		StickyKeys = 0x00033002,
		StickyMouseButtons = 0x00033003,
		LockKeyMods = 0x00033004,
		RawMouseMotion = 0x00033005,
		UnlimitedMouseButtons = 0x00033006
	}

	/// <summary>The values of <see cref="GlfwInputMode.Cursor" />.</summary>
	internal enum GlfwCursorMode
	{
		Normal = 0x00034001,
		Hidden = 0x00034002,
		Disabled = 0x00034003,
		Captured = 0x00034004
	}

	/// <summary>The system's own cursors.</summary>
	internal enum GlfwStandardCursor
	{
		Arrow = 0x00036001,
		IBeam = 0x00036002,
		Crosshair = 0x00036003,
		PointingHand = 0x00036004,
		ResizeEW = 0x00036005,
		ResizeNS = 0x00036006,
		ResizeNWSE = 0x00036007,
		ResizeNESW = 0x00036008,
		ResizeAll = 0x00036009,
		NotAllowed = 0x0003600A
	}
}
