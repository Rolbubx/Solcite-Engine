in vec2 vUV;
out vec4 FragColor;

uniform samplerCube uSource;   // the raw capture, with mips
uniform int uFace;
uniform float uRoughness;      // 0 .. 1 (the GGX alpha is its square)
uniform float uSourceSize;

#define SAMPLES 96u
#define MAX_RADIANCE 64.0      // the sun disc is thousands of times brighter than the sky: clamped, or it leaves fireflies

const float PI = 3.14159265;

// The direction a texel of a cube face looks at (the layout of the OpenGL cube map specification)
vec3 faceDirection(vec2 uv)
{
    vec2 p = uv * 2.0 - 1.0;
    if (uFace == 0) return normalize(vec3(1.0, -p.y, -p.x));
    if (uFace == 1) return normalize(vec3(-1.0, -p.y, p.x));
    if (uFace == 2) return normalize(vec3(p.x, 1.0, p.y));
    if (uFace == 3) return normalize(vec3(p.x, -1.0, -p.y));
    if (uFace == 4) return normalize(vec3(p.x, -p.y, 1.0));
    return normalize(vec3(-p.x, -p.y, -1.0));
}

vec2 hammersley(uint i, uint n)
{
    return vec2(float(i) / float(n), float(bitfieldReverse(i)) * 2.3283064365386963e-10);
}

vec3 importanceSampleGGX(vec2 xi, vec3 n, float roughness)
{
    float a = roughness * roughness;
    float phi = 2.0 * PI * xi.x;
    float cosTheta = sqrt((1.0 - xi.y) / (1.0 + (a * a - 1.0) * xi.y));
    float sinTheta = sqrt(max(1.0 - cosTheta * cosTheta, 0.0));
    vec3 h = vec3(cos(phi) * sinTheta, sin(phi) * sinTheta, cosTheta);

    vec3 up = abs(n.z) < 0.999 ? vec3(0.0, 0.0, 1.0) : vec3(1.0, 0.0, 0.0);
    vec3 tangent = normalize(cross(up, n));
    vec3 bitangent = cross(n, tangent);
    return normalize(tangent * h.x + bitangent * h.y + n * h.z);
}

float distributionGGX(float nh, float roughness)
{
    float a = roughness * roughness;
    float a2 = a * a;
    float d = nh * nh * (a2 - 1.0) + 1.0;
    return a2 / (PI * d * d);
}

void main()
{
    vec3 n = faceDirection(vUV);
    if (uRoughness < 0.001)
    {
        FragColor = vec4(min(textureLod(uSource, n, 0.0).rgb, vec3(MAX_RADIANCE)), 1.0);
        return;
    }

    vec3 v = n;   // the usual assumption: the view direction equals the normal
    vec3 sum = vec3(0.0);
    float weight = 0.0;
    for (uint i = 0u; i < SAMPLES; ++i)
    {
        vec3 h = importanceSampleGGX(hammersley(i, SAMPLES), n, uRoughness);
        vec3 l = normalize(2.0 * dot(v, h) * h - v);
        float nl = dot(n, l);
        if (nl <= 0.0) continue;

        // Sample a mip level that matches how far apart the taps are: smooth with few taps
        float nh = max(dot(n, h), 0.0);
        float vh = max(dot(v, h), 1e-4);
        float pdf = distributionGGX(nh, uRoughness) * nh / (4.0 * vh) + 1e-4;
        float texelAngle = 4.0 * PI / (6.0 * uSourceSize * uSourceSize);
        float sampleAngle = 1.0 / (float(SAMPLES) * pdf + 1e-4);
        float mip = max(0.5 * log2(sampleAngle / texelAngle) + 1.0, 0.0);

        sum += min(textureLod(uSource, l, mip).rgb, vec3(MAX_RADIANCE)) * nl;
        weight += nl;
    }
    FragColor = vec4(sum / max(weight, 1e-4), 1.0);
}
