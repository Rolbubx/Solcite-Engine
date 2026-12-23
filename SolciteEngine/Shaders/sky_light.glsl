// The sky's light on a surface, shared by lit.frag and SAAIL's lighting cache (cache_light.comp).
// image-based lighting: the sky as 9 spherical harmonics (linear radiance), set when the physical sky is on
uniform bool uIbl;
uniform vec3 uSH[9];
uniform float uIblDiffuse;

// Same basis as SkyHarmonics.Basis on the CPU
void shBasis(vec3 d, out float y[9])
{
    y[0] = 0.282095;
    y[1] = 0.488603 * d.y;
    y[2] = 0.488603 * d.z;
    y[3] = 0.488603 * d.x;
    y[4] = 1.092548 * d.x * d.y;
    y[5] = 1.092548 * d.y * d.z;
    y[6] = 0.315392 * (3.0 * d.z * d.z - 1.0);
    y[7] = 1.092548 * d.x * d.z;
    y[8] = 0.546274 * (d.x * d.x - d.y * d.y);
}

// The sky's light seen from direction d, per band weights (w0, w1, w2): (1, 2/3, 1/4) = light a diffuse surface
// facing d receives (the cosine lobe), (1, 0.9, 0.55) = a sharper mirror-like view, softened to avoid ringing.
vec3 shLight(vec3 d, vec3 w)
{
    float y[9];
    shBasis(d, y);
    vec3 c = uSH[0] * (y[0] * w.x);
    c += (uSH[1] * y[1] + uSH[2] * y[2] + uSH[3] * y[3]) * w.y;
    c += (uSH[4] * y[4] + uSH[5] * y[5] + uSH[6] * y[6] + uSH[7] * y[7] + uSH[8] * y[8]) * w.z;
    return max(c, vec3(0.0));
}
