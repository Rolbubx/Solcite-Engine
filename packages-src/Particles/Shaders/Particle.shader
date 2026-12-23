// Particle: a round glowing dot (fire, sparks, magic). The object's colour is the light it gives off;
// the ParticleEmitter script fades it with the object's opacity.
param float Glow = 2.0 range 0 8
param float Softness = 0.6 range 0.05 1

surface
{
    vec2 p = uv * 2.0 - 1.0;
    float d = length(p);
    float soft = 1.0 - smoothstep(1.0 - Softness, 1.0, d);   // 1 in the middle, 0 at the rim
    alpha = soft > 0.12 ? 1.0 : 0.0;                          // round cut-out
    albedo = base * 0.1;
    emission = base * Glow * soft * soft;
}
