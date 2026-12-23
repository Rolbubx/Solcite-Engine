// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
// What the rays of SAAIL's detail (saail_detail_trace.comp) and of ASAIL (asail_*.comp) share: the surfaces on screen, the light
// they show, and the light of the probes. Needs saail_detail.glsl, field.glsl, cache.glsl and gi_probes.glsl.
uniform sampler2D uDepth;
uniform sampler2D uMotion;       // saail_motion.frag; a = 0: did not move
uniform sampler2D uPicture;      // the last frame's, lit
uniform sampler2D uSurfacesBefore;
uniform bool uHasPicture;
uniform mat4 uToClip;            // from a place relative to the camera, this frame...
uniform mat4 uToClipBefore;      // ...and in the last one
uniform float uNear;
uniform float uFar;
uniform float uReach;            // how far the rays go, in metres
uniform float uTexelSize;        // of a texel, one metre away
uniform float uIntensity;        // SAAIL's: it is in the picture's light
uniform int uRays;
uniform int uSteps;
uniform int uFrame;

#define MAX_LIGHT 8.0            // a glint would leave a bright spot that takes long to go

float depthAt(ivec2 at)
{
    float z = texelFetch(uDepth, at, 0).r;
    return z >= 1.0 ? 1e9 : 2.0 * uNear * uFar / (uFar + uNear - (z * 2.0 - 1.0) * (uFar - uNear));
}

vec3 placeAt(ivec2 at) { return rayThrough(at) * depthAt(at); }

// From p to the next texel along an axis, on the side where the surface goes on straighter: one over the depth changes evenly
// there. straight = how far off that is on the better side, as a share of the depth.
vec3 along(ivec2 at, ivec2 axis, vec3 p, float z, inout float straight)
{
    ivec2 last = textureSize(uDepth, 0) - 1;
    vec2 bend;
    for (int i = 0; i < 2; ++i)
    {
        ivec2 o = i == 0 ? axis : -axis, one = at + o, two = one + o;
        if (any(lessThan(two, ivec2(0))) || any(greaterThan(two, last))) bend[i] = 1e9;
        else bend[i] = abs(1.0 / z - 2.0 / depthAt(one) + 1.0 / depthAt(two));
    }
    straight = max(straight, min(bend.x, bend.y) * z);
    return bend.x <= bend.y ? placeAt(at + axis) - p : p - placeAt(at - axis);
}

float noise(vec2 p) { return fract(52.9829189 * fract(dot(p, vec2(0.06711056, 0.00583715)))); }

vec3 tamed(vec3 light)
{
    light = max(light, vec3(0.0));
    return light * min(1.0, MAX_LIGHT / max(luminance(light), 1e-4));
}

// The light of the surface at p (relative to the camera), from the cache; a = 0 where it knows none
vec4 cached(vec3 p, vec3 d)
{
    vec3 world = uViewPos + p;
    int level = fieldLevel(world);
    if (level < 0) return vec4(0.0);
    vec3 n = fieldNormal(level, world);
    float away = dot(n, d);
    if (away > 0.25) n = -n;   // a thin thing: the normal is that of its far side
    else if (away > 0.0) n = normalize(n - d * (away + 0.01));
    // Looked up a little towards where the ray comes from: next to a corner, a cell may hold the outside of the house too
    vec3 back = -d * cacheCell(level) * 0.75;
    return cacheLight(level, world + back - n * dot(back, n), n);
}

// The light of what is on screen at a texel, as the last frame showed it; else, but for ASAIL, the cache's. a = 0 if not known.
vec4 pictured(ivec2 at, vec3 p, vec3 d)
{
    vec4 light = vec4(0.0);
    if (uHasPicture)
    {
        vec4 motion = texelFetch(uMotion, at, 0);
        vec3 before = motion.xyz;
        if (motion.w == 0.0)
        {
            vec4 clip = uToClipBefore * vec4(p, 1.0);
            before = clip.w > 0.01 ? vec3(clip.xy / clip.w * 0.5 + 0.5, 1.0 / clip.w) : vec3(-1.0);
        }
        if (all(greaterThan(before.xy, vec2(0.0))) && all(lessThan(before.xy, vec2(1.0))))
        {
            // Seen from its other side, it is another surface that the ray met: the bottom of a table whose top shows
            vec4 seen = textureLod(uSurfacesBefore, before.xy, 0.0);
            if (abs(seen.z - before.z) < before.z * 0.05 && dot(unpackNormal(seen.xy), d) < 0.0) light = vec4(tamed(textureLod(uPicture, before.xy, 0.0).rgb), 1.0);
        }
    }
    if (light.a > 0.0 && uIntensity <= 1.0) return light;
#ifdef ASAIL
    if (light.a <= 0.0) return light;   // a ray through the triangles knows better
#endif
    // Shown stronger than it is, light going back and forth between two surfaces would grow without end: not through the cache
    vec4 known = cached(p, d);
    if (light.a <= 0.0) return known;
    return vec4(min(light.rgb, max(known.rgb * 1.5, light.rgb / uIntensity)), 1.0);
}

// Follows a ray for uReach metres through what is on screen. 1 = it met something, whose light is known; 0 = nothing is in the
// way; -1 = the screen does not know. clear = how far it is free for certain.
int onScreen(vec3 p, vec3 n, vec3 d, float texel, float jitter, out float clear, out vec4 light)
{
    ivec2 size = textureSize(uDepth, 0);
    vec3 from = p + n * texel;
    vec4 clip0 = uToClip * vec4(from, 1.0), clipD = uToClip * vec4(d, 0.0);
    clear = 0.0;
    light = vec4(0.0);
    for (int i = 0; i < uSteps; ++i)
    {
        float k = (float(i) + jitter) / float(uSteps);
        float t = uReach * max(k * k, 0.0) + texel;   // shorter steps close by
        if (t > uReach) break;
        vec4 clip = clip0 + clipD * t;
        vec2 uv = clip.xy / clip.w * 0.5 + 0.5;
        if (clip.w < uNear || any(lessThan(uv, vec2(0.0))) || any(greaterThanEqual(uv, vec2(1.0)))) return -1;
        ivec2 at = ivec2(uv * vec2(size));
        float behind = clip.w - depthAt(at);
        if (behind > texel * 0.5 + clip.w * 0.002)
        {
            if (behind > (t - clear) * 1.5 + 0.05) return -1;   // it goes behind something, or this is that thick
            light = pictured(at, placeAt(at), d);
            return light.a > 0.0 ? 1 : -1;
        }
        clear = t;
    }
    return 0;
}

// The place and the normal of what is at a texel, z deep. False for the tip of something, a wire: there is no telling which way it faces.
bool surfaceAt(ivec2 at, float z, out vec3 p, out vec3 n)
{
    // On each axis from the side that lies on the same flat surface, so that edges and corners do not bend the normal
    p = rayThrough(at) * z;
    float straight = 0.0;
    vec3 dx = along(at, ivec2(1, 0), p, z, straight), dy = along(at, ivec2(0, 1), p, z, straight);
    n = vec3(0.0);
    if (straight > 0.05) return false;
    n = normalize(cross(dx, dy));
    if (dot(n, p) > 0.0) n = -n;
    return true;
}

// How bright the light is per direction (harmonics of order 1) at one of the eight probes around p, picked by chance: over the
// frames that comes to the blend of all, for an eighth of the cost. All 0 where that probe is of no use.
vec4 probeNear(vec3 p, vec3 n, vec3 chance)
{
    int level = 0;
    while (level < uGiLevels - 1 && any(greaterThan(abs(p - uGiCenter), uGiHalf[level] + uGiFade[level] * chance))) ++level;
    vec3 cell = uGiCell[level];
    vec3 g = clamp((p + n * cell * 0.3 - uGiMin[level]) / cell, vec3(0.0), uGiCounts - 1.0);
    ivec3 base = ivec3(min(g, uGiCounts - 2.0));
    ivec3 probe = base + ivec3(lessThan(chance, g - vec3(base))), at = giTexel(level, probe);
    vec4 shift = giShift(at);
    if (shift.w <= 0.0) return vec4(0.0);
    vec3 to = p + n * cell * 0.2 - (uGiMin[level] + vec3(probe) * cell + shift.xyz);
    float dist = max(length(to), 1e-4);
    if (1.0 / dist < giDistance(at, to / dist).x * 0.8) return vec4(0.0);   // behind a wall
    vec4 red = vec4(0.0), green = vec4(0.0), blue = vec4(0.0);
    giAdd(at, 1.0, red, green, blue);
    return red * 0.2126 + green * 0.7152 + blue * 0.0722;
}

// The probes' light from direction d, up to a factor
float fromProbes(vec4 h, vec3 d)
{
    float mean = h.x * 0.282095;
    return mean > 1e-6 ? max(mean + 0.488603 * dot(h.wyz, d), mean * 0.1) : 1.0;
}
