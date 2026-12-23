// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
// A probe of SAAIL as a ball showing the light it would give a surface facing each way, with a ring in the colour of its
// grid: green (finest), yellow, red (widest). Grey = not done yet.
uniform vec3 uViewPos;
#include "gi_probes.glsl"

in vec2 vCorner;
flat in vec3 vRight;
flat in vec3 vUp;
flat in vec3 vBack;
flat in vec4 vRed;
flat in vec4 vGreen;
flat in vec4 vBlue;
flat in int vLevel;
flat in float vDone;

out vec4 FragColor;

void main()
{
    float r2 = dot(vCorner, vCorner);
    if (r2 > 1.0) discard;
    vec3 n = vRight * vCorner.x + vUp * vCorner.y + vBack * sqrt(1.0 - r2);
    vec3 light = vec3(giReceived(vRed, n), giReceived(vGreen, n), giReceived(vBlue, n));
    vec3 color = vDone > 0.0 ? pow(light / (1.0 + light), vec3(1.0 / 2.2)) : vec3(0.4);
    if (r2 > 0.75) color = vLevel == 0 ? vec3(0.2, 0.85, 0.35) : vLevel == 1 ? vec3(0.95, 0.8, 0.2) : vec3(0.9, 0.25, 0.2);
    FragColor = vec4(color, 1.0);
}
