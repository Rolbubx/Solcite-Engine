// Water that flows (FluidVolume): the look of water.frag, with ripples and foam that the current carries along, and
// with the shadows of the sun, as this water is often under a roof.
struct DirLight { vec3 direction; vec3 color; };

in vec3 vWorldPos;
in vec4 vClip;
in vec2 vSlope;
in vec2 vFlow;
in float vDepth;
in float vFall;
in float vAlong;
in float vLanding;

out vec4 FragColor;

uniform sampler2D uSceneColor;   // the scene without this water
uniform sampler2D uSceneDepth;
uniform sampler2D uRippleMap;    // rg = slope, a = height

uniform vec3 uViewPos;
uniform float uTime;
uniform float uNear;
uniform float uFar;

uniform vec3 uAmbient;
uniform bool uHasDirLight;
uniform DirLight uDirLight;
uniform bool uShadowsEnabled;
uniform float uShadowBias;
uniform float uIblSpecular;
uniform float uFogDensity;
uniform vec3 uFogColor;

uniform bool uHasProbe;
uniform samplerCube uProbeMap;
uniform vec3 uProbeCenter;
uniform float uProbeRadius;
uniform bool uProbeBox;
uniform vec3 uProbeBoxMin;
uniform vec3 uProbeBoxMax;
uniform float uProbeIntensity;

uniform vec3 uShallowColor;
uniform vec3 uDeepColor;
uniform vec3 uAbsorption;
uniform float uDepthColorRate;
uniform float uRippleStrength;
uniform float uRefractionStrength;
uniform float uFoamAmount;

#include "sky_light.glsl"
#include "sun_shadow.glsl"
#include "gi_probes.glsl"

float linearDepth(float d)
{
    float z = d * 2.0 - 1.0;
    return 2.0 * uNear * uFar / (uFar + uNear - z * (uFar - uNear));
}

vec2 hash22(vec2 p)
{
    vec3 q = fract(vec3(p.xyx) * vec3(0.1031, 0.1030, 0.0973));
    q += dot(q, q.yzx + 33.33);
    return fract((q.xx + q.yz) * q.zy);
}

// How much of the sun gets here (four taps are enough: the surface moves)
float sunCascadeLight(int c, vec3 p)
{
    vec3 s = cascadeCoord(c, p + vec3(0.0, uCascadeTexel[c] * 1.5, 0.0));
    float bias = uShadowBias * 400.0 * uCascadeTexel[c] * 4.0 / uCascadeDepth[c];
    float texel = 2.0 / float(textureSize(uShadowMap, 0).x), sum = 0.0;
    for (int i = 0; i < 4; ++i)
        sum += s.z - bias > cascadeDepth(c, s.xy + (vec2(i & 1, i >> 1) - 0.5) * texel * 1.5) ? 0.0 : 1.0;
    return sum * 0.25;
}

float sunLight(vec3 p)
{
    if (!uShadowsEnabled) return 1.0;
    float weight;
    int c = sunCascade(p, weight);
    if (c >= SHADOW_CASCADES) return 1.0;
    float light = sunCascadeLight(c, p);
    if (weight < 1.0) light = mix(c + 1 < SHADOW_CASCADES ? sunCascadeLight(c + 1, p) : 1.0, light, weight);
    return light;
}

// ---- carried by the current ------------------------------------------------------------------------------
// A pattern dragged along by a flow that differs from place to place gets torn apart. So it is dragged for a moment
// only and starts again, twice, half a turn apart: one fades out while the other is in its best years.
const float TURN = 0.8;   // seconds

vec2 rippleLayer(vec2 p, float turn)
{
    float age = fract(uTime / TURN + turn);
    vec2 q = p - vFlow * (age - 0.5) * TURN + turn * 7.3;
    vec2 idle = vec2(0.03, 0.021) * uTime;
    vec2 a = texture(uRippleMap, q * 0.55 + idle).rg * 2.0 - 1.0;
    vec2 b = texture(uRippleMap, q.yx * 1.7 - idle * 1.7).gr * 2.0 - 1.0;
    return (a + b * 0.6) * (1.0 - abs(age * 2.0 - 1.0));
}

// Distance to the nearest wall between bubbles, as in water.frag
float bubbleWalls(vec2 p)
{
    vec2 id = floor(p), f = fract(p);
    float d1 = 8.0, d2 = 8.0;
    for (int j = -1; j <= 1; ++j)
        for (int i = -1; i <= 1; ++i)
        {
            vec2 g = vec2(float(i), float(j));
            vec2 r = g + 0.5 + 0.38 * sin(uTime * 0.8 + 6.2831853 * hash22(id + g)) - f;
            float d = dot(r, r);
            if (d < d1) { d2 = d1; d1 = d; }
            else if (d < d2) d2 = d;
        }
    return sqrt(d2) - sqrt(d1);
}

float foamLayer(vec2 p, float turn, float density, float footprint)
{
    float age = fract(uTime / TURN + turn);
    vec2 q = p - vFlow * (age - 0.5) * TURN + turn * 7.3;
    q += (textureLod(uRippleMap, q * 0.27, 4.5).rg - 0.5) * 0.9;
    // Milky patches, torn at their edges, with bubbles that show as thinner spots in them
    float patches = textureLod(uRippleMap, q * 0.31 + 0.17, 3.0).a * 0.6 + textureLod(uRippleMap, q * 1.3, 2.0).a * 0.4;
    float milk = smoothstep(0.75 - 0.6 * density, 1.05 - 0.5 * density, patches);
    float wall = density * 0.45, aa = max(footprint * 9.0, 0.16);
    float bubbles = 1.0 - smoothstep(wall - aa, wall + aa, bubbleWalls(q * 9.0));
    return milk * mix(0.45, 1.0, bubbles) * (1.0 - abs(age * 2.0 - 1.0));
}

float foamCover(vec2 p, float density, float footprint)
{
    if (density < 0.01) return 0.0;
    density = min(density, 1.3);
    float far = smoothstep(0.015, 0.05, footprint), haze = clamp(density * 0.6, 0.0, 1.0);
    if (far >= 1.0) return haze;
    float lace = foamLayer(p, 0.0, density, footprint) + foamLayer(p, 0.5, density, footprint);
    return mix(max(lace, haze * 0.3), haze, far);
}

vec3 skyIn(vec3 r)
{
    vec3 sky = uIbl ? shLight(r, vec3(1.0, 0.9, 0.55)) * uIblSpecular : uAmbient * 2.5;
    if (!uHasProbe) return sky;
    vec3 dir = r;
    if (uProbeBox)
    {
        vec3 furthest = max((uProbeBoxMax - vWorldPos) / r, (uProbeBoxMin - vWorldPos) / r);
        float hit = min(min(furthest.x, furthest.y), furthest.z);
        if (hit > 0.0) dir = vWorldPos + r * hit - uProbeCenter;
    }
    float weight = 1.0 - smoothstep(0.6, 1.0, length(vWorldPos - uProbeCenter) / uProbeRadius);
    return mix(sky, textureLod(uProbeMap, dir, 0.0).rgb * uProbeIntensity, weight);
}

void main()
{
    bool curtain = vFall >= 0.0;
    if (!curtain && !gl_FrontFacing) discard;   // there is no view from below

    vec2 uv = vClip.xy / vClip.w * 0.5 + 0.5;
    float fragDepth = linearDepth(gl_FragCoord.z);
    vec3 toEye = uViewPos - vWorldPos;
    float viewDistance = length(toEye);
    vec3 V = toEye / viewDistance;
    vec2 p = vWorldPos.xz;
    float footprint = length(fwidth(p));
    float speed = length(vFlow);

    // Light
    vec3 sunDir = -uDirLight.direction;
    vec3 sun = uHasDirLight ? uDirLight.color * sunLight(vWorldPos) : vec3(0.0);
    vec3 sky = uIbl ? shLight(vec3(0.0, 1.0, 0.0), vec3(1.0, 0.6666667, 0.25)) * uIblDiffuse : uAmbient;
    vec3 ambient = giAmbient(sky, vWorldPos, vec3(0.0, 1.0, 0.0));
    vec3 white = (ambient * 1.1 + sun * max(sunDir.y, 0.0) * 0.75) * 0.9;

    // Normal: the simulated surface, and ripples: a breath of them on still water, more the faster it runs
    vec2 ripples = rippleLayer(p, 0.0) + rippleLayer(p, 0.5);
    float rough = (0.05 + 0.16 * smoothstep(0.1, 2.5, speed)) * uRippleStrength * exp(-viewDistance * 0.02);
    vec2 slope = vSlope * min(1.0, 1.5 / max(length(vSlope), 1e-4));
    vec3 N;
    float streaks = 0.0;
    if (curtain)
    {
        // It falls faster the further down: the streaks stretch
        float fallen = sqrt(vFall + 0.05) * 0.9 - uTime * 1.6;
        vec2 q = vec2(vAlong * 1.3, fallen * 0.55);
        streaks = texture(uRippleMap, q).a * 0.6 + texture(uRippleMap, q * vec2(3.1, 1.3) + 0.37).a * 0.4;
        vec3 face = normalize(cross(dFdx(vWorldPos), dFdy(vWorldPos)));
        if (dot(face, V) < 0.0) face = -face;
        N = normalize(face + vec3(ripples.x, 0.3, ripples.y) * 0.35);
    }
    else N = normalize(vec3(-slope.x - ripples.x * rough, 1.0, -slope.y - ripples.y * rough));

    // What is behind, bent by the surface: more where it is deeper, and never something in front of the water
    float below = max(linearDepth(texture(uSceneDepth, uv).r) - fragDepth, 0.0) * max(V.y, 0.0);
    vec2 lean = curtain ? vec2(ripples.x, streaks - 0.5) : N.xz;
    vec2 bent = uv + lean * uRefractionStrength * smoothstep(0.0, 0.6, below) / (1.0 + viewDistance * 0.06);
    if (linearDepth(texture(uSceneDepth, bent).r) < fragDepth) bent = uv;
    bent = clamp(bent, vec2(0.001), vec2(0.999));
    float thickness = clamp(linearDepth(texture(uSceneDepth, bent).r) - fragDepth, 0.0, 60.0);
    if (curtain) thickness = 0.5;   // a sheet, but full of bubbles
    vec3 behind = texture(uSceneColor, bent).rgb;

    vec3 body = mix(uShallowColor, uDeepColor, 1.0 - exp(-thickness * uDepthColorRate)) *
                (ambient + sun * max(sunDir.y, 0.0) * 0.35);
    vec3 through = exp(-uAbsorption * thickness);
    vec3 color = behind * through + body * (1.0 - through);

    // What it mirrors
    float NdotV = max(dot(N, V), 0.0);
    float fresnel = 0.02 + 0.98 * pow(1.0 - NdotV, 5.0);
    vec3 r = reflect(-V, N);
    r.y = abs(r.y);
    color = mix(color, skyIn(r), fresnel);
    float NdotH = max(dot(N, normalize(sunDir + V)), 0.0);
    color += sun * pow(NdotH, 1200.0) * 4.0 * smoothstep(0.0, 0.08, sunDir.y);

    // Foam: where it runs faster than its own waves, stands steep, or lands
    float cover;
    if (curtain)
    {
        float broken = smoothstep(0.1, 1.5, vFall);
        cover = smoothstep(0.62 - 0.35 * broken, 0.8 - 0.1 * broken, streaks) * (0.55 + 0.4 * broken) + 0.15;
        cover = clamp(cover * mix(0.6, 1.0, smoothstep(0.01, 0.1, vDepth)), 0.0, 1.0);
    }
    else
    {
        float froude = speed / sqrt(9.81 * max(vDepth, 0.02));
        float density = smoothstep(0.7, 2.0, froude) * smoothstep(0.6, 3.0, speed) * 0.7 +
                        smoothstep(0.3, 1.0, length(vSlope)) * 0.9 * smoothstep(0.2, 1.0, speed);
        cover = foamCover(p, density * smoothstep(0.005, 0.05, vDepth) + vLanding * 1.1, footprint);
    }
    color = mix(color, white, clamp(cover * uFoamAmount, 0.0, 1.0) * 0.92);

    if (uFogDensity > 0.0)
        color = mix(color, uFogColor, 1.0 - exp(-viewDistance * uFogDensity * exp(-0.02 * max(vWorldPos.y, 0.0))));

    // Thin water fades into the ground instead of ending in a line
    float edge = curtain ? smoothstep(0.003, 0.03, vDepth) * (0.35 + 0.65 * clamp(cover + streaks * 0.5, 0.0, 1.0))
                         : smoothstep(0.0, 0.03, below) * smoothstep(0.002, 0.012, vDepth + smoothstep(0.01, 0.05, below));
    color = mix(texture(uSceneColor, uv).rgb, color, edge);

    FragColor = vec4(color, curtain ? 1.0 : 1.0 - fresnel * edge * (1.0 - cover));   // what screen-space reflections may add
}
