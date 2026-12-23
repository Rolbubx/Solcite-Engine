// ParticleSmoke: a ragged puff (smoke, dust, steam) that changes shape over time and lights up a little.
param float Roughness = 0.5 range 0 1
param float Speed = 0.6 range 0 4
param float Lit = 0.4 range 0 1

surface
{
    vec2 p = uv * 2.0 - 1.0;
    float d = length(p);
    float n = fbm(vec3(p * 2.5, time * Speed + objectPosition.x * 3.0 + objectPosition.z * 5.0), 4);
    float edge = 1.0 - Roughness * 0.7 * (0.5 + n);          // the rim moves in and out with the noise
    alpha = d < edge ? 1.0 : 0.0;
    albedo = base * (0.6 + 0.4 * n);
    emission = base * Lit * (1.0 - d);
}
