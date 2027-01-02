using System;
using System.Text;
using LELEngine.Graphics;
using LELEngine.Mathematics;
using LELEngine.Shaders;
using LELEngine.UIElements;

namespace LELEngine.Rendering
{
	/// <summary>
	///     Draws the finished HDR scene to the output with characters (<see cref="AsciiRenderer" />), in place of the
	///     tonemap and the super sampling's filter: a pass over the grid picks every cell's character and colour
	///     (Engine/Ascii.shader, ASCII_CELLS), a pass over the output draws them. Cells are measured in the output's
	///     pixels, so super sampling makes the picking finer, not the characters smaller.
	/// </summary>
	internal sealed class AsciiResolve
	{
		#region PrivateFields

		/// <summary>The grid: a texel per cell, its colour and its character's row (a frame texture).</summary>
		private const string Cells = "PostProcess.asciiCells";

		private readonly AsciiGlyphs glyphs = new AsciiGlyphs();
		private ShaderProgram pick;
		private ShaderProgram draw;

		#endregion

		#region PublicMethods

		/// <summary>Declares the grid's texture for the frame; false when there is no character to draw with (the picture stays as it is).</summary>
		public bool Setup(FrameGraph frame, RenderContext context)
		{
			AsciiRenderer ascii = context.Ascii;
			FontAsset font = ascii.Font ?? AsciiRenderer.DefaultFont;
			if (!glyphs.Update(font, ascii.PictureCharacters, ascii.Outlines ? ascii.OutlineCharacters : null, Math.Clamp(ascii.CellHeight, 4, 256), Math.Clamp(ascii.GlyphScale, 0.1f, 4f)))
			{
				return false;
			}

			ascii.Columns = (context.OutputWidth + glyphs.CellWidth - 1) / glyphs.CellWidth;
			ascii.Rows = (context.OutputHeight + glyphs.CellHeight - 1) / glyphs.CellHeight;
			frame.CreateTexture(Cells, new FrameTextureDescription(ascii.Columns, ascii.Rows, RenderTextureFormat.RGBA16F, false));
			return true;
		}

		/// <summary>Draws the scene to the output (depth, culling and blending are off already).</summary>
		public void Execute(RenderContext context)
		{
			AsciiRenderer ascii = context.Ascii;
			pick ??= new ShaderProgram("Engine/Ascii.shader", new[] { "ASCII_CELLS" });
			draw ??= new ShaderProgram("Engine/Ascii.shader");
			Framebuffer cells = context.Frame.Target(Cells);
			var cell = new Vector2(glyphs.CellWidth, glyphs.CellHeight);
			var output = new Vector2(context.OutputWidth, context.OutputHeight);

			// Every texel is written.
			cells.Begin(LoadOperation.DontCare);
			pick.Use();
			pick.SetVector2("asciiCell", cell);
			pick.SetVector2("asciiOutput", output);
			pick.SetTexture("asciiScene", context.SceneColor);
			pick.SetTexture("asciiDepth", context.SceneDepth);
			bool normals = context.NormalRoughness != null;
			// The sampler needs a texture either way; the shader reads it only with normals.
			pick.SetTexture("asciiNormals", normals ? context.NormalRoughness : context.SceneColor);
			pick.SetInt("asciiHasNormals", normals ? 1 : 0);
			pick.SetTexture("asciiTable", glyphs.Table);
			pick.SetInt("asciiGlyphs", glyphs.Count);
			pick.SetInt("asciiEdgeGlyphs", glyphs.EdgeCount);
			pick.SetInt("asciiShape", ascii.Matching == AsciiMatching.Shape ? 1 : 0);
			// A bilinear sample covers two scene pixels along each axis.
			float scale = context.Width / (float)context.OutputWidth;
			pick.SetVector2("asciiTaps", new Vector2(Taps(cell.X * scale / AsciiGlyphs.RegionColumns), Taps(cell.Y * scale / AsciiGlyphs.RegionRows)));
			pick.SetFloat("asciiBrightness", Math.Max(0f, ascii.Brightness));
			pick.SetFloat("asciiContrast", Math.Max(1f, ascii.Contrast));
			pick.SetFloat("asciiEdgeThreshold", Math.Max(0.001f, ascii.OutlineThreshold));
			pick.SetFloat("Exposure", context.Settings.Exposure);
			pick.SetInt("TonemapEnabled", context.Settings.Tonemap ? 1 : 0);
			context.Fullscreen.Draw();

			context.Renderer.BeginOutput();
			draw.Use();
			draw.SetVector2("asciiCell", cell);
			draw.SetVector2("asciiOutput", output);
			draw.SetTexture("asciiCells", cells.ColorAttachments[0]);
			draw.SetTexture("asciiAtlas", glyphs.Atlas);
			draw.SetInt("asciiColumns", glyphs.Columns);
			draw.SetInt("asciiFirstEdge", glyphs.Count);
			draw.SetInt("asciiColorMode", (int)ascii.Color);
			Vector4 tint = Linear(ascii.Tint);
			draw.SetVector3("asciiTint", new Vector3(tint.X, tint.Y, tint.Z));
			draw.SetVector4("asciiBackground", Linear(ascii.Background));
			draw.SetFloat("asciiColorBrightness", Math.Clamp(ascii.ColorBrightness, 0f, 1f));
			draw.SetFloat("asciiFill", Math.Clamp(ascii.BackgroundFill, 0f, 1f));
			draw.SetInt("asciiKeepAlpha", context.Settings.PreserveAlpha ? 1 : 0);
			context.Fullscreen.Draw();

			if (ascii.WantsText)
			{
				ascii.GiveText(ReadText(cells.ColorAttachments[0].Gpu, ascii.Columns, ascii.Rows));
			}
		}

		public void Dispose()
		{
			glyphs.Release();
			pick?.Delete();
			pick = null;
			draw?.Delete();
			draw = null;
		}

		#endregion

		#region PrivateMethods

		/// <summary>Samples along a region this many scene pixels long: one per two pixels, at most four.</summary>
		private static int Taps(float pixels)
		{
			return Math.Clamp((int)MathF.Ceiling(pixels * 0.5f), 1, 4);
		}

		/// <summary>A colour as picked (sRGB) in linear light, its alpha as it is.</summary>
		private static Vector4 Linear(Color4 color)
		{
			return new Vector4(Linear(color.R), Linear(color.G), Linear(color.B), Math.Clamp(color.A, 0f, 1f));
		}

		private static float Linear(float value)
		{
			value = Math.Max(0f, value);
			return value <= 0.04045f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
		}

		private string ReadText(GpuTexture cells, int columns, int rows)
		{
			var texels = new Half[columns * rows * 4];
			cells.GetData(0, texels);
			var text = new StringBuilder((columns + 1) * rows);
			for (int row = 0; row < rows; row++)
			{
				for (int column = 0; column < columns; column++)
				{
					text.Append(char.ConvertFromUtf32(glyphs.CodepointOf((int)MathF.Round((float)texels[(row * columns + column) * 4 + 3]))));
				}

				text.Append('\n');
			}

			return text.ToString();
		}

		#endregion
	}
}
