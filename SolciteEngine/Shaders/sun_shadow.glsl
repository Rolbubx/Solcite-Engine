// The sun's cascaded shadow maps (Core/ShadowMap.cs): four tiles of one texture, the first around what is near the
// camera, each next one wider. A point uses the finest cascade that contains it.
#define SHADOW_CASCADES 4
uniform sampler2D uShadowMap;
uniform mat4 uCascadeMatrix[SHADOW_CASCADES];
uniform float uCascadeTexel[SHADOW_CASCADES];   // world size of one texel
uniform float uCascadeDepth[SHADOW_CASCADES];   // world length of the depth range
uniform float uShadowSoftness;                  // width of the shadows' edges in world units (Sun.ShadowSoftness), 0 = as sharp as the map allows

// xy = where p falls in the cascade (0..1), z = its depth
vec3 cascadeCoord(int c, vec3 p)
{
    return (uCascadeMatrix[c] * vec4(p, 1.0)).xyz * 0.5 + 0.5;   // orthographic: w is 1
}

// The finest cascade holding p, or SHADOW_CASCADES beyond them all. weight falls to 0 towards that cascade's edge:
// blend with the next one (or with "lit" after the last) so no line shows where they meet.
// softness: width of the blur the caller applies, so that it fits in the cascade.
int sunCascade(vec3 p, float softness, out float weight)
{
    float tile = float(textureSize(uShadowMap, 0).x) * 0.5;
    weight = 1.0;
    for (int c = 0; c < SHADOW_CASCADES; ++c)
    {
        vec3 s = cascadeCoord(c, p);
        vec2 edge = min(s.xy, 1.0 - s.xy);
        float inside = min(edge.x, edge.y) - 0.01 - 0.5 * softness / (uCascadeTexel[c] * tile);
        if (inside <= 0.0 || s.z > 1.0) continue;
        weight = clamp(inside / 0.08, 0.0, 1.0);
        return c;
    }
    return SHADOW_CASCADES;
}

int sunCascade(vec3 p, out float weight) { return sunCascade(p, 0.0, weight); }

// The stored depth at uv (0..1 within cascade c), never reading into a neighbouring tile
float cascadeDepth(int c, vec2 uv)
{
    float texel = 2.0 / float(textureSize(uShadowMap, 0).x);
    uv = clamp(uv, vec2(0.5 * texel), vec2(1.0 - 0.5 * texel));
    return texture(uShadowMap, (uv + vec2(float(c & 1), float(c >> 1))) * 0.5).r;
}

// Weights of the four texels around a position f (0..1) between the middle two: a cubic B-spline
vec4 shadowWeights(float f)
{
    float g = 1.0 - f;
    return vec4(g * g * g, 3.0 * f * f * f - 6.0 * f * f + 4.0, 3.0 * g * g * g - 6.0 * g * g + 4.0, f * f * f) / 6.0;
}

// How much of the 4 x 4 texels around uv (in texels: uv * size) store a depth nearer than z, weighted so that the result
// changes smoothly with uv: a soft edge without noise or stair-steps. The texels are read four at a time.
float shadowFilter(sampler2D map, vec2 uv, float size, float z)
{
    vec2 t = uv * size - 0.5;
    vec2 base = floor(t);
    vec4 wx = shadowWeights(t.x - base.x), wy = shadowWeights(t.y - base.y);
    float shadow = 0.0;
    for (int j = 0; j < 4; j += 2)
        for (int i = 0; i < 4; i += 2)
        {
            vec4 nearer = vec4(greaterThan(vec4(z), textureGather(map, (base + vec2(i, j)) / size)));
            // textureGather's order: (0,1), (1,1), (1,0), (0,0)
            shadow += dot(nearer, vec4(wx[i] * wy[j + 1], wx[i + 1] * wy[j + 1], wx[i + 1] * wy[j], wx[i] * wy[j]));
        }
    return shadow;
}

// shadowFilter within cascade c, never reading into a neighbouring tile
float cascadeFilter(int c, vec2 uv, float z)
{
    float size = float(textureSize(uShadowMap, 0).x);
    float edge = 4.0 / size;   // two texels, in the cascade's own 0..1
    uv = clamp(uv, vec2(edge), vec2(1.0 - edge));
    return shadowFilter(uShadowMap, (uv + vec2(float(c & 1), float(c >> 1))) * 0.5, size, z);
}

// ---- soft edges (uShadowSoftness) ----------------------------------------------------------------

// Radius of the blur in texels of cascade c
float softRadius(int c) { return 0.5 * uShadowSoftness / uCascadeTexel[c]; }

// How much of the blur of softFilter to use: none where it is narrower than what the plain filter already does
float softAmount(int c) { return smoothstep(1.0, 2.5, softRadius(c)); }

// How the depth of a flat surface with normal n changes across cascade c (both 0..1). The blur follows the surface with
// it: a larger bias would do too, but detaches the shadows from what casts them.
vec2 cascadeSlope(int c, vec3 n)
{
    vec3 l = mat3(uCascadeMatrix[c]) * n;
    float tile = float(textureSize(uShadowMap, 0).x) * 0.5;
    float ratio = uCascadeTexel[c] * tile / uCascadeDepth[c];   // width of the cascade / its depth
    vec2 slope = l.xy / min(l.z, -1e-5) * -ratio;               // of the surface in the world: 1 = 45 degrees
    float steep = length(slope);
    return slope * min(1.0, 16.0 / max(steep, 1e-5)) * ratio;
}

// How much of a disc of softRadius(c) around uv stores a depth nearer than z. angle turns the disc: a different one for
// each pixel (shadowAngle) trades steps in the edge for fine grain.
float softFilter(int c, vec2 uv, float z, vec2 slope, float angle, int taps)
{
    float size = float(textureSize(uShadowMap, 0).x);
    float radius = softRadius(c) * 2.0 / size;
    vec2 tile = vec2(float(c & 1), float(c >> 1));
    float shadow = 0.0;
    for (int i = 0; i < taps; ++i)
    {
        float a = angle + float(i) * 2.39996323;   // the golden angle: an even spiral
        vec2 offset = vec2(cos(a), sin(a)) * sqrt((float(i) + 0.5) / float(taps)) * radius;
        vec2 at = clamp(uv + offset, vec2(2.0 / size), vec2(1.0 - 2.0 / size));   // never into a neighbouring tile
        vec2 t = (at + tile) * 0.5 * size - 0.5;
        vec2 base = floor(t), f = t - base;
        float ref = min(z + dot(at - uv, slope), 1.0);   // an empty map stores 1: past its far end nothing is in the way
        vec4 nearer = vec4(greaterThan(vec4(ref), textureGather(uShadowMap, (base + 1.0) / size)));
        shadow += mix(mix(nearer.w, nearer.z, f.x), mix(nearer.x, nearer.y, f.x), f.y);
    }
    return shadow / float(taps);
}

// An angle for softFilter that differs between neighbouring pixels (interleaved gradient noise)
float shadowAngle(vec2 pixel)
{
    return 6.2831853 * fract(52.9829189 * fract(dot(floor(pixel), vec2(0.06711056, 0.00583715))));
}
