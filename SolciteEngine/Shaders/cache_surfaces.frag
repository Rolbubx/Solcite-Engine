// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
// Adds up what the surfaces in each cell look like. cache_resolve.comp makes averages of it. Whole numbers: the sums come
// out the same in whatever order the pixels arrive.
#define CACHE_SIDE 4
#define SUM_INTS 11

in SURFACE
{
    vec3 world;
    vec3 normal;
    vec2 uv;
    vec4 color;
} fs;

// Per brick, cell and face: weight, colour (3), emissive (3), normal (3), distance from the middle
layout(std430, binding = 0) buffer Sums { int sums[]; };
layout(std430, binding = 1) readonly buffer Slots { int slots[]; };   // per brick of the level: its place in the sums, or -1

uniform vec3 uCacheMin;
uniform float uCacheCell;
uniform ivec3 uCacheCounts;   // bricks

uniform vec4 uColor;
uniform bool uUnlit;
uniform bool uHasDiffuse;
uniform float uAlphaCutoff;
uniform sampler2D uDiffuseMap;
uniform vec3 uEmissive;
uniform bool uHasEmissive;
uniform sampler2D uEmissiveMap;

void add(int at, float weight, vec3 color, vec3 emissive, vec3 n, float off)
{
    int w = int(weight + 0.5);
    if (w <= 0) return;
    ivec3 c = ivec3(color * float(w) + 0.5), e = ivec3(emissive * float(w) + 0.5), m = ivec3(round(n * float(w)));
    atomicAdd(sums[at], w);
    for (int i = 0; i < 3; ++i)
    {
        atomicAdd(sums[at + 1 + i], c[i]);
        atomicAdd(sums[at + 4 + i], e[i]);
        atomicAdd(sums[at + 7 + i], m[i]);
    }
    atomicAdd(sums[at + 10], int(round(off * float(w))));
}

void main()
{
    vec4 base = uColor * fs.color;
    if (uHasDiffuse)
    {
        vec4 texel = texture(uDiffuseMap, fs.uv);
        if (texel.a < uAlphaCutoff) discard;
        base *= texel;
    }
    vec3 emissive = uEmissive * (uHasEmissive ? texture(uEmissiveMap, fs.uv).rgb : vec3(1.0));
    vec3 color = clamp(base.rgb, 0.0, 1.0);
    if (uUnlit)
    {
        emissive = base.rgb;
        color = vec3(0.0);
    }
    emissive = clamp(emissive, 0.0, 200.0);

    // Counted a little off the surface: one right between two cells would fall now in one, now in the other
    vec3 n = normalize(fs.normal);
    vec3 at = (fs.world - uCacheMin) / uCacheCell + n * 0.02;
    ivec3 cell = ivec3(floor(at));
    if (any(lessThan(cell, ivec3(0))) || any(greaterThanEqual(cell, uCacheCounts * CACHE_SIDE))) discard;
    ivec3 brick = cell / CACHE_SIDE, inside = cell - brick * CACHE_SIDE;
    int slot = slots[brick.x + uCacheCounts.x * (brick.y + uCacheCounts.y * brick.z)];
    if (slot < 0) discard;

    int first = ((slot * CACHE_SIDE + inside.z) * CACHE_SIDE + inside.y) * CACHE_SIDE + inside.x;
    for (int axis = 0; axis < 3; ++axis)
    {
        float w = n[axis] * n[axis];
        float off = clamp(at[axis] - float(cell[axis]) - 0.5, -0.5, 0.5);
        int face = axis * 2 + (n[axis] < 0.0 ? 1 : 0);
        add((first * 6 + face) * SUM_INTS, w * 1024.0, color, emissive, n, off);
        // The back of a sheet, for rays that come from behind it. It hardly counts where another surface faces that way.
        add((first * 6 + (face ^ 1)) * SUM_INTS, w * 16.0, color, emissive, -n, off);
    }
}
