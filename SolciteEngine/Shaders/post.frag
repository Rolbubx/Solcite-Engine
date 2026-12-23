in vec2 vUV;
out vec4 FragColor;

uniform sampler2D uScene;
uniform bool uEnabled;
uniform float uExposure;
uniform float uGamma;
uniform int uToneMap; // 0 = Reinhard, 1 = ACES, 2 = AgX

vec3 aces(vec3 x)
{
    // Narkowicz ACES fit
    return clamp((x * (2.51 * x + 0.03)) / (x * (2.43 * x + 0.59) + 0.14), 0.0, 1.0);
}

// AgX (Troy Sobotka), fitted version as used by Filament and three.js. Linear in, linear out.
vec3 agxContrast(vec3 x)
{
    vec3 x2 = x * x;
    vec3 x4 = x2 * x2;
    return 15.5 * x4 * x2 - 40.14 * x4 * x + 31.96 * x4 - 6.868 * x2 * x + 0.4298 * x2 + 0.1191 * x - 0.00232;
}

vec3 agx(vec3 color)
{
    // Matrices are column by column.
    const mat3 srgbToRec2020 = mat3(
        0.6274, 0.0691, 0.0164,
        0.3293, 0.9195, 0.0880,
        0.0433, 0.0113, 0.8956);
    const mat3 rec2020ToSrgb = mat3(
        1.6605, -0.1246, -0.0182,
        -0.5876, 1.1329, -0.1006,
        -0.0728, -0.0083, 1.1187);
    const mat3 inset = mat3(
        0.856627153315983, 0.137318972929847, 0.11189821299995,
        0.0951212405381588, 0.761241990602591, 0.0767994186031903,
        0.0482516061458583, 0.101439036467562, 0.811302368396859);
    const mat3 outset = mat3(
        1.1271005818144368, -0.1413297634984383, -0.14132976349843826,
        -0.11060664309660323, 1.157823702216272, -0.11060664309660294,
        -0.016493938717834573, -0.016493938717834257, 1.2519364065950405);
    const float minEv = -12.47393; // range of stops kept, around middle grey
    const float maxEv = 4.026069;

    color = inset * (srgbToRec2020 * color);
    color = (log2(max(color, 1e-10)) - minEv) / (maxEv - minEv);
    color = outset * agxContrast(clamp(color, 0.0, 1.0));
    color = rec2020ToSrgb * pow(max(color, 0.0), vec3(2.2)); // back to linear: main() applies gamma
    return clamp(color, 0.0, 1.0);
}

void main()
{
    vec3 hdr = texture(uScene, vUV).rgb;
    if (!uEnabled)
    {
        FragColor = vec4(clamp(hdr, 0.0, 1.0), 1.0);
        return;
    }

    vec3 mapped = hdr * uExposure;
    if (uToneMap == 0) mapped = mapped / (mapped + vec3(1.0));
    else if (uToneMap == 1) mapped = aces(mapped);
    else mapped = agx(mapped);
    FragColor = vec4(pow(mapped, vec3(1.0 / uGamma)), 1.0);
}
