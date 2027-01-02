//Vertex

#version 430

void main()
{
	vec2 pos = vec2((gl_VertexID << 1) & 2, gl_VertexID & 2);
	gl_Position = vec4(pos * 2.0 - 1.0, 0.0, 1.0);
}

/////Vertex

//Fragment

#version 430

// The scene drawn with characters (AsciiRenderer, LELEngine.Rendering.AsciiResolve), in two passes:
//   ASCII_CELLS  a texel per cell of the character grid (row 0 is the picture's top one): the brightness of the scene in
//                the cell's 3 x 4 regions, the character whose own regions are nearest to it, the cell's colour.
//                rgb = colour (linear, tonemapped), a = the character's row in the glyph table.
//   default      the output: every pixel's cell, its character's coverage from the glyph atlas, ink over background.
// The regions of a cell and of a glyph are numbered from its top left corner, row by row. Pixels are counted from the
// picture's top left corner (asciiOutput), so a grid that does not divide the picture is cut at its right and bottom.
// Only this frame's scene is read: nothing is kept from one frame to the next.

uniform vec2 asciiCell;       // a cell's size in output pixels
uniform vec2 asciiOutput;     // the output's size in pixels

out vec4 FragColor;

const vec3 Luma = vec3(0.2126, 0.7152, 0.0722);

vec3 LinearToSrgb(vec3 c)
{
	return mix(c * 12.92, 1.055 * pow(c, vec3(1.0 / 2.4)) - 0.055, step(vec3(0.0031308), c));
}

#ifdef ASCII_CELLS

uniform sampler2D asciiScene;
uniform sampler2D asciiDepth;
uniform sampler2D asciiNormals;
uniform sampler2D asciiTable;  // a row per glyph: 3 texels of regions, then (mean, 0, 0, 0); an outline's: (Line(), 0)
uniform int asciiGlyphs;       // the picture's characters: rows 0 .. asciiGlyphs - 1
uniform int asciiEdgeGlyphs;   // the outlines' characters, in the rows after them; 0: no outlines
uniform int asciiHasNormals;
uniform int asciiShape;        // 1: the character by its shape, 0: by its mean brightness alone
uniform vec2 asciiTaps;        // samples per region along x and y (whole numbers)
uniform float asciiBrightness;
uniform float asciiContrast;
uniform float asciiEdgeThreshold;
uniform float Exposure;
uniform int TonemapEnabled;

const int Regions = 12;

vec3 ACESFilm(vec3 x)
{
	const float a = 2.51;
	const float b = 0.03;
	const float c = 2.43;
	const float d = 0.59;
	const float e = 0.14;
	return clamp((x * (a * x + b)) / (x * (c * x + d) + e), 0.0, 1.0);
}

vec3 Tonemap(vec3 hdr)
{
	hdr *= Exposure;
	return TonemapEnabled != 0 ? ACESFilm(hdr) : clamp(hdr, 0.0, 1.0);
}

vec2 SceneUV(vec2 pixel)
{
	return vec2(pixel.x / asciiOutput.x, 1.0 - pixel.y / asciiOutput.y);
}

// How much farther the surface beside the point lies than its own plane goes on, against its distance (0: one plane, 1:
// the sky behind it). Device depth is linear along the screen on a plane, so its second difference is zero there at any
// slant, and 1 - depth goes with 1 / distance. Only the near side of a step counts: an outline is one line, not two.
float DepthStep(float centre, float before, float after)
{
	return (before + after - 2.0 * centre) / max(1.0 - min(centre, min(before, after)), 1e-7);
}

float Edge(vec2 pixel, vec2 offset)
{
	float centre = textureLod(asciiDepth, SceneUV(pixel), 0.0).r;
	if (centre >= 1.0)
	{
		return 0.0;
	}

	vec2 dx = vec2(offset.x, 0.0);
	vec2 dy = vec2(0.0, offset.y);
	float across = DepthStep(centre, textureLod(asciiDepth, SceneUV(pixel - dx), 0.0).r, textureLod(asciiDepth, SceneUV(pixel + dx), 0.0).r);
	float down = DepthStep(centre, textureLod(asciiDepth, SceneUV(pixel - dy), 0.0).r, textureLod(asciiDepth, SceneUV(pixel + dy), 0.0).r);
	if (max(across, down) > asciiEdgeThreshold)
	{
		return 1.0;
	}

	if (asciiHasNormals != 0)
	{
		// A crease: the surface turns between the point and its neighbours (the threshold's 0.1 is about 37 degrees).
		vec3 n = textureLod(asciiNormals, SceneUV(pixel), 0.0).xyz;
		vec3 nx = textureLod(asciiNormals, SceneUV(pixel + dx), 0.0).xyz;
		vec3 ny = textureLod(asciiNormals, SceneUV(pixel + dy), 0.0).xyz;
		float turn = max(dot(nx, nx) > 0.25 ? 1.0 - dot(n, nx) : 0.0, dot(ny, ny) > 0.25 ? 1.0 - dot(n, ny) : 0.0);
		if (dot(n, n) > 0.25 && turn > min(asciiEdgeThreshold * 2.0, 0.95))
		{
			return 1.0;
		}
	}

	return 0.0;
}

// The picture's character nearest to the wanted regions.
int Nearest(vec4 want0, vec4 want1, vec4 want2, float mean, bool shape)
{
	int best = 0;
	float bestDistance = 1e30;
	for (int i = 0; i < asciiGlyphs; i++)
	{
		float difference = texelFetch(asciiTable, ivec2(3, i), 0).r - mean;
		float distance = difference * difference;
		if (shape)
		{
			vec4 d0 = texelFetch(asciiTable, ivec2(0, i), 0) - want0;
			vec4 d1 = texelFetch(asciiTable, ivec2(1, i), 0) - want1;
			vec4 d2 = texelFetch(asciiTable, ivec2(2, i), 0) - want2;
			// The mean weighs as much as all the regions together: a flat area keeps its brightness whatever the shapes.
			distance += (dot(d0, d0) + dot(d1, d1) + dot(d2, d2)) / float(Regions);
		}

		if (distance < bestDistance)
		{
			bestDistance = distance;
			best = i;
		}
	}

	return best;
}

// Which way a set of points runs and how high it lies, from their sums (weight, position, squares and product; positions
// in cell heights from the cell's corner): xy = the doubled angle's direction, as long as the set is thin (1, 0 level;
// -1, 0 upright; 0 for a blob), z = the mean height. AsciiGlyphs.MeasureLine is the same for the characters.
vec3 Line(float weight, vec2 position, vec3 squares)
{
	vec2 mean = position / weight;
	float xx = squares.x / weight - mean.x * mean.x;
	float yy = squares.y / weight - mean.y * mean.y;
	float xy = squares.z / weight - mean.x * mean.y;
	return vec3(vec2(xx - yy, 2.0 * xy) / max(xx + yy, 1e-6), mean.y);
}

// The outline character that runs most like the line, wherever it crosses the cell; the height tells _ from -.
int NearestLine(vec3 want)
{
	int best = asciiGlyphs;
	float bestDistance = 1e30;
	for (int i = asciiGlyphs; i < asciiGlyphs + asciiEdgeGlyphs; i++)
	{
		vec3 d = texelFetch(asciiTable, ivec2(0, i), 0).xyz - want;
		float distance = dot(d, d);
		if (distance < bestDistance)
		{
			bestDistance = distance;
			best = i;
		}
	}

	return best;
}

void main()
{
	vec2 corner = floor(gl_FragCoord.xy) * asciiCell;
	vec2 region = asciiCell / vec2(3.0, 4.0);
	vec2 tap = region / asciiTaps;
	ivec2 taps = ivec2(asciiTaps);
	// As wide as a region: whatever lies between two samples, a line is seen by one of them.
	vec2 offset = max(region, vec2(1.0));

	float light[Regions];
	float edgeWeight = 0.0;
	vec2 edgePosition = vec2(0.0);
	vec3 edgeSquares = vec3(0.0);
	vec4 colour = vec4(0.0);
	for (int r = 0; r < Regions; r++)
	{
		vec2 start = corner + vec2(r % 3, r / 3) * region;
		float sum = 0.0;
		for (int y = 0; y < taps.y; y++)
		{
			for (int x = 0; x < taps.x; x++)
			{
				vec2 pixel = start + (vec2(x, y) + 0.5) * tap;
				vec3 c = Tonemap(textureLod(asciiScene, SceneUV(pixel), 0.0).rgb);
				float luma = dot(c, Luma);
				sum += luma;
				// The character stands for the cell's bright part: that part's colour, not a mix with the dark beside it.
				colour += vec4(c, 1.0) * (luma + 0.002);
				if (asciiEdgeGlyphs > 0 && Edge(pixel, offset) > 0.0)
				{
					vec2 p = (pixel - corner) / asciiCell.y;
					edgeWeight += 1.0;
					edgePosition += p;
					edgeSquares += vec3(p * p, p.x * p.y);
				}
			}
		}

		light[r] = clamp(LinearToSrgb(vec3(sum / float(taps.x * taps.y))).r * asciiBrightness, 0.0, 1.0);
	}

	vec3 cellColour = colour.rgb / max(colour.a, 1e-6);

	// A line through the cell, a region wide, takes three or four of its regions; less than half of one is the next cell's.
	if (edgeWeight >= 1.75 * float(taps.x * taps.y))
	{
		FragColor = vec4(cellColour, float(NearestLine(Line(edgeWeight, edgePosition, edgeSquares))));
		return;
	}

	// The dark regions of a cell pushed down against its brightest one: an edge through the cell shows in the shape.
	float brightest = 0.0;
	for (int r = 0; r < Regions; r++)
	{
		brightest = max(brightest, light[r]);
	}

	float mean = 0.0;
	for (int r = 0; r < Regions; r++)
	{
		if (asciiShape != 0 && brightest > 0.0)
		{
			light[r] = pow(light[r] / brightest, asciiContrast) * brightest;
		}

		mean += light[r] / float(Regions);
	}

	int glyph = Nearest(vec4(light[0], light[1], light[2], light[3]), vec4(light[4], light[5], light[6], light[7]),
		vec4(light[8], light[9], light[10], light[11]), mean, asciiShape != 0);
	FragColor = vec4(cellColour, float(glyph));
}

#else

uniform sampler2D asciiCells;
uniform sampler2D asciiAtlas;  // the glyphs' coverage, a cell each, asciiColumns beside one another, from the top left
uniform int asciiColumns;
uniform int asciiFirstEdge;    // the first outline character's row
uniform int asciiColorMode;    // 0 the scene's colours, 1 the tint alone, 2 the 16 colours of a terminal
uniform vec3 asciiTint;        // linear
uniform vec4 asciiBackground;  // linear; its alpha where the scene's alpha is kept
uniform float asciiColorBrightness;
uniform float asciiFill;
uniform int asciiKeepAlpha;

vec3 SrgbToLinear(vec3 c)
{
	return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), step(vec3(0.04045), c));
}

// The nearest of the 15 colours of a terminal that are not black (an ink in black would be a hole).
vec3 TerminalColor(vec3 c)
{
	// Half of the grey in the colour taken out: the palette has nothing between grey and the full colours, and a pale
	// green is meant green.
	float top = max(c.r, max(c.g, c.b));
	float grey = 0.5 * min(c.r, min(c.g, c.b));
	c = (c - grey) * (top / max(top - grey, 1e-4));

	vec3 best = vec3(1.0);
	float bestDistance = 1e30;
	for (int i = 1; i < 16; i++)
	{
		float high = i >= 8 ? 1.0 / 3.0 : 0.0;
		vec3 candidate = vec3(i & 1, (i >> 1) & 1, (i >> 2) & 1) * (2.0 / 3.0) + high;
		// Every channel the same: weighted by luminance a light blue would be nearest to grey too.
		vec3 d = candidate - c;
		float distance = dot(d, d);
		if (distance < bestDistance)
		{
			bestDistance = distance;
			best = candidate;
		}
	}

	return best;
}

void main()
{
	ivec2 size = ivec2(asciiCell);
	ivec2 pixel = ivec2(int(gl_FragCoord.x), int(asciiOutput.y) - 1 - int(gl_FragCoord.y));
	ivec2 cell = pixel / size;
	vec4 value = texelFetch(asciiCells, cell, 0);
	int glyph = int(value.a + 0.5);
	ivec2 tile = ivec2(glyph % asciiColumns, glyph / asciiColumns) * size;
	float coverage = texelFetch(asciiAtlas, tile + (pixel - cell * size), 0).r;

	vec3 scene = clamp(value.rgb, 0.0, 1.0);
	vec3 ink = asciiTint;
	if (asciiColorMode != 1)
	{
		// The characters' coverage carries the brightness: the ink is the hue at full strength, or partly the scene's own.
		vec3 display = LinearToSrgb(scene);
		float top = max(display.r, max(display.g, display.b));
		vec3 hue = top > 1e-3 ? display / top : vec3(1.0);
		float keep = glyph >= asciiFirstEdge ? asciiColorBrightness * 0.5 : asciiColorBrightness;
		hue *= mix(1.0, top, keep);
		ink *= SrgbToLinear(asciiColorMode == 2 ? TerminalColor(hue) : hue);
	}

	vec3 background = asciiBackground.rgb + (asciiColorMode == 1 ? asciiTint * dot(scene, Luma) : scene) * asciiFill;
	vec3 color = LinearToSrgb(clamp(mix(background, ink, coverage), 0.0, 1.0));
	FragColor = vec4(color, asciiKeepAlpha != 0 ? mix(asciiBackground.a, 1.0, coverage) : 1.0);
}

#endif

/////Fragment
