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
uniform sampler2DMS colorMS;
uniform sampler2DMS depthMS;
uniform int sampleCount;
out vec4 FragColor;

void main()
{
	ivec2 pixel = ivec2(gl_FragCoord.xy);
	vec4 color = vec4(0.0);
	float depth = 0.0;
	for (int i = 0; i < sampleCount; ++i)
	{
		color += texelFetch(colorMS, pixel, i);
		depth += texelFetch(depthMS, pixel, i).r;
	}
	FragColor = color / float(sampleCount);
	// A covered fraction at a silhouette should also limit only part of a fog ray.
	gl_FragDepth = depth / float(sampleCount);
}
/////Fragment
