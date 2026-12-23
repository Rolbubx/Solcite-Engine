in vec2 vUV;
out vec4 FragColor;

uniform sampler2D uInput;   // the occlusion
uniform sampler2D uDepth;
uniform vec2 uTexel;
uniform vec2 uDirection;    // (1,0) then (0,1): the blur is separable
uniform float uNear;
uniform float uFar;
uniform float uSharpness;   // how strongly a depth step stops the blur

#define RADIUS 6

float linearDepth(float d)
{
    float z = d * 2.0 - 1.0;
    return 2.0 * uNear * uFar / (uFar + uNear - z * (uFar - uNear));
}

// Depth-aware (bilateral) blur: a neighbour counts less the further its depth is from the centre's, so the occlusion
// of one object never bleeds onto another and edges stay sharp.
void main()
{
    float centerD = texture(uDepth, vUV).r;
    float sum = texture(uInput, vUV).r;
    if (centerD >= 0.99999) { FragColor = vec4(sum); return; }

    float centerZ = linearDepth(centerD);
    float weightSum = 1.0;
    for (int i = -RADIUS; i <= RADIUS; ++i)
    {
        if (i == 0) continue;
        vec2 uv = vUV + uDirection * uTexel * float(i);
        float d = texture(uDepth, uv).r;
        if (d >= 0.99999) continue;
        float dz = abs(linearDepth(d) - centerZ) / max(centerZ, 1e-3);   // relative, so far surfaces are not over-blurred
        float spatial = exp(-float(i * i) / float(RADIUS * RADIUS) * 0.8);
        float w = spatial * exp(-dz * uSharpness);
        sum += texture(uInput, uv).r * w;
        weightSum += w;
    }
    float v = sum / weightSum;
    FragColor = vec4(v, v, v, 1.0);
}
