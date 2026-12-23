// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
// The probes of SAAIL as small balls (Renderer.Saail.cs, the Probes view): one square facing the camera per probe.
uniform mat4 uView;
uniform mat4 uProjection;
uniform vec3 uViewPos;
#include "gi_probes.glsl"

out vec2 vCorner;
flat out vec3 vRight;
flat out vec3 vUp;
flat out vec3 vBack;
flat out vec4 vRed;
flat out vec4 vGreen;
flat out vec4 vBlue;
flat out int vLevel;
flat out float vDone;

void main()
{
    ivec3 counts = ivec3(uGiCounts);
    int perLevel = counts.x * counts.y * counts.z;
    vLevel = gl_InstanceID / perLevel;
    int i = gl_InstanceID % perLevel;
    ivec3 probe = ivec3(i % counts.x, i / counts.x % counts.y, i / (counts.x * counts.y));
    ivec3 at = giTexel(vLevel, probe);
    vec4 shift = giShift(at);
    vec3 center = uGiMin[vLevel] + vec3(probe) * uGiCell[vLevel] + shift.xyz;

    // Not drawn: probes shut in, and those of a wider grid where a finer one serves alone
    bool hidden = shift.w == 0.0 ||
        (vLevel > 0 && all(lessThan(abs(center - uGiCenter), uGiHalf[vLevel - 1])));

    vRight = vec3(uView[0][0], uView[1][0], uView[2][0]);
    vUp = vec3(uView[0][1], uView[1][1], uView[2][1]);
    vBack = vec3(uView[0][2], uView[1][2], uView[2][2]);
    vCorner = vec2(gl_VertexID % 3 == 1 ? 1.0 : -1.0, gl_VertexID % 3 == 2 ? 1.0 : -1.0);
    if (gl_VertexID >= 3) vCorner = -vCorner.yx;
    float radius = min(uGiCell[vLevel].x * 0.09, 0.12 + 0.02 * float(vLevel) * length(center - uViewPos));
    vDone = shift.w;
    int depth = counts.z;
    vRed = texelFetch(uIrradiance, at, 0);
    vGreen = texelFetch(uIrradiance, at + ivec3(0, 0, depth), 0);
    vBlue = texelFetch(uIrradiance, at + ivec3(0, 0, 2 * depth), 0);
    gl_Position = hidden ? vec4(0.0, 0.0, 2.0, 1.0)
                         : uProjection * uView * vec4(center + (vRight * vCorner.x + vUp * vCorner.y) * radius, 1.0);
}
