// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
// What SAAIL's global distance field knows of the scene: its surfaces as rays through the field find them, tinted by level:
// green (finest), yellow, red (widest).
uniform vec3 uViewPos;
uniform mat4 uViewProjection;
#include "field.glsl"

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
    vec3 n = fieldNormal(level, p);
    vec3 tint = level == 0 ? vec3(0.75, 1.0, 0.8) : level == 1 ? vec3(1.0, 0.95, 0.7) : vec3(1.0, 0.75, 0.7);
    float light = 0.2 + 0.5 * max(dot(n, normalize(vec3(0.5, 0.8, 0.3))), 0.0) + 0.3 * abs(dot(n, ray));
    FragColor = vec4(tint * light, 1.0);
    vec4 clip = uViewProjection * vec4(p, 1.0);
    gl_FragDepth = clamp(clip.z / clip.w * 0.5 + 0.5, 0.0, 1.0);
}
