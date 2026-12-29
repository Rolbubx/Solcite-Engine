// ---- the cloud field (CloudLayer), shared by sky.frag, clouds.frag, lit.frag, fx_volfog.frag, fx_sun_mask.frag and
// fx_sun_shafts.frag, so the clouds, their shadows and the light shafts all come from the same shapes.
// Set by CloudLayer.SetFieldUniforms (and SetUniforms for the sky). World units are metres.

uniform sampler3D uCloudShape;     // R: Perlin-Worley base shape, G/B/A: Worley at 4/8/16 cells
uniform sampler2D uCloudWeather;   // R: coverage, G: cloud type, B: finer coverage (all periodic)
uniform float uCloudStorm;         // 0..1: a uniform storm sheet fills the gaps
uniform float uCloudMin;           // cloud base above the ground
uniform float uCloudMax;           // cloud tops
uniform float uCloudStretch;       // 1 or more: how much taller than usual the clouds are
uniform float uCloudCoverage;
uniform float uCloudDensity;
uniform float uCloudShapeScale;    // 1 / metres per noise tile
uniform vec3 uCloudOffset;         // wind drift
uniform float uCloudTime;          // seconds
uniform float uCloudEvolution;     // how fast the weather and the shapes change by themselves
uniform float uCloudWeatherScale;  // 1 / metres of the weather pattern
uniform float uCloudVariation;     // 0..1: how much cover, type and height change from place to place
uniform float uCloudType;          // 0 = flat stratus, 0.5 = stratocumulus, 1 = towering cumulus

const float CLOUD_SIGMA = 0.006;   // extinction per metre at density 1

float cloudRemap(float v, float a, float b, float c, float d)
{
    return c + (v - a) / (b - a) * (d - c);
}

// The weather here: x = how much cloud (0..1), y = which kind (0 stratus .. 1 cumulus).
// Two drifting copies of the coverage: it never repeats and slowly changes.
vec2 cloudWeather(vec2 xz)
{
    vec2 uv = xz * uCloudWeatherScale;
    float t = uCloudTime * uCloudEvolution * 0.0004;
    vec4 a = texture(uCloudWeather, uv + vec2(t, t * 0.6));
    float b = texture(uCloudWeather, uv * 1.73 + vec2(-t * 0.8, t * 1.1) + 0.37).b;
    float cover = clamp(a.r * 0.7 + b * 0.3, 0.0, 1.0);
    return vec2(cover, a.g);
}

// The cloud shapes billow and change: the 3D noise is read at a slowly moving height.
vec3 cloudEvolve() { return vec3(0.0, uCloudTime * uCloudEvolution * 0.0015, 0.0); }

// How much cloud a type allows at a height (h = 0 at the base, 1 at the top of the layer):
// stratus is a thin low sheet, stratocumulus a middle layer, cumulus fills the whole height with rounded tops.
float cloudProfile(float h, float type)
{
    float base = h * max(uCloudStretch, 1.0);   // the soft base keeps its depth in metres in a taller layer
    float stratus = smoothstep(0.0, 0.05, base) * (1.0 - smoothstep(0.1, 0.22, h));
    float strato = smoothstep(0.0, 0.08, base) * (1.0 - smoothstep(0.25, 0.5, h));
    float cumulus = smoothstep(0.0, 0.1, base) * (1.0 - smoothstep(0.55, 1.0, h));
    return mix(mix(stratus, strato, clamp(type * 2.0, 0.0, 1.0)), cumulus, clamp(type * 2.0 - 1.0, 0.0, 1.0));
}

// 0..1 within the layer for a height above the ground (y may include the earth's curvature)
float cloudHeightFrac(float y) { return (y - uCloudMin) / (uCloudMax - uCloudMin); }

// Coarse cloud density (no erosion detail), 0..1 before uCloudDensity. p = world position (its x and z place the
// sample), y = its height above the ground (p.y, or p.y raised by the earth's curvature), lod = mip of the shape noise.
float cloudCoarse(vec3 p, float y, float lod)
{
    float h = cloudHeightFrac(y);
    if (h <= 0.0 || h >= 1.0) return 0.0;

    vec2 weather = cloudWeather(p.xz + uCloudOffset.xz);
    float coverage = clamp(uCloudCoverage + (weather.x - 0.5) * 1.4 * uCloudVariation, 0.0, 1.0);
    // Random type where the weather varies, and taller clouds where there is more of them
    float type = clamp(mix(uCloudType, weather.y, uCloudVariation * 0.8) + (weather.x - 0.5) * 0.6 * uCloudVariation, 0.0, 1.0);
    float profile = cloudProfile(h, type);
    float overcast = uCloudStorm * smoothstep(0.0, 0.1, h) * (1.0 - smoothstep(0.5, 0.9, h)) * 0.75;   // storm: an unbroken sheet
    if (coverage <= 0.001 || profile <= 0.0) return overcast;

    // The base shape already has its billows (Perlin-Worley, stretched to 0..1 on the CPU)
    vec3 stretched = vec3(p.x, p.y / max(uCloudStretch, 1.0), p.z);
    float shape = textureLod(uCloudShape, (stretched + uCloudOffset) * uCloudShapeScale + cloudEvolve(), lod).r;

    float density = cloudRemap(shape * profile, 1.0 - coverage, 1.0, 0.0, 1.0);
    return clamp(max(density, overcast), 0.0, 1.0);
}
