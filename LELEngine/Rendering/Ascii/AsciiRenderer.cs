using System;
using System.Collections.Generic;
using LELEngine;
using LELEngine.Mathematics;
using LELEngine.Rendering;
using LELEngine.UIElements;

/// <summary>Which characters an <see cref="AsciiRenderer" /> draws the picture with.</summary>
public enum AsciiCharacterSet
{
	/// <summary>The 95 printable ASCII characters: the most shapes to choose from.</summary>
	Printable,

	/// <summary>The short ramp of old ASCII art: " .:-=+*#%@".</summary>
	Ramp,

	/// <summary>Block and shade characters: " ░▒▓█▀▄▌▐" (not ASCII; the font needs them).</summary>
	Blocks,

	/// <summary><see cref="AsciiRenderer.CustomCharacters" />.</summary>
	Custom
}

/// <summary>How an <see cref="AsciiRenderer" /> picks the character of a cell.</summary>
public enum AsciiMatching
{
	/// <summary>The character whose own shape is nearest to what the cell shows: edges stay sharp, finer than the grid.</summary>
	Shape,

	/// <summary>The character as bright as the cell, whatever its shape: the flat look of a brightness ramp.</summary>
	Brightness
}

/// <summary>The colours an <see cref="AsciiRenderer" /> draws its characters in.</summary>
public enum AsciiColorMode
{
	/// <summary>Every character in the colour of what it stands for (times the tint).</summary>
	Scene,

	/// <summary>All characters in the tint.</summary>
	Monochrome,

	/// <summary>The nearest of a text terminal's 16 colours (times the tint).</summary>
	Terminal
}

/// <summary>
///     Draws the camera's picture with text characters: the finished scene (lighting, GI, transparency, effects, every
///     camera of the stack) is read as a grid of cells and each cell becomes the character that looks most like it, in
///     place of the tonemapped picture. On a base camera (or a camera drawing into a texture: <see cref="Camera.targetTexture" />).
///     The UI draws over it at the output's own resolution, as over any picture.
///     <list type="bullet">
///         <item>
///             A cell is compared by 3 x 4 regions of its area with the same regions of every character
///             (<see cref="AsciiMatching.Shape" />), so a slanted edge is drawn with / and \, a shadow's border with the
///             characters that are full on that side.
///         </item>
///         <item>
///             <see cref="Outlines" /> also draws the silhouettes and creases of the geometry (from the depth and the
///             normals) where the picture itself has no contrast.
///         </item>
///         <item>
///             Everything is made from the frame alone, on the GPU; the cost is a full-screen pass or two whatever the
///             scene. Off (or absent) it costs nothing.
///         </item>
///         <item><see cref="CaptureText" /> gives a frame as plain text.</item>
///     </list>
/// </summary>
[InspectorColor(InspectorColorKind.Camera)]
public sealed class AsciiRenderer : Behaviour
{
	#region PublicFields

	[Header("Characters")]
	[Tooltip("What the picture is drawn with. Printable: all 95 ASCII characters, the sharpest. Ramp: the ten of old ASCII art. Blocks: shades and half blocks")]
	public AsciiCharacterSet Characters = AsciiCharacterSet.Printable;

	[ShowIf(nameof(Characters), AsciiCharacterSet.Custom)]
	[Tooltip("The characters to draw with, in any order (a space for black)")]
	public string CustomCharacters = " .oO@";

	[Tooltip("The characters' font, a monospaced one. Empty: the system's (Consolas)")]
	public FontAsset Font;

	[Range(4f, 64f)]
	[Tooltip("Height of a character's cell in pixels of the output; its width is the font's. Smaller: more characters, a finer picture")]
	public int CellHeight = 12;

	[Range(0.5f, 2f)]
	[Tooltip("Size of the characters in the cell's height. 1: the font's own line spacing. Larger: lines closer together, a fuller picture")]
	public float GlyphScale = 1.15f;

	[Header("Matching")]
	[Tooltip("Shape: the character that looks most like what the cell shows. Brightness: the one as bright as the cell")]
	public AsciiMatching Matching = AsciiMatching.Shape;

	[ShowIf(nameof(Matching), AsciiMatching.Shape)]
	[Range(1f, 6f)]
	[Tooltip("How much the darker parts of a cell are pushed down against its brightest: higher draws edges sharper, 1 leaves the picture as it is")]
	public float Contrast = 2f;

	[Range(0f, 4f)]
	[Tooltip("Brightness of the picture the characters are picked for")]
	public float Brightness = 1f;

	[Header("Outlines")]
	[Tooltip("Draw the silhouettes and creases of the geometry with line characters")]
	public bool Outlines;

	[ShowIf(nameof(Outlines))]
	[Range(0.01f, 1f)]
	[Tooltip("How far behind (against its distance) the surface beside an edge must lie to draw it, and how sharp a crease must be. Lower: more lines")]
	public float OutlineThreshold = 0.1f;

	[ShowIf(nameof(Outlines))]
	[Tooltip("The characters outlines are drawn with")]
	public string OutlineCharacters = "|/\\-_";

	[Header("Colour")]
	[Tooltip("Scene: every character in the colour of what it stands for. Monochrome: all in the tint. Terminal: a text terminal's 16 colours")]
	public AsciiColorMode Color = AsciiColorMode.Scene;

	[Tooltip("The characters' colour (Monochrome), or what the scene's colours are multiplied by")]
	public Color4 Tint = new Color4(1f, 1f, 1f, 1f);

	[Tooltip("The colour behind the characters")]
	public Color4 Background = new Color4(0f, 0f, 0f, 1f);

	[Range(0f, 1f)]
	[Tooltip("How much of the scene's brightness is in the characters' colour too. 0: dark places are drawn with few, bright characters. 1: with few and dark ones")]
	public float ColorBrightness = 0.5f;

	[Range(0f, 1f)]
	[Tooltip("How much of the cell's own colour fills it behind the character. 0: the background alone")]
	public float BackgroundFill;

	/// <summary>The font used while <see cref="Font" /> is empty: the system's first monospaced one.</summary>
	public static FontAsset DefaultFont => defaultFont ??= FindDefaultFont();

	/// <summary>The grid of the last frame drawn: characters in a line, lines (0 before the first).</summary>
	public int Columns { get; internal set; }

	public int Rows { get; internal set; }

	#endregion

	#region PrivateFields

	private const string RampCharacters = " .:-=+*#%@";
	private const string BlockCharacters = " ░▒▓█▀▄▌▐";

	private static FontAsset defaultFont;

	[NonSerialized] private List<Action<string>> textRequests;

	#endregion

	#region PublicMethods

	/// <summary>
	///     Gives the next frame drawn as text: its lines from the top, separated by line feeds. The frame waits for the GPU
	///     to read the characters back, so this is for a screenshot, not for every frame.
	/// </summary>
	public void CaptureText(Action<string> done)
	{
		if (done != null)
		{
			(textRequests ??= new List<Action<string>>()).Add(done);
		}
	}

	#endregion

	#region InternalMethods

	/// <summary>The component that draws a camera's picture with characters; null when there is none or it is off.</summary>
	internal static AsciiRenderer Of(Camera camera)
	{
		AsciiRenderer ascii = camera != null ? camera.GetComponent<AsciiRenderer>() : null;
		return ascii != null && ascii.isActiveAndEnabled ? ascii : null;
	}

	internal string PictureCharacters => Characters switch
	{
		AsciiCharacterSet.Ramp => RampCharacters,
		AsciiCharacterSet.Blocks => BlockCharacters,
		AsciiCharacterSet.Custom when !string.IsNullOrEmpty(CustomCharacters) => CustomCharacters,
		_ => FontAsset.BasicCharacters
	};

	internal bool WantsText => textRequests != null && textRequests.Count > 0;

	internal void GiveText(string text)
	{
		// What a callback asks for is the next frame's.
		List<Action<string>> requests = textRequests;
		textRequests = null;
		foreach (Action<string> request in requests)
		{
			request(text);
		}
	}

	#endregion

	#region PrivateMethods

	private static FontAsset FindDefaultFont()
	{
		foreach (string family in new[] { "Consolas", "CascadiaMono", "Courier New", "dejavu/DejaVuSansMono", "DejaVuSansMono", "Andale Mono" })
		{
			FontAsset font = FontAsset.FindSystemFont(family);
			if (font != null)
			{
				return font;
			}
		}

		return FontAsset.Default;
	}

	#endregion
}
