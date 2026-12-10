// An octahedral impostor's surface rebuilt along a pixel's ray from the three captured views nearest to that ray's
// direction (Engine/Impostor.shader's fragment stage), for any shader that draws over an impostor (an overlay:
// MeshRenderer.AddOverlay on the impostor's renderer) and must see the surface it shows: its coverage, where along the
// ray it is, its normal, and the atlases blended there. The impostor's material values (ShapeMap, ImpostorFrames,
// Parallax, ParallaxSteps, Agreement) are declared here: an overlay's material declares them as properties and is given
// the impostor material's values (its renderer's block). The billboard: Engine/ImpostorBillboard.glsl.

#ifndef LEL_IMPOSTOR_SURFACE_GLSL
#define LEL_IMPOSTOR_SURFACE_GLSL

#include "Engine/Impostor.glsl"

uniform vec4 ImpostorFrames;
uniform float Parallax;
uniform float ParallaxSteps;
uniform float Agreement;

// rg: the normal's x and y in its frame's axes (z towards the frame's camera, rebuilt), b: the depth along the frame's
// direction (0.5 at the sphere's centre, 1 a radius towards the camera), a: the coverage as a distance field (the
// outline at 0.5), which blends between views into a shape between theirs.
uniform sampler2D ShapeMap;

// What the three views say of the surface on this pixel's ray.
struct ImpostorSurface
{
	float alpha;    // coverage: drawn from Cutoff up
	float travel;   // from the billboard to the surface, in lengths of the ray vector (never negative)
	vec3 normal;    // object space
	vec3 weights;   // of the three views for the surface's values: the frames' weights by how sure each is of a surface
	vec2 frameA;    // the three views (their column and row in the grid)
	vec2 frameB;
	vec2 frameC;
	vec2 uvA;       // where each view is read (inside its frame, 0..1)
	vec2 uvB;
	vec2 uvC;
	float lod;      // the atlas level read
	float margin;   // what stays of a frame's border at that level
};

// A frame of an atlas at a place inside it. The lookup stays half a texel of the level read inside the frame: the
// filter never reaches the neighbouring view.
vec4 ImpostorFetch(sampler2D map, vec2 frame, vec2 uv, float lod, float margin)
{
	return textureLod(map, (frame + clamp(uv, vec2(margin), vec2(1.0 - margin))) / ImpostorFrames.x, lod);
}

// One view: where the ray meets the surface that view shows, and how well the view knows (agreement: 1 when the ray
// is on the view's surface where it is read, towards 0 when the surface there is in front of the ray or behind it).
void ImpostorView(vec2 frame, vec3 origin, vec3 ray, float lod, float margin, out vec2 uv, out float coverage, out float travel, out vec3 normal, out float agreement)
{
	vec3 direction = ImpostorFrameDirection(frame, ImpostorFrames.x, ImpostorFrames.z > 0.5);
	vec3 right;
	vec3 up;
	ImpostorFrameAxes(direction, right, up);

	// The ray on the view's plane (through the sphere's centre, facing the view's camera). A view seen from the side
	// or from behind has nothing to say of this ray: its lookup lands outside the frame.
	float along = min(dot(ray, direction), -1e-4 * length(ray));
	float toPlane = -dot(origin, direction) / along;
	vec3 onPlane = origin + ray * toPlane;
	uv = vec2(dot(onPlane, right), dot(onPlane, up)) * 0.5 + 0.5;

	// Parallax: the surface stands off the plane by the depth stored there, so the ray meets it earlier or later than
	// the plane; the lookup moves to where the ray is at that height. Each further step reads the depth where the last
	// one landed and moves again: on a surface that does not turn away from the view too steeply the lookups close in
	// on the point the ray really meets.
	int steps = clamp(int(ParallaxSteps + 0.5), 1, 4);
	float height = 0.0;
	for (int i = 0; i < steps; i++)
	{
		height = (ImpostorFetch(ShapeMap, frame, uv, lod, margin).b * 2.0 - 1.0) * Parallax;
		vec3 shifted = onPlane + ray * (height / along);
		uv = vec2(dot(shifted, right), dot(shifted, up)) * 0.5 + 0.5;
	}

	vec4 shape = ImpostorFetch(ShapeMap, frame, uv, lod, margin);
	bool inside = all(greaterThanEqual(uv, vec2(0.0))) && all(lessThanEqual(uv, vec2(1.0)));
	coverage = inside ? shape.a : 0.0;

	// The ray is at `height` where the view is read; the view's surface there is at its own stored height. Where the
	// two differ, the view sees another surface at this place than the one on the ray (something in front of it, or a
	// gap the ray goes through that this view cannot see into): what it says counts for less.
	float apart = ((shape.b * 2.0 - 1.0) * Parallax - height) * Agreement;
	agreement = 1.0 / (1.0 + apart * apart);
	travel = toPlane + (shape.b * 2.0 - 1.0) * Parallax / along;
	vec2 n = shape.rg * 2.0 - 1.0;
	normal = right * n.x + up * n.y + direction * sqrt(max(1.0 - dot(n, n), 0.0));
}

// The surface on the ray from the billboard's point `position` (the impostor's space, the vertex stage's) along `ray`.
ImpostorSurface ImpostorTrace(vec3 position, vec3 ray)
{
	ImpostorSurface surface;

	// Texels of a frame under a pixel (a frame spans two units of the impostor's space): the atlas level, at most the
	// one where a frame is still four texels wide.
	float texels = max(length(dFdx(position)), length(dFdy(position))) * ImpostorFrames.y * 0.5;
	surface.lod = clamp(log2(max(texels, 1e-6)), 0.0, max(log2(ImpostorFrames.y) - 2.0, 0.0));
	surface.margin = 0.5 * exp2(ceil(surface.lod)) / ImpostorFrames.y;

	// The three captured views nearest to where this pixel's ray comes from (the views are orthographic: the nearer a
	// view's direction to the ray's, the less the two disagree about what the ray meets). Chosen per pixel, so a
	// perspective view of a near impostor reads each part of it from the views that saw it that way; the weights are
	// continuous, so neighbouring pixels on different views meet without a seam.
	bool hemisphere = ImpostorFrames.z > 0.5;
	vec3 from = -normalize(ray);
	vec2 e = hemisphere ? ImpostorHemiOctEncode(from) : ImpostorOctEncode(from);
	vec3 weights;
	ImpostorNearestFrames(e, ImpostorFrames.x, hemisphere, surface.frameA, surface.frameB, surface.frameC, weights);

	vec3 coverage;
	vec3 travel;
	vec3 agreement;
	vec3 normalA;
	vec3 normalB;
	vec3 normalC;
	ImpostorView(surface.frameA, position, ray, surface.lod, surface.margin, surface.uvA, coverage.x, travel.x, normalA, agreement.x);
	ImpostorView(surface.frameB, position, ray, surface.lod, surface.margin, surface.uvB, coverage.y, travel.y, normalB, agreement.y);
	ImpostorView(surface.frameC, position, ray, surface.lod, surface.margin, surface.uvC, coverage.z, travel.z, normalC, agreement.z);

	// The views that know this ray decide, the others follow (a little of each stays: weights that reach zero where a
	// view leaves the three keep doing so).
	weights *= agreement + 0.02;
	weights /= weights.x + weights.y + weights.z;
	surface.alpha = dot(weights, coverage);

	// A view that sees no surface here says nothing of its depth, normal or colour. The surface is inside the sphere:
	// no further along the ray than the sphere is wide (and a little, for the billboard in front of it).
	vec3 sure = weights * coverage;
	surface.weights = sure / max(sure.x + sure.y + sure.z, 1e-6);
	travel = clamp(travel, vec3(0.0), vec3(2.5 / max(length(ray), 1e-12)));
	surface.travel = dot(surface.weights, travel);
	vec3 normal = normalA * surface.weights.x + normalB * surface.weights.y + normalC * surface.weights.z;
	surface.normal = normal * inversesqrt(max(dot(normal, normal), 1e-12));
	return surface;
}

// An atlas blended over the three views.
vec4 ImpostorBlend(sampler2D map, ImpostorSurface surface)
{
	return ImpostorFetch(map, surface.frameA, surface.uvA, surface.lod, surface.margin) * surface.weights.x
		+ ImpostorFetch(map, surface.frameB, surface.uvB, surface.lod, surface.margin) * surface.weights.y
		+ ImpostorFetch(map, surface.frameC, surface.uvC, surface.lod, surface.margin) * surface.weights.z;
}

#endif
