in vec3 vDirection;
out vec4 FragColor;

// cubemap / gradient sky
uniform bool uHasCubemap;
uniform samplerCube uCubemap;
uniform vec3 uTop;
uniform vec3 uHorizon;
uniform vec3 uBottom;

// physically based sky (lengths in kilometres)
uniform float uFogDensity;   // per metre
uniform float uStorm;          // 0..1: the whole sky turns into a dark overcast, sunset glow and sun included
uniform vec3 uFogColor;
uniform bool uAtmosphere;
uniform vec3 uSunDir;            // unit vector towards the sun
uniform float uSunIntensity;
uniform float uSunDiscBrightness;
uniform float uSunRadius;        // angular radius, radians
uniform float uCameraHeight;
uniform float uPlanetRadius;
uniform float uAtmosphereRadius;
uniform vec3 uBetaR;
uniform float uBetaM;
uniform float uHr;
uniform float uHm;
uniform float uMieG;
uniform vec3 uGroundAlbedo;
uniform bool uStars;

// volumetric clouds (world units: metres): the field and the ray march are in cloud_field.glsl and cloud_march.glsl
uniform bool uClouds;
uniform vec3 uCameraPos;
uniform bool uCloudBuffered;       // the main view: the clouds were marched by the half-resolution cloud pass
uniform sampler2D uCloudBuffer;    // its result: scattered light (rgb) and transmittance (a), per screen pixel
uniform vec2 uCloudBufferScreen;   // size in pixels of the target the sky is drawn into
uniform float uCloudFrameNoise;    // 0..1, changes every frame (jitter of the inline march, smoothed by TAA)

const int VIEW_STEPS = 16;
const int LIGHT_STEPS = 8;
const float PI = 3.14159265;

bool raySphere(vec3 origin, vec3 dir, float radius, out float t0, out float t1)
{
    float b = dot(origin, dir);
    float c = dot(origin, origin) - radius * radius;
    float disc = b * b - c;
    if (disc < 0.0) { t0 = 0.0; t1 = 0.0; return false; }
    float s = sqrt(disc);
    t0 = -b - s;
    t1 = -b + s;
    return true;
}

float hash31(vec3 p)
{
    p = fract(p * 0.1031);
    p += dot(p, p.zyx + 31.32);
    return fract((p.x + p.y) * p.z);
}

vec3 starField(vec3 dir)
{
    vec3 scaled = dir * 500.0;
    vec3 cell = floor(scaled);
    float h = hash31(cell);
    float d = length(fract(scaled) - 0.5);
    float star = smoothstep(0.9985, 1.0, h) * smoothstep(0.5, 0.15, d);
    float temperature = hash31(cell + 17.0);
    vec3 tint = mix(vec3(1.0, 0.8, 0.65), vec3(0.7, 0.8, 1.0), temperature);
    return tint * star * (0.4 + 0.6 * hash31(cell + 5.0));
}

// ---- volumetric clouds ----------------------------------------------------------------------------
// A layer of 3D-noise density that follows the earth's curvature, ray-marched with Beer-Lambert absorption,
// multiple-scattering octaves, a dual-lobe phase function (silver lining), self-shadowing and sky/ground ambient.

#include "cloud_field.glsl"
#include "cloud_march.glsl"

float interleavedGradientNoise(vec2 p)
{
    return fract(52.9829189 * fract(dot(p, vec2(0.06711056, 0.00583715))));
}

vec3 airColor(vec3 dir, bool withSun);

// Distant clouds are partly see-through (they fade with the haze), so the pale and brown strip of the horizon would
// show as a band straight across them. From inside or above the layer, the strip behind a cloud is replaced by a plain
// gradient between the sky just above and just below it. Outside the strip the sky behind is left as it is: anything
// else there would ring every cloud edge seen against the ground.
const float STRIP_TOP = 0.07;      // about 4 degrees above the horizon
const float STRIP_BOTTOM = 0.08;   // below it, past the fade into the ground (HORIZON_BLEND)

vec3 behindClouds(vec3 skyColor, vec3 dir, float coverage)
{
    float amount = smoothstep(uCloudMin - 200.0, uCloudMin, uCameraPos.y) * smoothstep(0.0, 0.5, coverage);
    float r = uPlanetRadius / (uPlanetRadius + uCameraHeight);
    float horizon = -sqrt(max(1.0 - r * r, 0.0));
    float t = (dir.y - horizon + STRIP_BOTTOM) / (STRIP_TOP + STRIP_BOTTOM);   // 0..1 across the strip
    if (amount <= 0.0 || t <= 0.0 || t >= 1.0) return skyColor;
    vec2 flatDir = normalize(dir.xz);
    float low = horizon - STRIP_BOTTOM, high = horizon + STRIP_TOP;
    vec2 below = flatDir * sqrt(1.0 - low * low), above = flatDir * sqrt(1.0 - high * high);
    vec3 plain = mix(airColor(vec3(below.x, low, below.y), false), airColor(vec3(above.x, high, above.y), false), t);
    return mix(skyColor, plain, amount);
}

// The clouds along dir: scattered light (rgb) and what still shows through them (a)
vec4 cloudsAlong(vec3 dir)
{
    if (uCloudBuffered) return texture(uCloudBuffer, gl_FragCoord.xy / uCloudBufferScreen);
    return marchClouds(dir, fract(interleavedGradientNoise(gl_FragCoord.xy) + uCloudFrameNoise), 1.0);
}

// Returns the sky colour seen through the clouds along dir (skyColor = the clear sky in that direction).
vec3 applyClouds(vec3 skyColor, vec3 dir)
{
    if (!uClouds) return skyColor;
    vec4 clouds = cloudsAlong(dir);
    return compositeClouds(behindClouds(skyColor, dir, 1.0 - clouds.a), dir, clouds);
}

// Single-scattering atmosphere (Rayleigh + Mie), after Nishita et al. 1993.
// The air alone (no clouds) along dir; withSun: draw the sun's disc too
vec3 airColor(vec3 dir, bool withSun)
{
    vec3 origin = vec3(0.0, uPlanetRadius + uCameraHeight, 0.0);

    float t0, t1;
    if (!raySphere(origin, dir, uAtmosphereRadius, t0, t1)) return vec3(0.0);
    t0 = max(t0, 0.0);

    float p0, p1;
    bool hitsPlanet = raySphere(origin, dir, uPlanetRadius, p0, p1) && p0 > 0.0;
    float tMax = hitsPlanet ? p0 : t1;

    float mu = dot(dir, uSunDir);
    float g = uMieG;
    float phaseR = 3.0 / (16.0 * PI) * (1.0 + mu * mu);
    float phaseM = 3.0 / (8.0 * PI) * ((1.0 - g * g) * (1.0 + mu * mu))
                 / ((2.0 + g * g) * pow(1.0 + g * g - 2.0 * g * mu, 1.5));

    float ds = (tMax - t0) / float(VIEW_STEPS);
    float odR = 0.0, odM = 0.0;
    vec3 sumR = vec3(0.0), sumM = vec3(0.0);

    for (int i = 0; i < VIEW_STEPS; ++i)
    {
        vec3 pos = origin + dir * (t0 + ds * (float(i) + 0.5));
        float h = length(pos) - uPlanetRadius;
        float hr = exp(-h / uHr) * ds;
        float hm = exp(-h / uHm) * ds;
        odR += hr;
        odM += hm;

        float s0, s1;
        if (raySphere(pos, uSunDir, uPlanetRadius, s0, s1) && s0 > 0.0) continue; // planet shadow
        float l0, l1;
        raySphere(pos, uSunDir, uAtmosphereRadius, l0, l1);

        float lds = l1 / float(LIGHT_STEPS);
        float lodR = 0.0, lodM = 0.0;
        for (int j = 0; j < LIGHT_STEPS; ++j)
        {
            float lh = length(pos + uSunDir * (lds * (float(j) + 0.5))) - uPlanetRadius;
            lodR += exp(-lh / uHr) * lds;
            lodM += exp(-lh / uHm) * lds;
        }

        vec3 tau = uBetaR * (odR + lodR) + vec3(uBetaM * 1.1) * (odM + lodM);
        vec3 attenuation = exp(-tau);
        sumR += attenuation * hr;
        sumM += attenuation * hm;
    }

    vec3 color = (sumR * uBetaR * phaseR + sumM * uBetaM * phaseM) * uSunIntensity;
    vec3 transmittance = exp(-(uBetaR * odR + vec3(uBetaM * 1.1) * odM));

    if (hitsPlanet)
    {
        // Rough ground: albedo lit by the sun and sky, dimmed by the air in between.
        float daylight = smoothstep(-0.1, 0.3, uSunDir.y);
        color += uGroundAlbedo * transmittance * uSunIntensity * 0.07 * daylight;
    }
    else
    {
        float night = 1.0 - smoothstep(-0.15, 0.02, uSunDir.y);
        if (uStars && night > 0.0)
            color += starField(dir) * night * 6.0 * transmittance;

        // Sun disc, reddened and dimmed by the atmosphere along the view ray.
        float disc = smoothstep(cos(uSunRadius * 1.15), cos(uSunRadius * 0.85), mu);
        if (withSun) color += disc * uSunDiscBrightness * transmittance;
    }
    return color;
}

// Around the horizon the air alone has a dark strip, and just under it the open sky turns into the planet's
// ground. Both show as a hard line, straight through the distant clouds that fade into whatever is behind them. So the
// strip takes the colour from just above it, and the ground fades in gradually below.
// The horizon is at eye level on the ground, but lower the higher the camera is (1.4 degrees down at 2 km).
const float HORIZON_LEVEL = 0.006;   // about a third of a degree above the horizon
const float HORIZON_BLEND = 0.05;    // about 3 degrees below it

vec3 atmosphere(vec3 dir)
{
    float r = uPlanetRadius / (uPlanetRadius + uCameraHeight);
    float horizon = -sqrt(max(1.0 - r * r, 0.0));   // dir.y where the view ray just touches the planet
    float level = horizon + HORIZON_LEVEL;
    vec3 color;
    if (dir.y >= level || dir.y <= horizon - HORIZON_BLEND)
        color = airColor(dir, true);
    else
    {
        vec2 side = normalize(dir.xz) * sqrt(1.0 - level * level);
        color = airColor(vec3(side.x, level, side.y), false);
        if (dir.y < horizon)
            color = mix(color, airColor(dir, false), smoothstep(0.0, HORIZON_BLEND, horizon - dir.y));
        else if (dot(dir, uSunDir) > cos(uSunRadius * 1.2))   // keep the setting sun's disc
            color += airColor(dir, true) - airColor(dir, false);
    }
    // From above or inside the cloud layer the clouds also lie below the horizon (from below the span is empty there)
    return applyClouds(color, dir);
}

// Storm: an overcast sky has no sun, no sunset glow; it is a dim grey that is lighter near the horizon
vec3 applyStorm(vec3 color, vec3 dir)
{
    if (uStorm <= 0.0) return color;
    float amount = smoothstep(0.0, 0.6, uStorm);
    vec3 overcast = uFogColor * mix(1.3, 0.7, sqrt(clamp(abs(dir.y), 0.0, 1.0)));
    return mix(color, overcast, amount);
}

// Distance fog swallows the horizon first and climbs the sky as it thickens
vec3 applyFog(vec3 color, vec3 dir)
{
    if (uFogDensity <= 0.0) return color;
    float amount = 1.0 - exp(-uFogDensity * 3500.0);
    float blend = amount * exp(-abs(dir.y) * mix(10.0, 2.0, amount));
    return mix(color, uFogColor, clamp(blend, 0.0, 1.0));
}

// A sea that reaches the horizon (Water.ReachHorizon): below the horizon the sky is drawn as distant sea.
uniform bool uOcean;
uniform vec3 uOceanColor;    // linear: the deep colour, lit
uniform float uOceanF0;      // reflectivity looking straight down

// The sky itself in one direction: atmosphere (with clouds and sun), cubemap or plain gradient.
vec3 baseSky(vec3 dir)
{
    if (uAtmosphere) return atmosphere(dir);
    if (uHasCubemap) return texture(uCubemap, dir).rgb;
    float t = dir.y;
    vec3 gradient = t > 0.0 ? mix(uHorizon, uTop, pow(t, 0.6)) : mix(uHorizon, uBottom, pow(-t, 0.5));
    // The sun's disc (when the sun shows one), as the physical sky would draw it without the air's reddening
    float disc = smoothstep(cos(uSunRadius * 1.15), cos(uSunRadius * 0.85), dot(dir, uSunDir));
    return gradient + disc * uSunDiscBrightness * 0.5;
}

// Sky shaders put their function here
//@USER_SKY_DECLARATIONS@

void main()
{
    vec3 dir = normalize(vDirection);

    if (uAtmosphere && uStorm >= 0.6)   // fully overcast: skip the atmosphere and the clouds, the sky is a flat grey
    {
        FragColor = vec4(applyFog(applyStorm(vec3(0.0), dir), dir), 1.0);
        return;
    }

    vec3 color;
    if (uOcean && dir.y < 0.0)
    {
        // Distant sea: its own deep colour, turning into a mirror of the sky towards the horizon (Fresnel).
        float cosView = clamp(-dir.y, 0.0, 1.0);
        float fresnel = uOceanF0 + (1.0 - uOceanF0) * pow(1.0 - cosView, 5.0);
        color = mix(uOceanColor, baseSky(vec3(dir.x, -dir.y, dir.z)), fresnel);
        // Seen from inside or above the layer, the clouds lie between the camera and the sea
        if (uClouds && uCameraPos.y > uCloudMin) color = compositeClouds(color, dir, cloudsAlong(dir));
    }
    else
    {
        color = baseSky(dir);
    }

    // Sky shaders (.shader files with a 'sky' block) change or replace the sky here; storm and fog still cover it.
    //@USER_SKY_CALL@

    if (uAtmosphere) color = applyStorm(color, dir);
    FragColor = vec4(applyFog(color, dir), 1.0);
}
