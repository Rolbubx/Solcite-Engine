// Proprietary (ASAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
// What the triangles that rays meet look like (Core/TriangleScene.cs). Needs triangles.glsl.
struct TreeLook
{
    vec4 color;       // a = the layer of its texture; -1: none, -2: there was no room for it
    vec4 glow;        // the same
    vec2 uvScale;
    int colorShift;   // from a triangle to its colour
    int flags;        // 1 = not lit: its colour is its light, 2 = its triangles have colours
};

layout(std430, binding = 2) readonly buffer TreeLooks { TreeLook treeLooks[]; };
layout(std430, binding = 3) readonly buffer TreeColors { uint treeColors[]; };   // square roots
uniform sampler2DArray uTreeTextures;

// The colour and glow where a ray hit, averaged over about width metres. False if they are not known.
bool lookOf(TreeHit hit, float width, out vec3 color, out vec3 glow)
{
    TreeLook look = treeLooks[hit.id];
    color = look.color.rgb;
    glow = look.glow.rgb;
    if (look.color.a < -1.5 || look.glow.a < -1.5) return false;
    if ((look.flags & 2) != 0)
    {
        vec3 c = unpackUnorm4x8(treeColors[hit.triangle + look.colorShift]).rgb;
        color *= c * c;
    }
    if (max(look.color.a, look.glow.a) >= 0.0)
    {
        TreeTriangle on = treeTriangles[hit.triangle];
        TreeInstance of = treeInstances[hit.instance];
        vec2 a = unpackHalf2x16(on.uvA) * look.uvScale, ab = unpackHalf2x16(on.uvB) * look.uvScale - a, ac = unpackHalf2x16(on.uvC) * look.uvScale - a;
        // How many texels a metre is: from the sizes of the triangle on the texture and in the world
        vec3 n = cross(on.ab, on.ac), x = of.toLocalX.xyz, y = of.toLocalY.xyz, z = of.toLocalZ.xyz;
        float inWorld = length(n.x * x + n.y * y + n.z * z) / max(abs(dot(x, cross(y, z))), 1e-30);
        float perMetre = float(textureSize(uTreeTextures, 0).x) * sqrt(abs(ab.x * ac.y - ab.y * ac.x) / max(inWorld, 1e-20));
        float level = log2(max(perMetre * width, 1.0));
        vec2 uv = a + ab * hit.at.x + ac * hit.at.y;
        if (look.color.a >= 0.0) color *= textureLod(uTreeTextures, vec3(uv, look.color.a), level).rgb;
        if (look.glow.a >= 0.0) glow *= textureLod(uTreeTextures, vec3(uv, look.glow.a), level).rgb;
    }
    if ((look.flags & 1) != 0)
    {
        glow = color;
        color = vec3(0.0);
    }
    color = clamp(color, 0.0, 1.0);
    return true;
}
