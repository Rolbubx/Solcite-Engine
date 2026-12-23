// Occlusion test of every candidate object at once: one output pixel per object (1 = may be visible, 0 = hidden).
// The object's world box is projected to the screen, grown by a margin (the camera moves between this test and the frame
// that uses its answer), and compared with the Hi-Z pyramid at the level where the box covers a few texels (at most 4x4).
in vec2 vUV;
out vec4 FragColor;

uniform sampler2D uHiZ;       // pyramid of the farthest depth (level 0 = half the scene's size)
uniform sampler2D uBounds;    // RGBA32F, two texels per object: box minimum, box maximum (world space)
uniform int uCount;
uniform int uRowObjects;      // objects per row of the textures
uniform mat4 uViewProj;
uniform vec2 uScreen;         // the scene's size in pixels
uniform vec2 uHiZSize0;       // level 0 of the pyramid, in texels
uniform float uNear;
uniform float uFar;
uniform float uPad;           // margin in pixels
uniform int uLevels;

float Linear(float d)
{
    float z = d * 2.0 - 1.0;
    return 2.0 * uNear * uFar / (uFar + uNear - z * (uFar - uNear));
}

void main()
{
    ivec2 o = ivec2(gl_FragCoord.xy);
    int id = o.y * uRowObjects + o.x;
    if (id >= uCount) { FragColor = vec4(1.0); return; }

    vec3 lo = texelFetch(uBounds, ivec2(o.x * 2, o.y), 0).xyz;
    vec3 hi = texelFetch(uBounds, ivec2(o.x * 2 + 1, o.y), 0).xyz;

    vec2 mn = vec2(1e9), mx = vec2(-1e9);
    float nearest = 1.0;
    for (int i = 0; i < 8; i++)
    {
        vec3 c = vec3((i & 1) != 0 ? hi.x : lo.x, (i & 2) != 0 ? hi.y : lo.y, (i & 4) != 0 ? hi.z : lo.z);
        vec4 clip = uViewProj * vec4(c, 1.0);
        if (clip.w <= uNear * 0.5) { FragColor = vec4(1.0); return; }   // reaches the camera: never hidden
        vec3 ndc = clip.xyz / clip.w;
        mn = min(mn, (ndc.xy * 0.5 + 0.5) * uScreen);
        mx = max(mx, (ndc.xy * 0.5 + 0.5) * uScreen);
        nearest = min(nearest, ndc.z * 0.5 + 0.5);
    }
    mn = max(mn - uPad, vec2(0.0));
    mx = min(mx + uPad, uScreen);
    if (mx.x <= mn.x || mx.y <= mn.y) { FragColor = vec4(1.0); return; }   // off screen: frustum culling's business

    vec2 a = mn * (uHiZSize0 / uScreen);
    vec2 b = mx * (uHiZSize0 / uScreen);
    // A level where the rectangle spans at most 4x4 texels: tight enough that a block does not reach past the occluder's
    // edge (2x2 blocks of a coarse level often do, and then a hidden object is reported visible).
    float extent = max(b.x - a.x, b.y - a.y);
    int level = clamp(int(ceil(log2(max(extent / 3.0, 1.0)))), 0, uLevels - 1);
    ivec2 size = max(ivec2(uHiZSize0) >> level, ivec2(1));   // textureSize of a level that varies between invocations is wrong on some drivers
    float texel = float(1 << level);
    ivec2 p0 = clamp(ivec2(floor(a / texel)), ivec2(0), size - 1);
    ivec2 p1 = clamp(ivec2(floor(b / texel)), ivec2(0), size - 1);

    float farthest = 0.0;
    for (int y = p0.y; y <= p1.y; y++)
        for (int x = p0.x; x <= p1.x; x++)
            farthest = max(farthest, texelFetch(uHiZ, ivec2(x, y), level).r);

    float objectDistance = Linear(clamp(nearest, 0.0, 1.0));
    float occluderDistance = Linear(farthest);
    bool hidden = objectDistance > occluderDistance + 0.05 + 0.004 * objectDistance;   // a margin against depth noise
    FragColor = vec4(hidden ? 0.0 : 1.0);
}
