// Needs cloud_field.glsl.
// cloud shadows (same cloud field as sky.frag)
uniform bool uCloudShadows;
uniform float uCloudShadowStrength;

// Cloud density without the erosion detail (shadows are soft anyway): the same field as the sky's clouds.
float cloudShadowDensity(vec3 p)
{
    return cloudCoarse(p, p.y, 3.5) * uCloudDensity;
}

// 1 = open sky, towards 0 under a cloud: march from the surface to the sun through the cloud slab
float cloudShadowFactor(vec3 pos, vec3 toSun)
{
    if (uCloudStorm >= 0.97) return 0.6;   // solid overcast: nothing to march
    if (toSun.y < 0.02) return 1.0;
    float t0 = max((uCloudMin - pos.y) / toSun.y, 0.0);
    float t1 = (uCloudMax - pos.y) / toSun.y;
    if (t1 <= t0) return 1.0;

    const int STEPS = 5;
    float ds = (t1 - t0) / float(STEPS);
    float od = 0.0;
    for (int i = 0; i < STEPS; ++i)
        od += cloudShadowDensity(pos + toSun * (t0 + ds * (float(i) + 0.5))) * ds;

    float transmittance = exp(-od * CLOUD_SIGMA);
    // A storm sheet still lets a little diffuse sun through
    return max(mix(1.0, transmittance, uCloudShadowStrength), uCloudStorm * 0.6);
}
