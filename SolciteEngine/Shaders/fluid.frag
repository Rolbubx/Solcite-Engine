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
in float vLip;
in float vSide;
in float vLift;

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
uniform float uCaustics;
uniform float uSparkle;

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
// only and starts again, twice, half a turn apart: one fades out while the other is in its best years. Not everywhere at
// the same time (shift), or all of the water would seem to breathe.
const float TURN = 0.8;   // seconds

vec2 carried(vec2 p, float turn, float shift, out float weight)
{
    float age = fract(uTime / TURN + turn + shift);
    weight = 1.0 - abs(age * 2.0 - 1.0);
    return p - vFlow * (age - 0.5) * TURN + turn * 7.3;
}

const mat2 TURN_A = mat2(0.799, 0.602, -0.602, 0.799);     // 37 degrees
const mat2 TURN_B = mat2(0.485, -0.875, 0.875, 0.485);     // -61 degrees

// Three sizes of ripples, turned so that their tiling never lines up. fine = strength of the smallest
vec2 rippleLayer(vec2 p, float turn, float shift, float fine)
{
    float weight;
    vec2 q = carried(p, turn, shift, weight);
    vec2 idle = vec2(0.03, 0.021) * uTime;
    vec2 a = texture(uRippleMap, q * 0.31 + idle).rg * 2.0 - 1.0;
    vec2 b = texture(uRippleMap, TURN_A * q * 0.83 - idle * 1.7).rg * 2.0 - 1.0;
    vec2 c = texture(uRippleMap, TURN_B * q * 2.1 + idle * 2.6).rg * 2.0 - 1.0;
    return (a + b * TURN_A * 0.7 + c * TURN_B * 0.5 * fine) * weight;   // v * M turns back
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

// x = cover, y = how thick it is there (its light and shade)
vec2 foamLayer(vec2 p, float turn, float shift, float density, float footprint)
{
    float weight;
    vec2 q = carried(p, turn, shift, weight);
    q += (textureLod(uRippleMap, q * 0.27, 4.5).rg - 0.5) * 0.7;
    // Milky patches; the fine part is smeared out along the current, the more the faster it runs
    float speed = length(vFlow);
    vec2 along = vFlow / max(speed, 0.05) * min(speed * 0.05, 0.13);
    float smear = 0.0;
    for (int i = 0; i < 4; ++i) smear += textureLod(uRippleMap, (q + along * (float(i) - 1.5)) * 1.15, 1.5).a;
    smear = 0.5 + (smear * 0.25 - 0.5) * (1.0 + 0.6 * smoothstep(0.5, 2.0, speed));
    float patches = textureLod(uRippleMap, q * 0.31 + 0.17, 3.0).a * 0.5 + smear * 0.5;
    float edge = 0.78 - 0.55 * density;
    float milk = smoothstep(edge, edge + 0.28, patches);
    // Slow foam shows its bubbles, as thinner spots
    float calm = (1.0 - smoothstep(0.6, 1.8, speed)) * (1.0 - smoothstep(0.006, 0.02, footprint));
    if (calm > 0.0 && milk > 0.0)
    {
        float wall = density * 0.45, aa = max(footprint * 9.0, 0.16);
        milk *= mix(1.0, mix(0.5, 1.0, 1.0 - smoothstep(wall - aa, wall + aa, bubbleWalls(q * 9.0))), calm);
    }
    return vec2(milk, smear) * weight;
}

vec2 foamCover(vec2 p, float shift, float density, float footprint)
{
    if (density < 0.01) return vec2(0.0, 0.5);
    density = min(density, 1.3);
    float far = smoothstep(0.03, 0.12, footprint), haze = clamp(density * 0.55, 0.0, 1.0);
    if (far >= 1.0) return vec2(haze, 0.5);
    vec2 foam = foamLayer(p, 0.0, shift, density, footprint) + foamLayer(p, 0.5, shift, density, footprint);
    return mix(vec2(max(foam.x, haze * 0.25), foam.y), vec2(haze, 0.5), far);
}

// The net of light that ripples throw on the bed, as lit.frag has it under a Water: bright where cells meet
float causticLight(vec2 p, float depth, float footprint)
{
    float strength = smoothstep(0.02, 0.2, depth) * exp(-depth * 0.45) * (1.0 - smoothstep(0.04, 0.15, footprint));
    if (strength < 0.01) return 0.0;
    vec2 q = p / 0.55 + (textureLod(uRippleMap, p * 0.2 + uTime * 0.02, 3.0).rg - 0.5) * 0.8;
    vec2 drift = vec2(0.11, -0.07) * uTime;
    float a = exp(-bubbleWalls(q + drift) * 7.0), b = exp(-bubbleWalls(q * 1.37 - drift.yx + 3.7) * 7.0);
    return pow(a * 0.65 + b * 0.65, 2.0) * strength;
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
    float fragDepth = vClip.w;   // where the surface is: its depth in the buffer may be a little nearer (vLift)
    vec3 toEye = uViewPos - vWorldPos;
    float viewDistance = length(toEye);
    vec3 V = toEye / viewDistance;
    vec2 p = vWorldPos.xz;
    float footprint = length(fwidth(p));
    float speed = length(vFlow);
    float steep = length(vSlope);
    float gust = texture(uRippleMap, p * 0.023 + uTime * 0.004).a;   // slow, large patches
    float shift = gust * 1.5;

    // Normal: the simulated surface, and ripples: a breath of them on still water, more the faster it runs
    float nearDetail = exp(-viewDistance * 0.05);
    vec2 ripples = rippleLayer(p, 0.0, shift, nearDetail) + rippleLayer(p, 0.5, shift, nearDetail);
    float rough = (0.045 + 0.075 * smoothstep(0.3, 0.7, gust) + 0.17 * smoothstep(0.1, 2.5, speed)) * uRippleStrength
                * exp(-viewDistance * 0.012);
    vec2 slope = vSlope * min(1.0, 1.5 / max(steep, 1e-4));
    vec3 N;
    float streaks = 0.0, faces = 1.0;
    if (curtain)
    {
        // It falls faster the further down: the streaks stretch
        float fallen = sqrt(vFall + 0.05) * 0.9 - uTime * 1.6;
        vec2 q = vec2(vAlong * 1.3, fallen * 0.45);
        streaks = texture(uRippleMap, q).a * 0.55 + texture(uRippleMap, q * vec2(3.1, 1.2) + 0.37).a * 0.45;
        vec3 face = normalize(cross(dFdx(vWorldPos), dFdy(vWorldPos)));
        if (dot(face, V) < 0.0) face = -face;
        faces = dot(face, V);
        // Round at the top, where it comes over the ledge
        N = normalize(face + vec3(0.0, 0.2 + 1.2 * exp(-vFall * 9.0), 0.0) + vec3(ripples.x, 0.0, ripples.y) * 0.3);
    }
    else N = normalize(vec3(-slope.x - ripples.x * rough, 1.0, -slope.y - ripples.y * rough));

    // What is behind, bent by the surface: more where it is deeper, and never something in front of the water
    float gap = linearDepth(texture(uSceneDepth, uv).r) - fragDepth;   // below 0 where vLift pulls it through the ground
    float below = max(gap, 0.0) * max(V.y, 0.0);
    vec2 lean = curtain ? vec2(ripples.x, streaks - 0.5) : N.xz;
    vec2 bent = uv + lean * uRefractionStrength * smoothstep(0.0, 0.6, below) / (1.0 + viewDistance * 0.06);
    if (linearDepth(texture(uSceneDepth, bent).r) < fragDepth) bent = uv;
    bent = clamp(bent, vec2(0.001), vec2(0.999));
    float bed = linearDepth(texture(uSceneDepth, bent).r);
    float thickness = clamp(bed - fragDepth, 0.0, 60.0);
    vec3 behind = texture(uSceneColor, bent).rgb;

    // Light. The shadows that show in clear water are those on its bed, those on its surface only where it is murky or white
    vec3 sunDir = -uDirLight.direction;
    float sunUp = smoothstep(0.0, 0.08, sunDir.y);
    float lit = uHasDirLight ? sunLight(vWorldPos) : 0.0, litBed = lit;
    vec3 bedPos = uViewPos - toEye * (bed / fragDepth);
    if (uHasDirLight && !curtain && thickness > 0.02 && thickness < 4.0)
        litBed = mix(sunLight(bedPos), lit, smoothstep(1.0, 4.0, thickness));
    vec3 sunColor = uHasDirLight ? uDirLight.color : vec3(0.0), sun = sunColor * lit;
    vec3 sky = uIbl ? shLight(vec3(0.0, 1.0, 0.0), vec3(1.0, 0.6666667, 0.25)) * uIblDiffuse : uAmbient;
    vec3 ambient = giAmbient(sky, vWorldPos, vec3(0.0, 1.0, 0.0));

    if (curtain) thickness = 0.35;   // a sheet, but full of bubbles
    else
    {
        behind *= 1.0 - 0.13 * smoothstep(0.0, 0.03, below);   // wet ground is darker
        if (uCaustics > 0.0 && thickness < 8.0)
        {
            float net = causticLight(bedPos.xz, max(vWorldPos.y - bedPos.y, 0.0), footprint);
            behind *= 1.0 + net * litBed * sunUp * uCaustics * 1.1;
        }
    }
    vec3 body = mix(uShallowColor, uDeepColor, 1.0 - exp(-thickness * uDepthColorRate)) *
                (ambient + sunColor * litBed * max(sunDir.y, 0.0) * 0.35);
    vec3 through = exp(-uAbsorption * thickness);
    vec3 color = behind * through + body * (1.0 - through);

    // What it mirrors
    float NdotV = max(dot(N, V), 0.0);
    float fresnel = 0.02 + 0.98 * pow(1.0 - NdotV, 5.0);
    vec3 r = reflect(-V, N);
    r.y = abs(r.y);
    color = mix(color, skyIn(r), fresnel);

    // The sun on it, as in water.frag: a sheen, sparkles where a ripple faces it, and its light through steep waves
    float NdotH = max(dot(N, normalize(sunDir + V)), 0.0);
    float glint = pow(NdotH, 300.0) * 12.25 * 0.4 + pow(NdotH, 2400.0) * 95.8 * 0.12 * nearDetail * uSparkle;
    color += sun * glint * sunUp;
    float towardsSun = pow(clamp(dot(V, -normalize(sunDir + N * 0.6)), 0.0, 1.0), 4.0);
    color += uShallowColor * sun * towardsSun * smoothstep(0.05, 0.7, steep) * (1.0 - fresnel) * 0.6 * sunUp;

    // Foam: where it runs faster than its own waves, stands steep, or lands
    vec2 foam;
    float broken = smoothstep(0.05, 1.2, vFall);
    if (curtain)
    {
        float at = 0.56 - 0.26 * broken;
        foam.x = smoothstep(at, at + 0.22, streaks) * (0.5 + 0.45 * broken) + 0.1 + 0.12 * broken;
        foam.x = clamp(foam.x * mix(0.6, 1.0, smoothstep(0.01, 0.1, vDepth)), 0.0, 1.0);
        foam.y = streaks;
    }
    else
    {
        float froude = speed / sqrt(9.81 * max(vDepth, 0.02));
        float density = (smoothstep(0.7, 2.2, froude) * smoothstep(0.6, 3.0, speed) * 0.65 +
                         smoothstep(0.35, 1.2, steep) * 0.6 * smoothstep(0.3, 1.5, speed)) * (0.6 + 0.8 * gust);
        density = min(density, 0.62) * smoothstep(0.008, 0.06, vDepth) * (1.0 - 0.7 * vLip) + vLanding * 1.0;
        foam = foamCover(p, shift, density, footprint);
    }
    // Lit as something rough and white, with the thick parts lighter than the thin
    vec3 white = (ambient * 1.1 + sun * mix(max(sunDir.y, 0.0), max(dot(N, sunDir), 0.0), 0.5) * 0.75) * 0.9;
    white *= clamp(0.72 + (foam.y - 0.35) * 0.9, 0.6, 1.0);
    float cover = clamp(foam.x * uFoamAmount, 0.0, 1.0);
    color = mix(color, white, cover * 0.92);

    if (uFogDensity > 0.0)
        color = mix(color, uFogColor, 1.0 - exp(-viewDistance * uFogDensity * exp(-0.02 * max(vWorldPos.y, 0.0))));

    // Thin water fades into the ground instead of ending in a line, and a falling sheet frays at its sides
    float edge;
    if (curtain)
        edge = smoothstep(0.003, 0.03, vDepth) * (0.35 + 0.65 * clamp(cover + streaks * 0.5, 0.0, 1.0)) *
               smoothstep(0.0, 0.25, vSide - (1.0 - streaks) * 0.55 * broken) *
               smoothstep(0.02, 0.15, faces);   // seen from its side it would only be a line
    else
    {
        // By its depth too, which is 0 over dry ground: a film does not end in the triangles it is made of
        float film = mix(0.015, 0.05, smoothstep(0.0, 0.05, vLift));
        edge = (vLift > 0.001 ? smoothstep(-vLift, 0.03 - 0.6 * vLift, gap) : smoothstep(0.0, 0.03, below)) * smoothstep(0.002, film, vDepth);
    }
    color = mix(texture(uSceneColor, uv).rgb, color, edge);

    FragColor = vec4(color, curtain ? 1.0 : 1.0 - fresnel * edge * (1.0 - cover));   // what screen-space reflections may add
}
