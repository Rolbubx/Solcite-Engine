// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
// SAAIL's lighting cache (Core/LightingCache.cs): the light leaving the surfaces around the camera, for rays that hit them.
// Cells of a quarter of a probe's spacing, one level per level of the distance field, wrapped like it. A cell keeps apart
// the light of the surfaces facing each way along the three axes, so the lit side of a wall does not show on the other.
// Needs field.glsl.
#define CACHE_SIDE 4   // cells per probe spacing (LightingCache.Side)

uniform sampler3D uCache;   // rgb = light, a = 0: no surface, else 1 + how far it lies from the middle, in cells (-0.5..0.5)

float cacheCell(int level) { return uFieldSpacing[level] / float(CACHE_SIDE); }

vec3 cacheCentre(int level, ivec3 cell) { return (vec3(cell) + 0.5) * cacheCell(level) - 0.5 * uFieldSpacing[level]; }

// Where a cell of the world is in the textures: levels side by side along y, faces (+x, -x, +y, -y, +z, -z) along z
ivec3 cacheTexel(int level, ivec3 cell, int face)
{
    ivec3 size = ivec3(uFieldCounts) * CACHE_SIDE;
    ivec3 at = ivec3(mod(vec3(cell), vec3(size)));
    return at + ivec3(0, level * size.y, face * size.z);
}

// What cells hold (such as uCache) for the surface at p that faces n. a = 0 where no surface is known.
vec4 cacheRead(sampler3D cells, int level, vec3 p, vec3 n)
{
    vec3 g = (p + 0.5 * uFieldSpacing[level]) / cacheCell(level) - 0.5;
    ivec3 base = ivec3(floor(g));
    vec3 f = g - vec3(base);
    vec3 sum = vec3(0.0);
    float total = 0.0;
    for (int i = 0; i < 8; ++i)
    {
        ivec3 o = ivec3(i & 1, (i >> 1) & 1, i >> 2);
        vec3 w3 = mix(1.0 - f, f, vec3(o));
        float near = max(w3.x * w3.y * w3.z, 1e-3);
        for (int axis = 0; axis < 3; ++axis)
        {
            float facing = n[axis] * n[axis];
            if (facing < 1e-3) continue;
            vec4 light = texelFetch(cells, cacheTexel(level, base + o, axis * 2 + (n[axis] < 0.0 ? 1 : 0)), 0);
            if (light.a <= 0.0) continue;
            // Another surface facing the same way, above or below this one, counts less the further off it is
            float off = float(o[axis]) + light.a - 1.0 - f[axis];
            float w = near * facing * exp(-3.0 * off * off);
            sum += light.rgb * w;
            total += w;
        }
    }
    return total > 0.0 ? vec4(sum / total, 1.0) : vec4(0.0);
}

// The light leaving the surface at p that faces n (from fieldTrace and fieldNormal)
vec4 cacheLight(int level, vec3 p, vec3 n) { return cacheRead(uCache, level, p, n); }
