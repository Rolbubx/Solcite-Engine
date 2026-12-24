// What shelters from the rain: the depth of the scene seen from above (Core/RainMap.cs). 1 = the rain gets there.
uniform bool uRainMapOn;
uniform sampler2D uRainMap;
uniform mat4 uRainMapMatrix;

#define RAIN_BIAS (0.2 / 256.0)   // 20 cm of the map's 256 m of depth: a surface does not shelter itself

float rainSample(vec2 uv, float depth)
{
    return depth - RAIN_BIAS <= textureLod(uRainMap, uv, 0.0).r ? 1.0 : 0.0;
}

// The share of a square around p that the rain gets to, from 0 to 1: (2 * taps + 1) pictures a side, the middle ones
// counting most. spacing is in pixels of the map (6 cm each).
float rainShare(vec3 p, int taps, float spacing)
{
    if (!uRainMapOn) return 1.0;
    vec3 q = (uRainMapMatrix * vec4(p, 1.0)).xyz * 0.5 + 0.5;
    if (any(lessThan(q, vec3(0.0))) || any(greaterThan(q, vec3(1.0)))) return 1.0;   // beyond the map: in the open
    float sum = 0.0, total = 0.0;
    for (int y = -taps; y <= taps; ++y)
        for (int x = -taps; x <= taps; ++x)
        {
            float w = float((taps + 1 - abs(x)) * (taps + 1 - abs(y)));
            sum += rainSample(q.xy + vec2(x, y) * (spacing / 1024.0), q.z) * w;
            total += w;
        }
    return sum / total;
}

// For drops and splashes: they thin out towards the shelter
float rainReaches(vec3 p)
{
    return smoothstep(0.0, 1.0, rainShare(p, 1, 6.0));
}

// For wet surfaces: the edge of the dry patch fades over about a metre, a little uneven like real damp ground
float rainReachesSoft(vec3 p)
{
    vec2 uneven = vec2(sin(p.z * 5.3 + sin(p.x * 2.1) * 2.0), sin(p.x * 4.7 + sin(p.z * 2.9) * 2.0)) * 0.08;
    return smoothstep(0.0, 1.0, rainShare(p + vec3(uneven.x, 0.0, uneven.y), 3, 3.0));
}
