// What shelters from the rain: the depth of the scene seen from above (Core/RainMap.cs). 1 = the rain gets there.
uniform bool uRainMapOn;
uniform sampler2D uRainMap;
uniform mat4 uRainMapMatrix;
uniform int uRainMapCurrent;    // the map holds two pictures side by side: this one is the newest
uniform float uRainFade;        // 0..1 from the other one to it

#define RAIN_BIAS (0.2 / 256.0)   // 20 cm of the map's 256 m of depth: a surface does not shelter itself

float rainSample(vec2 uv, float depth, int picture)
{
    uv.x = (clamp(uv.x, 0.0005, 0.9995) + float(picture)) * 0.5;
    return depth - RAIN_BIAS <= textureLod(uRainMap, uv, 0.0).r ? 1.0 : 0.0;
}

// The share of a square around q that the rain gets to in one picture: (2 * taps + 1) points a side, the middle ones
// counting most. spacing is in pixels of the map (6 cm each).
float rainSquare(vec3 q, int taps, float spacing, int picture)
{
    float sum = 0.0, total = 0.0;
    for (int y = -taps; y <= taps; ++y)
        for (int x = -taps; x <= taps; ++x)
        {
            float w = float((taps + 1 - abs(x)) * (taps + 1 - abs(y)));
            sum += rainSample(q.xy + vec2(x, y) * (spacing / 1024.0), q.z, picture) * w;
            total += w;
        }
    return sum / total;
}

// The same around p, part of the way from the picture before to the newest one
float rainShare(vec3 p, int taps, float spacing, float fade)
{
    if (!uRainMapOn) return 1.0;
    vec3 q = (uRainMapMatrix * vec4(p, 1.0)).xyz * 0.5 + 0.5;
    if (any(lessThan(q, vec3(0.0))) || any(greaterThan(q, vec3(1.0)))) return 1.0;   // beyond the map: in the open
    float now = rainSquare(q, taps, spacing, uRainMapCurrent);
    return fade >= 1.0 ? now : mix(rainSquare(q, taps, spacing, 1 - uRainMapCurrent), now, smoothstep(0.0, 1.0, fade));
}

// For drops and splashes: they thin out towards the shelter
float rainReaches(vec3 p)
{
    return smoothstep(0.0, 1.0, rainShare(p, 1, 6.0, min(uRainFade * 3.0, 1.0)));
}

// For wet surfaces: the edge of the dry patch fades over about a metre, a little uneven like real damp ground
float rainReachesSoft(vec3 p)
{
    vec2 uneven = vec2(sin(p.z * 5.3 + sin(p.x * 2.1) * 2.0), sin(p.x * 4.7 + sin(p.z * 2.9) * 2.0)) * 0.08;
    return smoothstep(0.0, 1.0, rainShare(p + vec3(uneven.x, 0.0, uneven.y), 3, 3.0, uRainFade));
}
