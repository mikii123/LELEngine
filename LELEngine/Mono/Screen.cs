using System;
using System.Collections.Generic;
using LELEngine.Mathematics;
using LELEngine.Windowing;

namespace LELEngine
{
	/// <summary>A display mode the primary monitor supports (Unity's Resolution).</summary>
	public struct Resolution
	{
		public int width;
		public int height;
		public int refreshRate;

		public override string ToString() => width + "x" + height + (refreshRate > 0 ? " @ " + refreshRate + " Hz" : "");
	}

	/// <summary>
	///     The game's image and window (Unity's Screen): its size in pixels, full screen on or off, the modes the display
	///     offers. In the editor the size is the game view's; the window settings are the editor's own and stay as they are.
	///     What the game sets (<see cref="fullScreen" />, <see cref="SetResolution" />) is remembered in
	///     <see cref="PlayerPrefs" />, as Unity does, and the player opens its window with it on the next start (boot.json's
	///     size and mode are the defaults): full screen or not (<see cref="FullScreenKey" />), the window's size
	///     (<see cref="WidthKey" />, <see cref="HeightKey" />) and, apart from it, the display mode chosen for full screen
	///     (<see cref="FullScreenWidthKey" />, <see cref="FullScreenHeightKey" />), so that going from one to the other brings
	///     back the size each had. The editor records it too (its project's PersistentData), without applying it.
	/// </summary>
	public static class Screen
	{
		public const string FullScreenKey = "Screen.FullScreen";
		public const string WidthKey = "Screen.Width";
		public const string HeightKey = "Screen.Height";

		/// <summary>The display mode chosen for full screen; not there: the desktop's own.</summary>
		public const string FullScreenWidthKey = "Screen.FullScreenWidth";

		public const string FullScreenHeightKey = "Screen.FullScreenHeight";

		/// <summary>Width of the game's image in pixels (the game view in the editor).</summary>
		public static int width => Input.Host != null ? Math.Max(1, Input.Host.ClientSize.X) : 1280;

		public static int height => Input.Host != null ? Math.Max(1, Input.Host.ClientSize.Y) : 720;

		public static Vector2i size => new Vector2i(width, height);

		/// <summary>
		///     The game window covers the display, in the mode last chosen for full screen (<see cref="SetResolution" />) or the
		///     desktop's own. Setting it switches at once (nothing in the editor).
		/// </summary>
		public static bool fullScreen
		{
			get => Game.Mono != null && Game.Mono.WindowState == WindowState.Fullscreen;
			set
			{
				PlayerPrefs.SetInt(FullScreenKey, value ? 1 : 0);
				PlayerPrefs.Save();
				GameHost host = Game.Mono;
				if (host == null || fullScreen == value)
				{
					return;
				}

				host.WindowState = value ? WindowState.Fullscreen : WindowState.Normal;
			}
		}

		/// <summary>The display's current mode, or the window's size when it cannot be read.</summary>
		public static Resolution currentResolution
		{
			get
			{
				try
				{
					MonitorInfo monitor = Monitors.GetPrimaryMonitor();
					VideoMode mode = monitor.CurrentVideoMode;
					return new Resolution { width = mode.Width, height = mode.Height, refreshRate = mode.RefreshRate };
				}
				catch (Exception)
				{
					return new Resolution { width = width, height = height, refreshRate = 0 };
				}
			}
		}

		/// <summary>Modes the primary display supports, lowest first (each size once per refresh rate).</summary>
		public static Resolution[] resolutions
		{
			get
			{
				var list = new List<Resolution>();
				try
				{
					MonitorInfo monitor = Monitors.GetPrimaryMonitor();
					foreach (VideoMode mode in monitor.SupportedVideoModes)
					{
						var resolution = new Resolution { width = mode.Width, height = mode.Height, refreshRate = mode.RefreshRate };
						if (!list.Exists(r => r.width == resolution.width && r.height == resolution.height && r.refreshRate == resolution.refreshRate))
						{
							list.Add(resolution);
						}
					}
				}
				catch (Exception)
				{
					// No display information (headless): the window's own size is the one mode.
				}

				if (list.Count == 0)
				{
					list.Add(currentResolution);
				}

				list.Sort((a, b) => a.width != b.width ? a.width.CompareTo(b.width) : a.height != b.height ? a.height.CompareTo(b.height) : a.refreshRate.CompareTo(b.refreshRate));
				return list.ToArray();
			}
		}

		/// <summary>
		///     Resizes the game window and sets full screen on or off. Windowed: its client area. Full screen: the display
		///     changes to the mode closest to the size, at the refresh rate closest to the desktop's, and back when the game
		///     leaves full screen, is minimized or ends; the desktop's own size is the desktop's mode, on another display too.
		///     Nothing happens in the editor.
		/// </summary>
		public static void SetResolution(int newWidth, int newHeight, bool fullscreen)
		{
			newWidth = Math.Max(16, newWidth);
			newHeight = Math.Max(16, newHeight);
			var chosen = new Vector2i(newWidth, newHeight);
			GameHost host = Game.Mono;
			Vector2i? mode = null;
			if (!fullscreen)
			{
				PlayerPrefs.SetInt(WidthKey, newWidth);
				PlayerPrefs.SetInt(HeightKey, newHeight);
			}
			else if (chosen != DesktopSize(host))
			{
				mode = chosen;
				PlayerPrefs.SetInt(FullScreenWidthKey, newWidth);
				PlayerPrefs.SetInt(FullScreenHeightKey, newHeight);
			}
			else
			{
				PlayerPrefs.DeleteKey(FullScreenWidthKey);
				PlayerPrefs.DeleteKey(FullScreenHeightKey);
			}

			PlayerPrefs.SetInt(FullScreenKey, fullscreen ? 1 : 0);
			PlayerPrefs.Save();
			if (host == null)
			{
				Debug.Log("[Screen] SetResolution ignored in the editor (remembered in PlayerPrefs)");
				return;
			}

			if (fullscreen)
			{
				// A window in full screen changes its mode here, once; another one goes there with it.
				host.FullscreenSize = mode;
				if (host.WindowState != WindowState.Fullscreen)
				{
					host.WindowState = WindowState.Fullscreen;
				}
			}
			else
			{
				if (host.WindowState != WindowState.Normal)
				{
					host.WindowState = WindowState.Normal;
				}

				host.ClientSize = chosen;
			}
		}

		/// <summary>The display mode remembered for full screen (<see cref="SetResolution" />); null: the desktop's own.</summary>
		public static Vector2i? SavedFullScreenSize()
		{
			if (!PlayerPrefs.HasKey(FullScreenWidthKey) || !PlayerPrefs.HasKey(FullScreenHeightKey))
			{
				return null;
			}

			return new Vector2i(Math.Max(16, PlayerPrefs.GetInt(FullScreenWidthKey)), Math.Max(16, PlayerPrefs.GetInt(FullScreenHeightKey)));
		}

		// The desktop's size on the game window's display (the primary one's in the editor, whose display stays in it).
		private static Vector2i DesktopSize(GameHost host)
		{
			if (host != null)
			{
				return host.DesktopSize;
			}

			Resolution display = currentResolution;
			return new Vector2i(display.width, display.height);
		}
	}
}
