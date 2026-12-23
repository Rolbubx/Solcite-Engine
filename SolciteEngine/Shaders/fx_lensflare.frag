in vec2 vUV;
out vec4 FragColor;

uniform sampler2D uInput;
uniform sampler2D uDepth;
uniform float uAspect;
uniform vec2 uSunUV;
uniform vec3 uColor;        // the sun's colour (linear, normalised), already scaled by the intensity and fades
uniform int uGhosts;
uniform float uDispersal;   // spacing of the ghosts along the line through the screen centre
uniform float uChroma;      // colour fringing of the ghosts
uniform float uHalo;        // strength of the ring around the sun
uniform float uHaloRadius;  // in screen heights
uniform float uStreak;      // strength of the horizontal anamorphic streak
uniform float uGlow;        // strength of the glow around the sun itself

// How much of the sun is visible (not behind a building or a hill): the share of nearby depth taps that see the sky
float sunVisibility()
{
    float seen = 0.0;
    for (int i = 0; i < 16; ++i)
    {
        float a = float(i) * 2.3999632;
        float r = sqrt((float(i) + 0.5) / 16.0) * 0.018;
        vec2 uv = uSunUV + vec2(cos(a), sin(a)) * r * vec2(1.0 / uAspect, 1.0);
        if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0) { seen += 1.0; continue; }   // off screen: assume open sky
        seen += texture(uDepth, uv).r >= 0.99999 ? 1.0 : 0.0;
    }
    return seen / 16.0;
}

float disc(vec2 d, float radius, float softness)
{
    return 1.0 - smoothstep(radius - softness, radius + softness, length(d * vec2(uAspect, 1.0)));
}

void main()
{
    vec3 scene = texture(uInput, vUV).rgb;
    float visibility = sunVisibility();
    if (visibility <= 0.001) { FragColor = vec4(scene, 1.0); return; }

    vec2 p = vUV - 0.5;
    vec2 sun = uSunUV - 0.5;
    vec3 flare = vec3(0.0);

    // Ghosts: copies of the sun's glow that lie on the line through the screen centre, opposite the sun
    for (int i = 0; i < uGhosts; ++i)
    {
        float k = float(i) + 1.0;
        vec2 centre = sun * (1.0 - k * uDispersal);
        float radius = 0.03 + 0.022 * fract(sin(k * 12.9898) * 43758.5453) + 0.012 * k;
        // fade towards the screen edge, where a ghost would leave the lens
        float edge = 1.0 - smoothstep(0.35, 0.8, length(centre * vec2(1.0, 1.0)));
        vec3 ghost;
        ghost.r = disc(p - centre * (1.0 + uChroma), radius, radius * 0.9);
        ghost.g = disc(p - centre, radius, radius * 0.9);
        ghost.b = disc(p - centre * (1.0 - uChroma), radius, radius * 0.9);
        // a ring-like body: the rim is brighter than the middle
        vec3 body = ghost * (0.35 + 0.65 * (1.0 - ghost));
        flare += body * edge * (0.5 / k + 0.15);
    }

    // Halo: a soft ring around the sun
    float haloDist = length((p - sun) * vec2(uAspect, 1.0));
    float ring = exp(-pow((haloDist - uHaloRadius) / (uHaloRadius * 0.18 + 0.01), 2.0));
    flare += vec3(1.0, 0.9, 0.75) * ring * uHalo * 0.35;
    flare.r += ring * uHalo * 0.1 * (1.0 + sin(haloDist * 40.0));   // a faint rainbow edge

    // Anamorphic streak and the glow at the sun
    float streak = exp(-abs(p.y - sun.y) * 90.0) * exp(-abs(p.x - sun.x) * 2.2);
    flare += vec3(0.55, 0.7, 1.0) * streak * uStreak;
    flare += vec3(1.0, 0.85, 0.6) * exp(-haloDist * 9.0) * uGlow;

    FragColor = vec4(scene + flare * uColor * visibility, 1.0);
}
