using System;
using System.Runtime.InteropServices;

namespace LELEngine.Editor
{
	/// <summary>Windows icons shared by the editor's title bars, taskbar buttons and project import window.</summary>
	internal static class EditorIcon
	{
		private const uint WM_SETICON = 0x0080;
		private const int ICON_SMALL = 0;
		private const int ICON_BIG = 1;

		public static readonly IntPtr Large;
		public static readonly IntPtr Small;

		static EditorIcon()
		{
			if (!OperatingSystem.IsWindows())
			{
				return;
			}

			// ApplicationIcon is in the assembly even when the editor was started through dotnet.
			string assembly = typeof(EditorIcon).Assembly.Location;
			ExtractIconExW(string.IsNullOrEmpty(assembly) ? Environment.ProcessPath : assembly, 0, out Large, out Small, 1);
			AppDomain.CurrentDomain.ProcessExit += (_, _) =>
			{
				if (Large != IntPtr.Zero) DestroyIcon(Large);
				if (Small != IntPtr.Zero) DestroyIcon(Small);
			};
		}

		/// <summary>GLFW's window class uses a different resource name from the .NET application icon.</summary>
		public static void Apply(IntPtr window)
		{
			if (window == IntPtr.Zero)
			{
				return;
			}

			if (Large != IntPtr.Zero) SendMessageW(window, WM_SETICON, ICON_BIG, Large);
			if (Small != IntPtr.Zero) SendMessageW(window, WM_SETICON, ICON_SMALL, Small);
		}

		[DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
		private static extern uint ExtractIconExW(string file, int index, out IntPtr large, out IntPtr small, uint count);

		[DllImport("user32.dll", ExactSpelling = true)]
		private static extern IntPtr SendMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

		[DllImport("user32.dll", ExactSpelling = true)]
		private static extern bool DestroyIcon(IntPtr icon);
	}
}
