// Proprietary (SAOS). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
// SAOS: a rectangle over the part of the screen where the software rasterizer drew clusters of this draw.
uniform usamplerBuffer uEntries;
uniform int uEntry;
uniform vec2 uSoftwareScreen;
flat out int vLayer;

void main()
{
    uvec4 area = texelFetch(uEntries, uEntry + 1);
    vec2 corner = vec2((gl_VertexID & 1) != 0 ? area.z : area.x, (gl_VertexID & 2) != 0 ? area.w : area.y);
    vLayer = gl_InstanceID;
    // Nothing drawn: left is still past right, and no pixel is covered
    gl_Position = area.x >= area.z || area.y >= area.w ? vec4(2.0, 2.0, 2.0, 1.0) : vec4(corner / uSoftwareScreen * 2.0 - 1.0, 0.0, 1.0);
}
