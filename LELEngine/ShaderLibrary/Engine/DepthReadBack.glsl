// Points of a view read back from its depth buffer, relative to the camera, and how far such a point may lie from the
// surface the rasterizer drew (a perspective projection, OpenGL's depth: window depth = (NDC z + 1) / 2). The uniforms:
// Rendering.DepthReadBack.SetUniforms. Read by what starts at the view's surfaces: the traced shadows
// (Engine/RayTracedShadowTrace.shader), the traced reflections (Engine/RayTracedReflections.shader), the screen probes
// (Engine/ScreenProbes.glsl, Engine/ProbeTraceCore.glsl).
//
// Relative to the camera: the inverse of the view without its translation times the projection (inverted in double
// precision) gives the pixel's ray from the near plane's point, where w does not cancel; the depth gives the view depth
// from near and near / far. The inverse of the whole view-projection read the points at the scene's coordinates, where
// w's rounding moved them by the coordinates' size times 1e-4: up to units thousands of units off the origin.
#ifndef LEL_DEPTH_READ_BACK_GLSL
#define LEL_DEPTH_READ_BACK_GLSL

uniform mat4 lelReadBackInverse;   // inverse((the view without its translation) * the projection)
uniform vec3 lelReadBackCamera;    // the camera's position
uniform vec3 lelReadBackForward;   // the camera's forward
uniform vec2 lelReadBackDepth;     // the projection's near plane, near / far

// The view depth (along the camera's forward) of a window depth: near / ((1 - d) + d * near / far); 1 - d is exact for a
// depth past one half.
float LelReadBackViewDepth(float depth)
{
	return lelReadBackDepth.x / ((1.0 - depth) + depth * lelReadBackDepth.y);
}

// From the camera to the point of a window depth at uv (0..1 across the view).
vec3 LelReadBackFromCamera(vec2 uv, float depth)
{
	vec4 nearPoint = lelReadBackInverse * vec4(uv * 2.0 - 1.0, -1.0, 1.0);
	vec3 ray = nearPoint.xyz / nearPoint.w;
	return ray * (LelReadBackViewDepth(depth) / dot(ray, lelReadBackForward));
}

// The world position of a window depth at uv.
vec3 LelReadBackPosition(vec2 uv, float depth)
{
	return lelReadBackCamera + LelReadBackFromCamera(uv, depth);
}

// How far (world units, along the pixel's ray) a point read back from the depth may lie from the surface the rasterizer
// drew: the depth's own steps (a float depth near 1: steps of 2^-24, viewDepth^2 / near in world units) and the rounding of
// the clip position's z and w rows at the scene's coordinates (the point's largest coordinate), which differ by
// (far + near) / (far - near) and round apart: viewDepth * coordinates / near. Both grow as near shrinks: a view with a
// near plane of 0.05 holds 20 times the error of one with 1. Four times the error measured on random views (at most
// 3.5 times, near 0.05 to 1, coordinates to 20000, depths 3 to 1250).
float LelDepthPositionError(float viewDepth, vec3 position)
{
	float extent = max(max(abs(position.x), abs(position.y)), abs(position.z));
	return 4.0 * 5.96e-8 * viewDepth * (viewDepth + extent) / lelReadBackDepth.x;
}

// Where rays leaving a surface of the view start: its point read back from the depth moved back along the pixel's ray
// towards the camera by that error (at most half the way), in front of the drawn surface whatever the depth's error, where
// nothing is since the camera sees the surface; then off the surface along its normal (Engine/RayOrigin.glsl). A point
// inside the surface found the surface itself, in patches that changed with every move of the camera.
vec3 LelDepthRayStart(vec3 position)
{
	vec3 fromCamera = position - lelReadBackCamera;
	float distance = length(fromCamera);
	float back = min(LelDepthPositionError(dot(fromCamera, lelReadBackForward), position), 0.5 * distance);
	return position - fromCamera * (back / max(distance, 1e-6));
}

#endif
