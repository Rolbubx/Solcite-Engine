// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
// SAAIL's detail (Core/SaailDetail.cs): the light found close to every point on screen, in place of a part of the probes'.
// It is made at half the resolution from the depth of the picture, so a point only takes it from texels of its own depth:
// what they do not show (transparent objects, vertices moved by a custom shader) keeps the light of the probes.
// Needs gi_probes.glsl.
#ifdef SAAIL_DETAIL
uniform bool uDetail;
uniform sampler2DArray uDetailMap;   // layer 0: the light found, the share left of the probes'; layer 1: one over the depth
uniform vec2 uDetailScale;           // its texels per pixel
uniform bool uDetailTowards;         // ASAIL: layer 2 = where the light comes from
#endif

// n = the normal, with its map; p = the place in the world
vec3 giDetailed(vec3 ambient, vec3 n, vec3 p)
{
#ifdef SAAIL_DETAIL
    float inverse = SURFACE_INVERSE;   // changes evenly over a flat surface on screen, unlike the depth itself
    vec2 slope = SURFACE_INVERSE_SLOPE / uDetailScale;
    vec3 face = cross(SURFACE_POSITION_X, SURFACE_POSITION_Y);
    if (!uDetail) return ambient;
    vec2 g = gl_FragCoord.xy * uDetailScale - 0.5;
    ivec2 base = ivec2(floor(g)), last = textureSize(uDetailMap, 0).xy - 1;
    vec2 f = g - vec2(base);
    vec4 sum = vec4(0.0);
    vec3 towards = vec3(0.0);
    float total = 0.0;
    for (int i = 0; i < 4; ++i)
    {
        ivec2 o = ivec2(i & 1, i >> 1), at = clamp(base + o, ivec2(0), last);
        float wanted = inverse + dot(slope, vec2(o) - f);
        float off = abs(texelFetch(uDetailMap, ivec3(at, 1), 0).r - wanted) / inverse;
        vec2 w2 = mix(1.0 - f, f, vec2(o));
        float w = (w2.x * w2.y + 0.01) * clamp(2.0 - off * 100.0, 0.0, 1.0);   // within a hundredth, gone at two
        sum += texelFetch(uDetailMap, ivec3(at, 0), 0) * w;
        if (uDetailTowards) towards += texelFetch(uDetailMap, ivec3(at, 2), 0).rgb * w;
        total += w;
    }
    if (total <= 0.0) return ambient;
    if (uDetailTowards && dot(face, face) > 0.0)
    {
        // The light was gathered for the flat face. Tilted from there, a surface gets more from one side and less from the other,
        // and a part of what comes from everywhere is behind it.
        face = normalize(face);
        if (dot(face, uViewPos - p) < 0.0) face = -face;
        float bright = dot(sum.rgb, vec3(0.2126, 0.7152, 0.0722));
        if (bright > 1e-6) sum.rgb *= clamp(0.5 + 0.5 * dot(n, face) + dot(n, towards) / bright, 0.25, 2.0);
    }
    sum = mix(vec4(0.0, 0.0, 0.0, 1.0), sum / total, min(total * 20.0, 1.0));
    return ambient * sum.a + sum.rgb * uGiIntensity;
#else
    return ambient;
#endif
}
