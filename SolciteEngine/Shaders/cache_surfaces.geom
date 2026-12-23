// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
// Lays every triangle flat along the axis it faces most, so that it covers as many pixels as it can
layout(triangles) in;
layout(triangle_strip, max_vertices = 3) out;

uniform vec3 uCacheMin;     // the corner of the level
uniform float uCacheWidth;  // metres the picture is wide and high

in VERTEX
{
    vec3 world;
    vec3 normal;
    vec2 uv;
    vec4 color;
} vs[];

out SURFACE
{
    vec3 world;
    vec3 normal;
    vec2 uv;
    vec4 color;
} gs;

void main()
{
    vec3 face = cross(vs[1].world - vs[0].world, vs[2].world - vs[0].world);
    vec3 a = abs(face);
    if (max(a.x, max(a.y, a.z)) <= 0.0) return;
    for (int i = 0; i < 3; ++i)
    {
        vec3 p = (vs[i].world - uCacheMin) / uCacheWidth * 2.0 - 1.0;
        gl_Position = vec4(a.x >= a.y && a.x >= a.z ? p.yz : a.y >= a.z ? p.xz : p.xy, 0.0, 1.0);
        gs.world = vs[i].world;
        gs.normal = dot(vs[i].normal, vs[i].normal) > 0.0 ? normalize(vs[i].normal) : normalize(face);
        gs.uv = vs[i].uv;
        gs.color = vs[i].color;
        EmitVertex();
    }
    EndPrimitive();
}
