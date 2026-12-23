// ---- ray-marching the cloud layer (CloudLayer), shared by sky.frag (mirrors, probes, and when the cloud pass is off)
// and clouds.frag (the half-resolution, temporally accumulated cloud pass of the main view).
// Needs cloud_field.glsl, and from the including shader: PI, uSunDir (towards the sun) and uCameraPos.

uniform sampler3D uCloudDetail;
uniform float uCloudDetailTiling;
uniform float uCloudDetailStrength;
uniform int uCloudSteps;           // samples along a view ray looking straight up
uniform int uCloudMaxSteps;        // the most along a long, grazing ray
uniform int uCloudLightSteps;
uniform vec3 uCloudSunColor;
uniform vec3 uCloudAmbient;        // sky light from above
uniform vec3 uCloudGroundLight;    // light bounced up from the ground, on the cloud bases
uniform float uCloudAnisotropy;
uniform float uCloudMaxDistance;
uniform float uCloudHaze;
uniform float uCloudShapeTexels;   // size of the shape noise texture (for the mip level of a step)

const float CLOUD_EARTH_RADIUS = 6360000.0;

// Extinction seen in the sky, denser than the soft shadows the clouds cast on the ground (CLOUD_SIGMA): real clouds
// turn opaque within tens of metres, which gives them crisp edges instead of a haze that fades over hundreds.
const float CLOUD_VIEW_SIGMA = CLOUD_SIGMA * 3.0;

// The earth curves away below the clouds: a point d metres away horizontally sits d^2 / 2R higher above the ground,
// so the layer bends down to the horizon instead of being a flat ceiling.
float cloudCurve(float horizontalSq) { return horizontalSq / (2.0 * CLOUD_EARTH_RADIUS); }

// Smallest positive distance along dir (from the camera) at which the ray is `level` metres above the curved ground,
// or -1 if it never is. Solves  camY + dir.y t + k t^2 = level  with k = (dir.x^2 + dir.z^2) / 2R, in a form that is
// stable for k -> 0. Works for rays going up or down, from below, inside or above the layer.
float cloudRayLevelHit(vec3 dir, float camY, float level)
{
    float k = cloudCurve(dot(dir.xz, dir.xz));
    float c = camY - level;
    float b = dir.y;
    if (k < 1e-13)
    {
        if (abs(b) < 1e-9) return -1.0;
        float t = -c / b;
        return t > 0.0 ? t : -1.0;
    }
    float disc = b * b - 4.0 * k * c;
    if (disc < 0.0) return -1.0;
    float q = -0.5 * (b + (b >= 0.0 ? 1.0 : -1.0) * sqrt(disc));
    float r1 = q / k;
    float r2 = q != 0.0 ? c / q : -1.0;
    float lo = min(r1, r2), hi = max(r1, r2);
    if (lo > 0.0) return lo;
    return hi > 0.0 ? hi : -1.0;
}

// The near and far ends of the view ray inside the layer (false if it misses it). The camera can be below the layer
// (the ray goes up into it), inside it (the span starts at 0) or above it (the ray goes down onto the cloud tops).
bool cloudRaySpan(vec3 dir, out float t0, out float t1)
{
    float y = uCameraPos.y;
    float hitMin = cloudRayLevelHit(dir, y, uCloudMin);
    float hitMax = cloudRayLevelHit(dir, y, uCloudMax);
    if (y < uCloudMin)
    {
        t0 = hitMin;
        t1 = hitMax;
        if (t0 < 0.0 || t1 < 0.0) return false;
    }
    else if (y <= uCloudMax)
    {
        t0 = 0.0;
        t1 = (hitMin > 0.0 && hitMax > 0.0) ? min(hitMin, hitMax) : max(hitMin, hitMax);
        if (t1 < 0.0) t1 = uCloudMaxDistance;
    }
    else
    {
        t0 = hitMax;
        t1 = hitMin;
        if (t0 < 0.0) return false;
        if (t1 < 0.0) t1 = uCloudMaxDistance;   // it grazes the top and flies on
    }
    t1 = min(t1, uCloudMaxDistance);
    return t1 > t0;
}

float cloudHG(float cosTheta, float g)
{
    float g2 = g * g;
    return (1.0 - g2) / (4.0 * PI * pow(1.0 + g2 - 2.0 * g * cosTheta, 1.5));
}

// Forward lobe for the silver lining, a weaker backward one so the side away from the sun is not flat.
// scale < 1 softens both lobes (the higher multiple-scattering octaves).
float cloudPhase(float cosTheta, float scale)
{
    return 0.6 * cloudHG(cosTheta, uCloudAnisotropy * scale) + 0.4 * cloudHG(cosTheta, -0.25 * scale);
}

// Full density (coarse shape eroded by the detail noise) times uCloudDensity
float cloudDensityFull(vec3 p, float y, float lod)
{
    float d = cloudCoarse(p, y, lod);
    if (d <= 0.0) return 0.0;
    float h = cloudHeightFrac(y);
    vec3 q = (p + uCloudOffset) * uCloudShapeScale;
    vec3 dn = textureLod(uCloudDetail, (q + cloudEvolve() * 3.0) * uCloudDetailTiling, max(lod - 1.0, 0.0)).rgb;
    float detailFbm = dn.r * 0.625 + dn.g * 0.25 + dn.b * 0.125;
    // Wispy at the bottom, billowy towards the top; thick cores barely notice the erosion
    float erosion = mix(1.0 - detailFbm, detailFbm, clamp(h * 3.0, 0.0, 1.0)) * uCloudDetailStrength;
    d = clamp(cloudRemap(d, erosion, 1.0, 0.0, 1.0), 0.0, 1.0);
    return min(d * 1.6, 1.0) * uCloudDensity;   // a steeper ramp: the inside fills quickly once past the eroded edge
}

// Optical depth from p towards the sun: steps growing away from p, then one long step that catches distant towers
float cloudLightDepth(vec3 p, float y)
{
    float od = 0.0;
    float len = 80.0, travelled = 0.0;
    for (int i = 0; i < uCloudLightSteps; ++i)
    {
        float s = travelled + len * 0.5;
        od += cloudCoarse(p + uSunDir * s, y + uSunDir.y * s, 1.0 + float(i) * 0.6) * len;
        travelled += len;
        len *= 1.9;
    }
    float far = travelled + 1500.0;
    od += cloudCoarse(p + uSunDir * far, y + uSunDir.y * far, 4.0) * 1200.0;
    return od * uCloudDensity * CLOUD_SIGMA;   // light inside a cloud also scatters forwards: it gets deeper than the eye sees
}

// Marches the clouds along dir. Returns the light they scatter towards the camera (rgb) and how much of the sky
// behind still shows through (a). jitter (0..1) offsets the first sample, hiding the banding of the steps.
vec4 marchClouds(vec3 dir, float jitter, float quality)
{
    float t0, t1;
    if (!cloudRaySpan(dir, t0, t1)) return vec4(0.0, 0.0, 0.0, 1.0);

    // A grazing ray crosses many kilometres of cloud: it gets more samples (up to uCloudMaxSteps)
    float thickness = uCloudMax - uCloudMin;
    float lengthRatio = (t1 - t0) / thickness;
    int steps = int(clamp(float(uCloudSteps) * sqrt(max(lengthRatio, 1.0)), float(uCloudSteps), float(uCloudMaxSteps)) * quality);
    steps = max(steps, 4);
    float ds = (t1 - t0) / float(steps);
    float lod = clamp(log2(max(ds * uCloudShapeScale * uCloudShapeTexels * 0.5, 1.0)), 0.0, 5.0);

    float cosTheta = dot(dir, uSunDir);
    // Multiple scattering (after Wrenninge / Hillaire): octaves with less extinction and a softer phase each,
    // so light leaks deep into the cloud and thick clouds are not black inside
    float phase0 = cloudPhase(cosTheta, 1.0);
    float phase1 = cloudPhase(cosTheta, 0.5);
    float phase2 = cloudPhase(cosTheta, 0.25);
    float phaseScale = 4.0 * PI * 0.5;   // isotropic scattering would give 1.0 (scaled to keep clouds from glowing)
    // The darkened "powder" edges show when the sun is behind the viewer, not on the silver lining
    float powderAmount = 0.5 * (1.0 - smoothstep(-0.2, 0.7, cosTheta));

    vec3 scattered = vec3(0.0);
    float transmittance = 1.0;
    float seenDistance = 0.0, seenWeight = 0.0;   // how far away what we see of the clouds is
    float t = t0 + ds * jitter;
    float k = cloudCurve(dot(dir.xz, dir.xz));

    for (int i = 0; i < steps; ++i)
    {
        vec3 p = uCameraPos + dir * t;
        float y = p.y + k * t * t;
        float d = cloudDensityFull(p, y, lod);
        if (d > 0.002)
        {
            float lightOd = cloudLightDepth(p, y);
            float sun = exp(-lightOd) * phase0
                      + 0.5 * exp(-lightOd * 0.4) * phase1
                      + 0.3 * exp(-lightOd * 0.15) * phase2;
            float powder = 1.0 - exp(-d * 3.0);
            sun *= phaseScale * mix(1.0, powder * 2.0, powderAmount);

            // Sky light from above brightens the tops; ground light the bases; both dim deep inside a cloud
            float h = clamp(cloudHeightFrac(y), 0.0, 1.0);
            float ambientOcclusion = mix(1.0, exp(-d * 1.2), 0.5);
            // Light bounced between clouds whitens the blue sky light a little
            vec3 skyLight = mix(uCloudAmbient, vec3(dot(uCloudAmbient, vec3(0.2126, 0.7152, 0.0722))), 0.35);
            vec3 ambient = (skyLight * mix(0.5, 1.0, sqrt(h)) + uCloudGroundLight * (1.0 - h)) * ambientOcclusion;

            vec3 light = uCloudSunColor * sun + ambient;
            float stepTransmittance = exp(-d * CLOUD_VIEW_SIGMA * ds);
            float seen = transmittance * (1.0 - stepTransmittance);
            scattered += light * seen;
            seenDistance += t * seen;
            seenWeight += seen;
            transmittance *= stepTransmittance;
            if (transmittance < 0.01) break;
        }
        t += ds;
    }
    // Distant clouds fade into the sky behind them, by the distance of the clouds themselves: the span of a ray from
    // inside the layer runs for tens of kilometres even when the cloud it shows is right there
    float haze = seenWeight > 0.0 ? 1.0 - exp(-seenDistance / seenWeight * uCloudHaze) : 0.0;
    return vec4(scattered * (1.0 - haze), 1.0 - (1.0 - transmittance) * (1.0 - haze));
}

// Lays marched clouds (rgb scattered, a transmittance) over the clear sky seen in direction dir.
// (The distance haze is already in them: see marchClouds.)
vec3 compositeClouds(vec3 skyColor, vec3 dir, vec4 clouds)
{
    float t0, t1;
    if (!cloudRaySpan(dir, t0, t1)) return skyColor;
    // From the ground nothing shows below the horizon; from inside or above the layer the clouds lie below it
    float horizon = uCameraPos.y > uCloudMin ? 1.0 : smoothstep(-0.005, 0.02, dir.y);
    float coverage = (1.0 - clouds.a) * horizon;
    return skyColor * (1.0 - coverage) + clouds.rgb * horizon;
}
