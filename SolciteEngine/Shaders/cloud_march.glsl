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
uniform bool uCloudFine;           // CloudLayer.FineDetail: cauliflower edges, a gold rim against the sun, cooler shadows

const float CLOUD_EARTH_RADIUS = 6360000.0;

// Extinction seen in the sky, denser than the soft shadows the clouds cast on the ground (CLOUD_SIGMA): real clouds
// turn opaque within tens of metres, which gives them crisp edges instead of a haze that fades over hundreds.
const float CLOUD_VIEW_SIGMA = CLOUD_SIGMA * 3.0;

// The earth curves away below the clouds: a point d metres away horizontally sits d^2 / 2R higher above the ground,
// so the layer bends down to the horizon instead of being a flat ceiling.
float cloudCurve(float horizontalSq) { return horizontalSq / (2.0 * CLOUD_EARTH_RADIUS); }

// The two distances along dir (from the camera, negative = behind it) at which the ray is `level` metres above the
// curved ground; between them it is lower than that. False if it never comes down to it. Solves
// camY + dir.y t + k t^2 = level  with k = (dir.x^2 + dir.z^2) / 2R, in a form that is stable for a small k.
bool cloudRayBelow(vec3 dir, float camY, float level, out float t0, out float t1)
{
    t0 = t1 = 0.0;
    float k = max(cloudCurve(dot(dir.xz, dir.xz)), 1e-13);   // straight up or down the other crossing is just very far
    float c = camY - level;
    float disc = dir.y * dir.y - 4.0 * k * c;
    if (disc <= 0.0) return false;
    float q = -0.5 * (dir.y + (dir.y >= 0.0 ? 1.0 : -1.0) * sqrt(disc));
    float r1 = q / k, r2 = c / q;
    t0 = min(r1, r2);
    t1 = max(r1, r2);
    return true;
}

// The parts of the view ray inside the layer: from span.x to span.y, and again from span.z to span.w (either can be
// empty). A ray that dips below the cloud base comes back up into the layer further on, as the earth curves away.
// Without that second part the clouds would end at a hard line just below the horizon, where the rays start to dip.
// farFade (0..1) thins the clouds of the second part, see below. False if the ray misses the layer.
bool cloudRaySpan(vec3 dir, out vec4 span, out float farFade)
{
    float y = uCameraPos.y;
    span = vec4(0.0);
    farFade = 1.0;
    float in0, in1, gap0, gap1;
    if (!cloudRayBelow(dir, y, uCloudMax, in0, in1)) return false;
    in0 = max(in0, 0.0);
    in1 = min(in1, uCloudMaxDistance);
    if (in1 <= in0) return false;

    if (cloudRayBelow(dir, y, uCloudMin, gap0, gap1) && gap1 > in0)
    {
        gap0 = clamp(gap0, in0, in1);
        gap1 = clamp(gap1, in0, in1);
        span = vec4(in0, gap0, gap1, in1);
        // Seen from inside or above the layer, the ground comes in front of the second part: it fades out as the ray's
        // lowest point sinks from the cloud base to the ground
        if (y >= uCloudMin)
        {
            float lowest = y - dir.y * dir.y / (4.0 * max(cloudCurve(dot(dir.xz, dir.xz)), 1e-13));
            farFade = smoothstep(0.0, max(uCloudMin, 1.0), lowest);
            if (farFade <= 0.0) span.zw = vec2(gap0);
        }
    }
    else span = vec4(in0, in1, in1, in1);
    return (span.y - span.x) + (span.w - span.z) > 0.0;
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
    // A second, smaller set of billows bites into the edges only: the "cauliflower" outline. It fades out with the
    // length of the steps (lod), which could not resolve it far away.
    float fine = uCloudFine ? 1.0 - clamp((lod - 1.0) * 0.5, 0.0, 1.0) : 0.0;
    if (fine > 0.0 && d > 0.0 && d < 0.6)
    {
        vec3 fn = textureLod(uCloudDetail, (q + cloudEvolve() * 5.0) * uCloudDetailTiling * 3.7, lod).rgb;
        float bumps = fn.r * 0.625 + fn.g * 0.25 + fn.b * 0.125;
        float bite = (1.0 - bumps) * uCloudDetailStrength * 0.45 * fine * (1.0 - smoothstep(0.2, 0.6, d));
        d = clamp(cloudRemap(d, bite, 1.0, 0.0, 1.0), 0.0, 1.0);
    }
    return min(d * 1.6, 1.0) * uCloudDensity;   // a steeper ramp: the inside fills quickly once past the eroded edge
}

// Optical depth from p towards the sun: steps growing away from p, then one long step that catches distant towers
float cloudLightDepth(vec3 p, float y)
{
    float od = 0.0;
    // Fine detail: a shorter first step (and one more of them), so that each small billow shades its neighbour
    float len = uCloudFine ? 40.0 : 80.0, travelled = 0.0;
    int count = uCloudFine ? uCloudLightSteps + 1 : uCloudLightSteps;
    for (int i = 0; i < count; ++i)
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
    vec4 span;
    float farFade;
    if (!cloudRaySpan(dir, span, farFade)) return vec4(0.0, 0.0, 0.0, 1.0);
    float nearLength = span.y - span.x;
    float inside = nearLength + (span.w - span.z);   // metres of the ray in the layer, the gap below it left out

    // A grazing ray crosses many kilometres of cloud: it gets more samples (up to uCloudMaxSteps)
    float thickness = uCloudMax - uCloudMin;
    float lengthRatio = inside / thickness;
    int steps = int(clamp(float(uCloudSteps) * sqrt(max(lengthRatio, 1.0)), float(uCloudSteps), float(uCloudMaxSteps)) * quality);
    steps = max(steps, 4);
    // The end of step i is at stepStart * i + stepGrowth * i^2 metres. Seen from the ground the steps are even.
    float stepStart = inside / float(steps), stepGrowth = 0.0;
    if (uCameraPos.y >= uCloudMin)
    {
        // From inside or above the layer, rays next to each other around the horizon have very different lengths (one dips
        // out of the layer, the other runs on for 100 km). With even steps the same cloud would be sampled finely by one
        // and coarsely by the other, a line across it: there the steps grow with the distance, whatever the length.
        float grazing = 1.0 - smoothstep(0.02, 0.15, abs(dir.y));
        float most = max(floor(float(uCloudMaxSteps) * quality), 4.0);
        float first = min(thickness / max(float(uCloudSteps) * quality, 4.0), uCloudMaxDistance / most);
        stepStart = mix(stepStart, first, grazing);
        stepGrowth = (uCloudMaxDistance - first * most) / (most * most) * grazing;
        steps = max(steps, int(most));   // it stops at the end of the ray
    }

    float cosTheta = dot(dir, uSunDir);
    // Multiple scattering (after Wrenninge / Hillaire): octaves with less extinction and a softer phase each,
    // so light leaks deep into the cloud and thick clouds are not black inside
    float phase0 = cloudPhase(cosTheta, 1.0);
    float phase1 = cloudPhase(cosTheta, 0.5);
    float phase2 = cloudPhase(cosTheta, 0.25);
    float phaseScale = 4.0 * PI * 0.5;   // isotropic scattering would give 1.0 (scaled to keep clouds from glowing)
    // The darkened "powder" edges show when the sun is behind the viewer, not on the silver lining
    float powderAmount = 0.5 * (1.0 - smoothstep(-0.2, 0.7, cosTheta));
    // Fine detail: a narrow forward lobe, the bright rim where the sun comes through the thin edges of a cloud;
    // less light bouncing around inside, so that the sides away from the sun take the colour of the sky; and denser
    // droplets, for a sharper outline
    float rim = uCloudFine ? cloudHG(cosTheta, 0.85) * 0.7 : 0.0;
    float octave1 = uCloudFine ? 0.4 : 0.5, octave2 = uCloudFine ? 0.18 : 0.3;
    float viewSigma = uCloudFine ? CLOUD_VIEW_SIGMA * 1.5 : CLOUD_VIEW_SIGMA;

    vec3 scattered = vec3(0.0);
    float transmittance = 1.0;
    float seenDistance = 0.0, seenWeight = 0.0;   // how far away what we see of the clouds is
    float k = cloudCurve(dot(dir.xz, dir.xz));

    for (int i = 0; i < steps; ++i)
    {
        float n = float(i);
        float stepBegin = (stepStart + stepGrowth * n) * n;
        if (stepBegin >= inside) break;
        float ds = min((stepStart + stepGrowth * (n + 1.0)) * (n + 1.0), inside) - stepBegin;
        float lod = clamp(log2(max(ds * uCloudShapeScale * uCloudShapeTexels * 0.5, 1.0)), 0.0, 5.0);
        float s = stepBegin + ds * jitter;
        bool second = s >= nearLength;
        float t = second ? span.z + (s - nearLength) : span.x + s;
        vec3 p = uCameraPos + dir * t;
        float y = p.y + k * t * t;
        float d = cloudDensityFull(p, y, lod) * (second ? farFade : 1.0);
        if (d > 0.002)
        {
            float lightOd = cloudLightDepth(p, y);
            float sun = exp(-lightOd) * phase0
                      + octave1 * exp(-lightOd * 0.4) * phase1
                      + octave2 * exp(-lightOd * 0.15) * phase2;
            float powder = 1.0 - exp(-d * 3.0);
            sun *= phaseScale * mix(1.0, powder * 2.0, powderAmount);

            // Sky light from above brightens the tops; ground light the bases; both dim deep inside a cloud
            float h = clamp(cloudHeightFrac(y), 0.0, 1.0);
            float ambientOcclusion = mix(1.0, exp(-d * 1.2), 0.5);
            // Light bounced between clouds whitens the blue sky light a little
            vec3 skyLight = mix(uCloudAmbient, vec3(dot(uCloudAmbient, vec3(0.2126, 0.7152, 0.0722))), 0.35);
            vec3 ambient = (skyLight * mix(0.5, 1.0, sqrt(h)) + uCloudGroundLight * (1.0 - h)) * ambientOcclusion;

            if (uCloudFine)
            {
                sun += rim * exp(-lightOd * 1.5) * phaseScale * (1.0 - smoothstep(0.1, 0.7, d));
                ambient *= vec3(1.0, 1.15, 1.45);   // a bluer sky light
            }

            vec3 light = uCloudSunColor * sun + ambient;
            float stepTransmittance = exp(-d * viewSigma * ds);
            float seen = transmittance * (1.0 - stepTransmittance);
            scattered += light * seen;
            seenDistance += t * seen;
            seenWeight += seen;
            transmittance *= stepTransmittance;
            if (transmittance < 0.01) break;
        }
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
    vec4 span;
    float farFade;
    if (!cloudRaySpan(dir, span, farFade)) return skyColor;
    // From the ground nothing shows below the horizon; from inside or above the layer the clouds lie below it
    float horizon = uCameraPos.y > uCloudMin ? 1.0 : smoothstep(-0.005, 0.02, dir.y);
    float coverage = (1.0 - clouds.a) * horizon;
    return skyColor * (1.0 - coverage) + clouds.rgb * horizon;
}
