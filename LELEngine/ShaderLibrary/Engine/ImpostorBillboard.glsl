// The billboard an octahedral impostor is drawn on (Engine/Impostor.shader's vertex stage), for any shader that draws
// over an impostor (an overlay: MeshRenderer.AddOverlay on the impostor's renderer) and must stand exactly where it
// stands: the proxy mesh's vertices carry in their texture coordinates the corners of an outline around the unit
// circle, laid out here as a plane facing the view that touches the object's bounding sphere in front, as wide as the
// sphere's outline there. Every ray that can meet the object crosses it, and before the object: a surface rebuilt
// behind it (Engine/ImpostorSurface.glsl) is never nearer than the billboard.

#ifndef LEL_IMPOSTOR_BILLBOARD_GLSL
#define LEL_IMPOSTOR_BILLBOARD_GLSL

struct LelImpostorVertex
{
	vec4 clip;     // the vertex on the screen (gl_Position)
	vec3 world;    // the billboard's point in the world
	vec3 position; // and in the impostor's space: the object's, the bounding sphere's centre at the origin, its radius 1
	vec4 eye;      // the eye there (w 1), or the direction an orthographic view looks along (w 0)
	vec4 worldEye; // the same in the world
};

// sphere: ImpostorSphere (xyz the centre in the object's space, w the radius).
LelImpostorVertex LelImpostorBillboard(vec2 texCoord, mat4 model, mat4 inverseModel, vec4 sphere, mat4 projection, mat4 view)
{
	LelImpostorVertex result;
	vec3 centre = sphere.xyz;
	float radius = sphere.w;

	// The bounding sphere in the world (the largest scale of the object's axes).
	vec3 pivot = (model * vec4(centre, 1.0)).xyz;
	float worldRadius = radius * sqrt(max(dot(model[0].xyz, model[0].xyz), max(dot(model[1].xyz, model[1].xyz), dot(model[2].xyz, model[2].xyz))));

	// A perspective view looks from a point; an orthographic one (a directional light's shadow map) along a direction.
	mat4 inverseView = inverse(view);
	bool orthographic = projection[3][3] != 0.0;
	vec3 eye = inverseView[3].xyz;
	vec3 forward = -normalize(inverseView[2].xyz);
	vec3 toEye = orthographic ? -forward : eye - pivot;
	float eyeDistance = max(length(toEye), 1e-6);
	vec3 axis = toEye / eyeDistance;

	vec3 right = normalize(cross(abs(axis.y) < 0.999 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0), axis));
	vec3 up = cross(axis, right);
	vec3 planeCentre;
	float halfSize;
	if (orthographic)
	{
		planeCentre = pivot + axis * worldRadius;
		halfSize = worldRadius;
	}
	else
	{
		// An eye at the sphere (or inside it) still gets a plane beyond its near plane, as wide as the view.
		float near = projection[3][2] / (projection[2][2] - 1.0);
		float outside = max(eyeDistance, worldRadius * 1.05);
		float planeDistance = max(eyeDistance - worldRadius, near * 1.5);
		planeCentre = eye - axis * planeDistance;
		halfSize = planeDistance * worldRadius / sqrt(outside * outside - worldRadius * worldRadius);
	}

	vec2 corner = texCoord * 2.0 - 1.0;
	vec3 world = planeCentre + (right * corner.x + up * corner.y) * halfSize;
	result.clip = projection * view * vec4(world, 1.0);
	result.world = world;
	result.position = ((inverseModel * vec4(world, 1.0)).xyz - centre) / radius;
	if (orthographic)
	{
		result.worldEye = vec4(forward, 0.0);
		result.eye = vec4(mat3(inverseModel) * forward / radius, 0.0);
	}
	else
	{
		result.worldEye = vec4(eye, 1.0);
		result.eye = vec4(((inverseModel * vec4(eye, 1.0)).xyz - centre) / radius, 1.0);
	}

	return result;
}

#endif
