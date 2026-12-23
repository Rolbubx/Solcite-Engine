in vec2 vUV;
out vec4 FragColor;

uniform sampler2D uInput;   // the noisy bounced light (RGB)
uniform sampler2D uDepth;
uniform vec2 uTexel;
uniform vec2 uDirection;    // (1,0) then (0,1): the blur is separable
uniform float uNear;
uniform float uFar;
uniform float uSharpness;   // how strongly a depth step stops the blur

#define RADIUS 8

float linearDepth(float d)
{
    float z = d * 2.0 - 1.0;
    return 2.0 * uNear * uFar / (uFar + uNear - z * (uFar - uNear));
}

// Depth-aware (bilateral) blur, like fx_ssao_blur but on colour: the light bounced onto one object never bleeds onto another.
void main()
{
    float centerD = texture(uDepth, vUV).r;
    vec3 sum = texture(uInput, vUV).rgb;
    if (centerD >= 0.99999) { FragColor = vec4(sum, 1.0); return; }

    float centerZ = linearDepth(centerD);
    float weightSum = 1.0;
    for (int i = -RADIUS; i <= RADIUS; ++i)
    {
        if (i == 0) continue;
        vec2 uv = vUV + uDirection * uTexel * float(i) * 1.5;
        float d = texture(uDepth, uv).r;
        if (d >= 0.99999) continue;
        float dz = abs(linearDepth(d) - centerZ) / max(centerZ, 1e-3);
        float spatial = exp(-float(i * i) / float(RADIUS * RADIUS) * 0.8);
        float w = spatial * exp(-dz * uSharpness);
        sum += texture(uInput, uv).rgb * w;
        weightSum += w;
    }
    FragColor = vec4(sum / weightSum, 1.0);
}
