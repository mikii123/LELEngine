using System;
using System.Globalization;

namespace LELEngine.Editor.Automation
{
	/// <summary>
	///     Values of value fields as text, both ways: what the element list shows and what <see cref="EditorAutomation.Input" />
	///     takes. Numbers in the invariant culture; vectors and colors as their components ("1, 2.5, 0", "(1 2 3)"); colors
	///     also "#RRGGBB" / "#RRGGBBAA"; booleans true / false (also 1 / 0, on / off, yes / no).
	/// </summary>
	internal static class ValueText
	{
		#region PublicMethods

		public static string Format(float value)
		{
			return value.ToString("0.#####", CultureInfo.InvariantCulture);
		}

		public static string Format(double value)
		{
			return value.ToString("0.#########", CultureInfo.InvariantCulture);
		}

		public static string Format(int value)
		{
			return value.ToString(CultureInfo.InvariantCulture);
		}

		public static string Format(bool value)
		{
			return value ? "true" : "false";
		}

		/// <summary>Components joined: "1, 2.5, 0".</summary>
		public static string Format(ReadOnlySpan<float> values)
		{
			var text = new System.Text.StringBuilder();
			for (int i = 0; i < values.Length; i++)
			{
				text.Append(i > 0 ? ", " : "").Append(Format(values[i]));
			}

			return text.ToString();
		}

		public static string Format(ReadOnlySpan<int> values)
		{
			var text = new System.Text.StringBuilder();
			for (int i = 0; i < values.Length; i++)
			{
				text.Append(i > 0 ? ", " : "").Append(Format(values[i]));
			}

			return text.ToString();
		}

		/// <summary>A text field's text for the element list: one line, at most 80 characters.</summary>
		public static string FormatText(string text)
		{
			if (text == null)
			{
				return "";
			}

			string line = text.Replace("\r", "").Replace("\n", "\\n");
			return line.Length > 80 ? line.Substring(0, 77) + "..." : line;
		}

		public static bool TryParse(string text, out float value)
		{
			return float.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
		}

		public static bool TryParse(string text, out double value)
		{
			return double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
		}

		/// <summary>An integer ("12"; "12.0" too, a whole number written as a float).</summary>
		public static bool TryParse(string text, out int value)
		{
			text = text?.Trim();
			if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
			{
				return true;
			}

			if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d == Math.Floor(d) && d >= int.MinValue && d <= int.MaxValue)
			{
				value = (int)d;
				return true;
			}

			return false;
		}

		public static bool TryParse(string text, out bool value)
		{
			switch (text?.Trim().ToLowerInvariant())
			{
				case "true":
				case "1":
				case "on":
				case "yes":
					value = true;
					return true;
				case "false":
				case "0":
				case "off":
				case "no":
					value = false;
					return true;
				default:
					value = false;
					return false;
			}
		}

		/// <summary>Exactly <paramref name="values" />.Length numbers, separated by commas, semicolons or spaces, optionally in parentheses.</summary>
		public static bool TryParse(string text, Span<float> values)
		{
			string[] parts = Components(text);
			if (parts.Length != values.Length)
			{
				return false;
			}

			for (int i = 0; i < parts.Length; i++)
			{
				if (!TryParse(parts[i], out values[i]))
				{
					return false;
				}
			}

			return true;
		}

		public static bool TryParse(string text, Span<int> values)
		{
			string[] parts = Components(text);
			if (parts.Length != values.Length)
			{
				return false;
			}

			for (int i = 0; i < parts.Length; i++)
			{
				if (!TryParse(parts[i], out values[i]))
				{
					return false;
				}
			}

			return true;
		}

		/// <summary>
		///     A color into <paramref name="rgba" /> (3 or 4 floats): "#RRGGBB" / "#RRGGBBAA" (alpha 1 when left out), or its
		///     components ("1, 0.5, 0" / "1, 0.5, 0, 1"; with four places three components keep alpha 1).
		/// </summary>
		public static bool TryParseColor(string text, Span<float> rgba)
		{
			text = text?.Trim() ?? "";
			if (text.StartsWith("#", StringComparison.Ordinal))
			{
				string hex = text.Substring(1);
				if ((hex.Length != 6 && hex.Length != 8) || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint bits))
				{
					return false;
				}

				if (hex.Length == 6)
				{
					bits = (bits << 8) | 0xFF;
				}

				Span<float> parsed = stackalloc float[4] { (bits >> 24) / 255f, ((bits >> 16) & 0xFF) / 255f, ((bits >> 8) & 0xFF) / 255f, (bits & 0xFF) / 255f };
				parsed.Slice(0, rgba.Length).CopyTo(rgba);
				return true;
			}

			string[] parts = Components(text);
			if (parts.Length != rgba.Length && !(rgba.Length == 4 && parts.Length == 3))
			{
				return false;
			}

			for (int i = 0; i < parts.Length; i++)
			{
				if (!TryParse(parts[i], out rgba[i]))
				{
					return false;
				}
			}

			if (parts.Length < rgba.Length)
			{
				rgba[3] = 1f;
			}

			return true;
		}

		/// <summary>
		///     A curve from its keys, separated by semicolons: "time:value" (smooth tangents that never overshoot:
		///     <see cref="TangentMode.ClampedAuto" />), "time:value:linear" / ":constant" / ":clamped" (that key's mode),
		///     "time:value:in:out" (its slopes as given), "time:value:in:out:broken". "0:1; 0.5:1.2; 1:1.55".
		/// </summary>
		public static AnimationCurve ParseCurve(string text)
		{
			var keys = new System.Collections.Generic.List<Keyframe>();
			foreach (string part in (text ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			{
				string[] fields = part.Split(':', StringSplitOptions.TrimEntries);
				if (fields.Length < 2 || fields.Length > 5 || !TryParse(fields[0], out float time) || !TryParse(fields[1], out float value))
				{
					throw new ArgumentException($"A curve's key is time:value (or time:value:mode, time:value:in:out): '{part}'");
				}

				var key = new Keyframe(time, value) { tangentMode = TangentMode.ClampedAuto };
				if (fields.Length == 3)
				{
					key.tangentMode = ParseTangentMode(fields[2], part);
				}
				else if (fields.Length >= 4)
				{
					if (!TryParse(fields[2], out key.inTangent) || !TryParse(fields[3], out key.outTangent))
					{
						throw new ArgumentException($"A key's slopes are numbers: '{part}'");
					}

					key.tangentMode = fields.Length == 5 ? ParseTangentMode(fields[4], part) : TangentMode.Free;
				}

				keys.Add(key);
			}

			if (keys.Count == 0)
			{
				throw new ArgumentException("A curve needs a key at least: time:value; time:value ...");
			}

			var curve = new AnimationCurve(keys.ToArray());
			curve.RecalculateTangents();
			return curve;
		}

		/// <summary>A curve as <see cref="ParseCurve" /> takes it.</summary>
		public static string CurveText(AnimationCurve curve)
		{
			var text = new System.Text.StringBuilder();
			foreach (Keyframe key in curve.keys)
			{
				text.Append(text.Length > 0 ? "; " : "").Append(Format(key.time)).Append(':').Append(Format(key.value));
				switch (key.tangentMode)
				{
					case TangentMode.ClampedAuto:
						break;
					case TangentMode.Linear:
					case TangentMode.Constant:
						text.Append(':').Append(key.tangentMode.ToString().ToLowerInvariant());
						break;
					default:
						text.Append(':').Append(Format(key.inTangent)).Append(':').Append(Format(key.outTangent));
						if (key.tangentMode == TangentMode.Broken)
						{
							text.Append(":broken");
						}

						break;
				}
			}

			return text.ToString();
		}

		/// <summary>
		///     A gradient from its keys, separated by semicolons: "time:color" with the color as "#RRGGBB[AA]" or
		///     "r,g,b[,a]", its alpha the key's alpha too: "0:1,0.55,0.2,0.95; 1:#A61F0F00". Colors and alphas at other
		///     times: "colors 0:#FF8800; 1:#0000FF | alphas 0:1; 0.7:0.5; 1:0". A mode after another bar: "... | fixed"
		///     (blend, fixed, perceptual).
		/// </summary>
		public static Gradient ParseGradient(string text)
		{
			var colors = new System.Collections.Generic.List<GradientColorKey>();
			var alphas = new System.Collections.Generic.List<GradientAlphaKey>();
			GradientMode mode = GradientMode.Blend;
			// One buffer for every key's color (a stackalloc in the loop would grow the stack per key).
			Span<float> rgba = stackalloc float[4];
			foreach (string section in (text ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			{
				string body = section;
				string kind = null;
				foreach (string word in new[] { "colors", "alphas" })
				{
					if (section.StartsWith(word, StringComparison.OrdinalIgnoreCase))
					{
						kind = word;
						body = section.Substring(word.Length).Trim();
					}
				}

				if (kind == null && section.IndexOf(':') < 0 && !char.IsDigit(section[0]) && Enum.TryParse(section.Replace(" ", ""), true, out GradientMode parsedMode))
				{
					mode = parsedMode;
					continue;
				}

				if (kind == null && section.Equals("perceptual", StringComparison.OrdinalIgnoreCase))
				{
					mode = GradientMode.PerceptualBlend;
					continue;
				}

				foreach (string part in body.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
				{
					int colon = part.IndexOf(':');
					if (colon <= 0 || !TryParse(part.Substring(0, colon), out float time))
					{
						throw new ArgumentException($"A gradient's key is time:color (or time:alpha after 'alphas'): '{part}'");
					}

					string value = part.Substring(colon + 1).Trim();
					if (kind == "alphas")
					{
						alphas.Add(TryParse(value, out float alpha) ? new GradientAlphaKey(alpha, time) : throw new ArgumentException($"An alpha is a number: '{part}'"));
						continue;
					}

					if (!TryParseColor(value, rgba))
					{
						throw new ArgumentException($"A color is #RRGGBB[AA] or r,g,b[,a]: '{part}'");
					}

					colors.Add(new GradientColorKey(new LELEngine.Mathematics.Color4(rgba[0], rgba[1], rgba[2], 1f), time));
					if (kind == null)
					{
						alphas.Add(new GradientAlphaKey(rgba[3], time));
					}
				}
			}

			if (colors.Count == 0)
			{
				throw new ArgumentException("A gradient needs a color key at least: time:color; time:color ...");
			}

			if (alphas.Count == 0)
			{
				alphas.Add(new GradientAlphaKey(1f, 0f));
			}

			if (colors.Count > Gradient.MaxKeys || alphas.Count > Gradient.MaxKeys)
			{
				throw new ArgumentException($"A gradient has at most {Gradient.MaxKeys} color and {Gradient.MaxKeys} alpha keys.");
			}

			var gradient = new Gradient { mode = mode };
			gradient.SetKeys(colors.ToArray(), alphas.ToArray());
			return gradient;
		}

		/// <summary>A gradient as <see cref="ParseGradient" /> takes it (one list when its colors and alphas share their times).</summary>
		public static string GradientText(Gradient gradient)
		{
			GradientColorKey[] colors = gradient.colorKeys;
			GradientAlphaKey[] alphas = gradient.alphaKeys;
			bool shared = colors.Length == alphas.Length;
			for (int i = 0; shared && i < colors.Length; i++)
			{
				shared = MathF.Abs(colors[i].time - alphas[i].time) < 1e-5f;
			}

			var text = new System.Text.StringBuilder();
			if (shared)
			{
				for (int i = 0; i < colors.Length; i++)
				{
					LELEngine.Mathematics.Color4 c = colors[i].color;
					text.Append(i > 0 ? "; " : "").Append(Format(colors[i].time)).Append(':').Append(Format(new[] { c.R, c.G, c.B, alphas[i].alpha }));
				}
			}
			else
			{
				text.Append("colors ");
				for (int i = 0; i < colors.Length; i++)
				{
					LELEngine.Mathematics.Color4 c = colors[i].color;
					text.Append(i > 0 ? "; " : "").Append(Format(colors[i].time)).Append(':').Append(Format(new[] { c.R, c.G, c.B }));
				}

				text.Append(" | alphas ");
				for (int i = 0; i < alphas.Length; i++)
				{
					text.Append(i > 0 ? "; " : "").Append(Format(alphas[i].time)).Append(':').Append(Format(alphas[i].alpha));
				}
			}

			if (gradient.mode != GradientMode.Blend)
			{
				text.Append(" | ").Append(gradient.mode == GradientMode.PerceptualBlend ? "perceptual" : gradient.mode.ToString().ToLowerInvariant());
			}

			return text.ToString();
		}

		#endregion

		#region PrivateMethods

		private static TangentMode ParseTangentMode(string text, string key)
		{
			switch (text.ToLowerInvariant())
			{
				case "clamped":
				case "clampedauto":
				case "auto":
					return TangentMode.ClampedAuto;
				case "linear":
					return TangentMode.Linear;
				case "constant":
					return TangentMode.Constant;
				case "free":
					return TangentMode.Free;
				case "broken":
					return TangentMode.Broken;
				default:
					throw new ArgumentException($"A key's mode is clamped, linear, constant, free or broken: '{key}'");
			}
		}

		private static string[] Components(string text)
		{
			return (text ?? "").Trim().Trim('(', ')', '[', ']').Split(new[] { ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
		}

		#endregion
	}
}
