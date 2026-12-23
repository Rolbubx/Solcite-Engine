// The point and spot lights: a tree of boxes (Core/LightTree.cs), in a texture or, on GPUs with few texture units, a block
uniform int uLightTexels;   // 0 = no lights
#ifdef LIGHT_BLOCK_TEXELS
layout(std140) uniform LightBlock { vec4 uLightData[LIGHT_BLOCK_TEXELS]; };
vec4 lightTexel(int i) { return uLightData[i]; }
#else
uniform sampler2D uLights;
vec4 lightTexel(int i) { return texelFetch(uLights, ivec2(i & 1023, i >> 10), 0); }
#endif

float rangeAttenuation(float dist, float range)
{
    float x = clamp(1.0 - pow(dist / range, 4.0), 0.0, 1.0);
    return x * x / (dist * dist + 1.0);
}
