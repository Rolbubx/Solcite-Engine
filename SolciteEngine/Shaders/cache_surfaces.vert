// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
// Draws objects into the cells of SAAIL's lighting cache (Core/LightingCache.cs)
layout(location = 0) in vec3 aPosition;
layout(location = 1) in vec3 aNormal;
layout(location = 2) in vec2 aUV;
layout(location = 4) in vec4 aColor;

uniform mat4 uModel;
uniform mat3 uNormalMatrix;
uniform vec2 uUvScale;

out VERTEX
{
    vec3 world;
    vec3 normal;
    vec2 uv;
    vec4 color;
} vs;

void main()
{
    vs.world = (uModel * vec4(aPosition, 1.0)).xyz;
    vs.normal = uNormalMatrix * aNormal;
    vs.uv = aUV * uUvScale;
    vs.color = aColor;
    gl_Position = vec4(vs.world, 1.0);
}
