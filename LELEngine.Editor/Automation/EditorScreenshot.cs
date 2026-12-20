using System;
using System.Collections.Generic;
using System.IO;

namespace LELEngine.Editor
{
	/// <summary>
	///     An image of one editor window (<see cref="EditorAutomation.GetScreenshot" />, <see cref="EditorWindow.GetScreenshot" />):
	///     RGBA pixels, top row first, plus the named UI items the window drew (<see cref="Anchors" />, in the image's pixels).
	/// </summary>
	public sealed class EditorScreenshot
	{
		#region Constructors

		internal EditorScreenshot(string window, int width, int height, byte[] pixels, bool live, IReadOnlyList<UIAnchor> anchors)
		{
			Window = window;
			Width = width;
			Height = height;
			Pixels = pixels;
			Live = live;
			Anchors = anchors ?? Array.Empty<UIAnchor>();
		}

		#endregion

		#region PublicFields

		/// <summary>The window's name (<see cref="EditorAutomation.GetWindows" />).</summary>
		public string Window { get; }

		public int Width { get; }
		public int Height { get; }

		/// <summary>RGBA, 8 bits per channel, <see cref="Width" /> x <see cref="Height" />, top row first.</summary>
		public byte[] Pixels { get; }

		/// <summary>
		///     True: the window as the editor's last frame drew it (at its size on screen, with its own open menus, popups and
		///     hover marks; other windows over it are never in the image). False: the window laid out again off screen at the
		///     requested size (no popups, nothing hovered).
		/// </summary>
		public bool Live { get; }

		/// <summary>Named items of the window (hierarchy rows, fields, buttons the editor names) where the image shows them.</summary>
		public IReadOnlyList<UIAnchor> Anchors { get; }

		#endregion

		#region PublicMethods

		/// <summary>Writes the image as a PNG file (folders are created).</summary>
		public void SavePng(string path)
		{
			string full = Path.GetFullPath(path);
			Directory.CreateDirectory(Path.GetDirectoryName(full));
			File.WriteAllBytes(full, EncodePng());
		}

		/// <summary>The image as PNG bytes (RGBA, no compression filters: fast, a little larger).</summary>
		public byte[] EncodePng()
		{
			return ImageConversion.EncodeToPNG(Pixels, Width, Height);
		}

		#endregion
	}

	/// <summary>A named item of an editor window and its rectangle (pixels of the window's image or screen).</summary>
	public readonly struct UIAnchor
	{
		#region Constructors

		public UIAnchor(string name, float x, float y, float width, float height, string value = null)
		{
			Name = name;
			X = x;
			Y = y;
			Width = width;
			Height = height;
			Value = value;
		}

		#endregion

		#region PublicFields

		/// <summary>e.g. "hierarchy:Main Camera", "field:Transform.position", "project:Scenes/Main.scene", "menu:File/Save Scene".</summary>
		public string Name { get; }

		public float X { get; }
		public float Y { get; }
		public float Width { get; }
		public float Height { get; }

		/// <summary>A value field's value as text (what <see cref="EditorAutomation.Input" /> takes), else null.</summary>
		public string Value { get; }

		#endregion

		#region PublicMethods

		public override string ToString()
		{
			return $"{Name}{(Value != null ? " = " + Value : "")} ({X:0},{Y:0} {Width:0}x{Height:0})";
		}

		#endregion
	}
}
