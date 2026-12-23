// The cloud pass of the main view (CloudPass): the clouds ray-marched at half resolution, a different jitter every
// frame; clouds_resolve.frag then blends the frames, and sky.frag lays the result over the sky.
in vec2 vUV;
out vec4 FragColor;

const float PI = 3.14159265;
uniform vec3 uSunDir;            // unit vector towards the sun
uniform vec3 uCameraPos;
uniform mat4 uInvViewProj;       // unjittered, view without translation
uniform float uFrameNoise;       // 0..1, a new value every frame
uniform float uQuality;

#include "cloud_field.glsl"
#include "cloud_march.glsl"

float interleavedGradientNoise(vec2 p)
{
    return fract(52.9829189 * fract(dot(p, vec2(0.06711056, 0.00583715))));
}

void main()
{
    vec4 far = uInvViewProj * vec4(vUV * 2.0 - 1.0, 1.0, 1.0);
    vec3 dir = normalize(far.xyz / far.w);
    // Golden-ratio steps through the noise: over a few frames every pixel samples the whole step
    float jitter = fract(interleavedGradientNoise(gl_FragCoord.xy) + uFrameNoise);
    FragColor = marchClouds(dir, jitter, uQuality);
}
