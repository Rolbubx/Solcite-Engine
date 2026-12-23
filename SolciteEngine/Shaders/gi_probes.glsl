// Light from the grids of irradiance probes: SAAIL's nested ones around the camera (Core/SaailGrids.cs), or the single one
// of an irradiance volume (Core/IrradianceVolume.cs). One texture holds everything (Core/IrradianceMaps.cs), the grids side
// by side along x. Needs uViewPos. GI_FAST takes the walls' distances unfiltered: for the many vertices of the grass.
#define GI_OCT 8      // directions along one side of a probe's distance map (IrradianceMaps.OctSide)
#define GI_LEVELS 3   // SaailGrids.Levels

uniform bool uGi;
uniform sampler3D uIrradiance;
uniform int uGiLevels;             // grids in use, the finest first
uniform vec3 uGiCounts;            // probes along each axis of a grid
uniform vec3 uGiMin[GI_LEVELS];    // where a grid's first probe is
uniform vec3 uGiCell[GI_LEVELS];   // from one probe to the next
uniform vec3 uGiWrap[GI_LEVELS];   // the first probe's place in the texture: the ones past the end continue at 0
uniform vec3 uGiCenter;            // a grid serves the box of this half size around here...
uniform vec3 uGiHalf[GI_LEVELS];
uniform vec3 uGiFade[GI_LEVELS];   // ...and fades out over this much beyond it
uniform float uGiIntensity;
uniform bool uGiDark;              // where the probes are not done yet: true = no light, false = leave the ambient light

ivec3 giTexel(int level, ivec3 probe)
{
    ivec3 counts = ivec3(uGiCounts);
    return (probe + ivec3(uGiWrap[level])) % counts + ivec3(level * counts.x, 0, 0);
}

// Texel of the distance map: beyond an edge of the octahedral square, the same edge continues mirrored
ivec2 giOctWrap(ivec2 t)
{
    if (t.x < 0 || t.x >= GI_OCT) t = ivec2(clamp(t.x, 0, GI_OCT - 1), GI_OCT - 1 - t.y);
    if (t.y < 0 || t.y >= GI_OCT) t = ivec2(GI_OCT - 1 - t.x, clamp(t.y, 0, GI_OCT - 1));
    return t;
}

vec2 giDistanceTexel(ivec3 at, ivec2 c)
{
    int index = c.x + c.y * GI_OCT;
    vec4 texel = texelFetch(uIrradiance, ivec3(at.xy, at.z + (3 + index / 2) * int(uGiCounts.z)), 0);
    return (index & 1) == 0 ? texel.xy : texel.zw;
}

// Mean and mean square of one over the distance from a probe to the walls towards d
vec2 giDistance(ivec3 at, vec3 d)
{
    d /= abs(d.x) + abs(d.y) + abs(d.z);
    vec2 oct = d.z >= 0.0 ? d.xy : (1.0 - abs(d.yx)) * vec2(d.x >= 0.0 ? 1.0 : -1.0, d.y >= 0.0 ? 1.0 : -1.0);
#ifdef GI_FAST
    return giDistanceTexel(at, clamp(ivec2((oct * 0.5 + 0.5) * float(GI_OCT)), ivec2(0), ivec2(GI_OCT - 1)));
#else
    vec2 t = (oct * 0.5 + 0.5) * float(GI_OCT) - 0.5;
    ivec2 corner = ivec2(floor(t));
    vec2 f = t - vec2(corner);
    vec2 sum = vec2(0.0);
    for (int i = 0; i < 4; ++i)
    {
        ivec2 o = ivec2(i & 1, i >> 1);
        vec2 w = mix(1.0 - f, f, vec2(o));
        sum += giDistanceTexel(at, giOctWrap(corner + o)) * w.x * w.y;
    }
    return sum;
#endif
}

// How far a probe stands from its point of the grid (xyz), and how much it counts (w): 0 = shut in, below 0 = not done yet
vec4 giShift(ivec3 at)
{
    return texelFetch(uIrradiance, ivec3(at.xy, at.z + (3 + GI_OCT * GI_OCT / 2) * int(uGiCounts.z)), 0);
}

// Adds a probe's harmonics of order 1
void giAdd(ivec3 at, float w, inout vec4 red, inout vec4 green, inout vec4 blue)
{
    int depth = int(uGiCounts.z);
    red += w * texelFetch(uIrradiance, at, 0);
    green += w * texelFetch(uIrradiance, at + ivec3(0, 0, depth), 0);
    blue += w * texelFetch(uIrradiance, at + ivec3(0, 0, 2 * depth), 0);
}

// The light a surface facing n receives, from one colour's harmonics of order 1. Reading them as they are goes below zero
// opposite a strong light; this curve has the same average and the same peak but never does (G. Hazel, "Reconstructing
// diffuse lighting from spherical harmonic data", Geomerics 2015).
float giReceived(vec4 h, vec3 n)
{
    float mean = h.x * 0.282095;
    if (mean <= 1e-6) return 0.0;
    vec3 v = h.wyz * (0.488603 / 3.0);
    float len = length(v);
    float r = min(len / mean, 1.0);
    float q = len > 1e-6 ? 0.5 + 0.5 * dot(v, n) / len : 0.5;
    float a = (1.0 - r) / (1.0 + r);
    return mean * (a + (1.0 - a) * (2.0 + 2.0 * r) * pow(max(q, 0.0), 1.0 + 2.0 * r));
}

// The light a surface at p facing n receives, blended from the eight probes of a grid around it, leaving out those a wall
// hides. a = how much of it is known: less than 1 where probes are not done yet, 0 if there is no usable probe around.
vec4 gridLight(int level, vec3 p, vec3 n)
{
    vec3 cell = uGiCell[level];
    float smallest = min(cell.x, min(cell.y, cell.z));
    // Looked up a little off the surface, so probes behind a wall weigh less
    vec3 g = clamp((p + n * cell * 0.3 - uGiMin[level]) / cell, vec3(0.0), uGiCounts - 1.0);
    ivec3 base = ivec3(min(g, uGiCounts - 2.0));
    vec3 f = g - vec3(base);
    // Tested off the surface itself, which the probes' distances end at, and a little towards the viewer: out of corners
    vec3 seen = p + (n * 0.4 + normalize(uViewPos - p) * 0.6) * smallest * 0.35;
    float minVariance = smallest * smallest * 0.01;

    vec4 red = vec4(0.0), green = vec4(0.0), blue = vec4(0.0);
    float total = 0.0, known = 0.0, missing = 0.0;
    for (int i = 0; i < 8; ++i)
    {
        ivec3 o = ivec3(i & 1, (i >> 1) & 1, i >> 2);
        ivec3 probe = base + o;
        ivec3 at = giTexel(level, probe);
        vec4 shift = giShift(at);
        if (shift.w == 0.0) continue;
        vec3 w3 = mix(1.0 - f, f, vec3(o));
        float share = max(w3.x * w3.y * w3.z, 1e-3);
        float done = clamp(shift.w, 0.0, 1.0);
        known += share * done;
        missing += share * (1.0 - done);
        if (done <= 0.0) continue;

        vec3 stands = uGiMin[level] + vec3(probe) * cell + shift.xyz;
        // Chebyshev's bound: how likely the probe sees this far in that direction
        vec3 to = seen - stands;
        float dist = max(length(to), 1e-4);
        vec2 m = giDistance(at, to / dist);
        float visible = 1.0;
        float inverse = 1.0 / dist;
        if (inverse < m.x)   // further than the wall
        {
            // The smallest variance is one of distance, turned into one of its inverse at the wall
            float wall2 = m.x * m.x;
            float variance = max(m.y - m.x * m.x, minVariance * wall2 * wall2);
            float beyond = m.x - inverse;
            visible = variance / (variance + beyond * beyond);
            visible = visible * visible * visible;
        }
        // Probes behind the surface count less; small weights are pressed down smoothly, so a probe fading out of sight
        // leaves no edge. Never all zero: a point no probe sees takes their plain blend.
        float facing = dot(normalize(stands - p + n * 1e-4), n) * 0.5 + 0.5;
        float w = max(visible * (facing * facing + 0.05), 1e-4);
        if (w < 0.2) w *= w * w / 0.04;
        w *= share * done;
        giAdd(at, w, red, green, blue);
        total += w;
    }
    if (total <= 0.0)
    {
        if (missing > 0.0) return vec4(0.0);
        // All eight are shut in: the closest usable ones a cell further
        ivec3 last = ivec3(uGiCounts) - 1;
        for (int i = 0; i < 64; ++i)
        {
            ivec3 probe = base + ivec3(i & 3, (i >> 2) & 3, i >> 4) - 1;
            if (any(lessThan(probe, ivec3(0))) || any(greaterThan(probe, last))) continue;
            ivec3 at = giTexel(level, probe);
            vec4 shift = giShift(at);
            if (shift.w <= 0.0) continue;
            vec3 to = uGiMin[level] + vec3(probe) * cell + shift.xyz - p;
            float w = 1.0 / max(dot(to, to), 1e-4);
            w *= w;
            giAdd(at, w, red, green, blue);
            total += w;
        }
        if (total <= 0.0) return vec4(0.0);
        known = 1.0;
    }
    float share = known / (known + missing);
    if (uGiLevels > 1) return vec4(vec3(giReceived(red, n), giReceived(green, n), giReceived(blue, n)) / total, share);
    // An irradiance volume: the plain cosine lobe over the harmonics, as in lit.frag's shLight
    vec4 basis = vec4(0.282095, vec3(n.y, n.z, n.x) * (0.488603 * 0.6666667));
    vec3 light = vec3(dot(red, basis), dot(green, basis), dot(blue, basis)) / total;
    return vec4(max(light, vec3(0.0)), share);
}

// The indirect light a surface at p facing n receives (rgb), and the share of the ambient light it takes the place of (a).
// Each grid leaves what it does not know, or fades out of, to the next wider one.
vec4 giLight(vec3 p, vec3 n)
{
    vec3 sum = vec3(0.0);
    float left = 1.0, inReach = 0.0;
    for (int level = 0; level < uGiLevels && left > 0.004; ++level)
    {
        vec3 outside = max(abs(p - uGiCenter) - uGiHalf[level], vec3(0.0)) / uGiFade[level];
        inReach = 1.0 - clamp(max(outside.x, max(outside.y, outside.z)), 0.0, 1.0);
        if (inReach <= 0.0) continue;
        vec4 grid = gridLight(level, p, n);
        float w = left * inReach * grid.a;
        sum += grid.rgb * w;
        left -= w;
    }
    if (uGiDark) left *= 1.0 - inReach;
    return vec4(sum * uGiIntensity, 1.0 - left);
}

// The ambient light at a surface, with the probes' in its place where they reach
vec3 giAmbient(vec3 ambient, vec3 p, vec3 n)
{
    if (!uGi) return ambient;
    vec4 light = giLight(p, n);
    return ambient * (1.0 - light.a) + light.rgb;
}
