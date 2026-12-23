// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
// What SAAIL's lighting cache knows: the light leaving the surfaces that rays through the distance field find
uniform vec3 uViewPos;
uniform mat4 uViewProjection;
#include "field.glsl"
#include "cache.glsl"

in vec3 vRay;

out vec4 FragColor;

void main()
{
    vec3 ray = normalize(vRay);
    int level;
    float t = fieldTrace(uViewPos, ray, 1e6, level);
    if (t < 0.0)
    {
        FragColor = vec4(mix(vec3(0.05, 0.06, 0.08), vec3(0.12, 0.14, 0.18), ray.y * 0.5 + 0.5), 1.0);
        gl_FragDepth = 1.0;
        return;
    }
    vec3 p = uViewPos + ray * t;
    vec4 light = cacheLight(level, p, fieldNormal(level, p));
    FragColor = vec4(light.a > 0.0 ? pow(light.rgb / (1.0 + light.rgb), vec3(1.0 / 2.2)) : vec3(0.6, 0.0, 0.6), 1.0);
    vec4 clip = uViewProjection * vec4(p, 1.0);
    gl_FragDepth = clamp(clip.z / clip.w * 0.5 + 0.5, 0.0, 1.0);
}
