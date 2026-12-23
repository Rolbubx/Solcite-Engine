// RealisticGrade: a cinematic, realistic colour grade in the spirit of modern open-world games (Red Dead style):
// a little more contrast, slightly richer colour, warm highlights with cool shadows, a soft vignette and fine film grain.
// Add it to the scene's Volume (Hierarchy > Volume > Screen shaders). Put it after any other colour effect.

param float Exposure = 0.0 range -1 1               // brightness in stops
param float Contrast = 1.12 range 0.5 2             // above 1 = punchier
param float Saturation = 1.12 range 0 2             // 1 = as is, below 1 = greyer
param float Warmth = 0.04 range -0.2 0.2            // warm highlights, cool shadows
param float Vignette = 0.45 range 0 1               // darkening towards the corners
param float VignetteRadius = 0.75 range 0.3 1.2     // how far in the vignette starts
param float Grain = 0.025 range 0 0.1               // film grain strength

screen
{
    vec3 c = color * pow(2.0, Exposure);

    // Contrast around mid grey
    c = (c - 0.5) * Contrast + 0.5;

    // Saturation, keeping brightness
    float lum = dot(c, vec3(0.2126, 0.7152, 0.0722));
    c = mix(vec3(lum), c, Saturation);

    // Warm highlights, cool shadows
    float hi = smoothstep(0.4, 1.0, lum);
    float lo = 1.0 - smoothstep(0.0, 0.6, lum);
    c += vec3(Warmth) * hi;
    c -= vec3(Warmth) * lo;

    // Vignette (aspect-correct, so the circle is round on any screen)
    vec2 p = (uv - 0.5) * vec2(resolution.x / resolution.y, 1.0);
    float r = length(p);
    c *= 1.0 - Vignette * smoothstep(VignetteRadius * 0.35, VignetteRadius * 0.9, r);

    // Film grain, changing every frame
    float g = hash(floor(uv * resolution) + vec2(floor(time * 60.0) * 7.13));
    c += (g - 0.5) * Grain;

    color = clamp(c, 0.0, 1.0);
}
