// Screen-space contact shadows: from each pixel, march a short ray towards the sun through the depth buffer.
// If the ray goes behind what the camera sees, something small is blocking the sun right there.
// Only where the sun reaches the surface: one facing away or already in the shadow map's shadow has no sunlight to
// lose, and darkening it would only eat its ambient light.
in vec2 vUV;
out vec4 FragColor;

uniform sampler2D uInput;   // the scene (HDR)
uniform sampler2D uDepth;
uniform vec2 uTexel;
uniform mat4 uViewProj;
uniform mat4 uInvViewProj;
uniform vec3 uCameraPos;
uniform vec3 uSunDir;       // towards the sun
uniform float uNear;
uniform float uFar;
uniform float uLength;      // world units marched towards the sun
uniform float uThickness;   // world units: a blocker thinner than this lets the light through behind it
uniform float uIntensity;   // 0..1
uniform float uFadeStart;
uniform float uFadeEnd;
uniform float uSunFade;     // 0 when the sun is down or hidden
uniform int uSteps;
uniform bool uShadowsEnabled;
uniform float uShadowBias;
#include "sun_shadow.glsl"

float linearDepth(float d)
{
    float z = d * 2.0 - 1.0;
    return 2.0 * uNear * uFar / (uFar + uNear - z * (uFar - uNear));
}

float ign(vec2 p) { return fract(52.9829189 * fract(dot(p, vec2(0.06711056, 0.00583715)))); }

vec3 worldPos(vec2 uv, float depth)
{
    vec4 p = uInvViewProj * vec4(uv * 2.0 - 1.0, depth * 2.0 - 1.0, 1.0);
    return p.xyz / p.w;
}

vec3 positionAt(vec2 uv) { return worldPos(uv, texture(uDepth, uv).r); }

// The surface's normal from the depth: on each axis the neighbour closer to p (so edges do not bend it)
vec3 normalAt(vec3 p)
{
    vec3 pr = positionAt(vUV + vec2(uTexel.x, 0)), pl = positionAt(vUV - vec2(uTexel.x, 0));
    vec3 pu = positionAt(vUV + vec2(0, uTexel.y)), pd = positionAt(vUV - vec2(0, uTexel.y));
    vec3 dx = dot(pr - p, pr - p) < dot(p - pl, p - pl) ? pr - p : p - pl;
    vec3 dy = dot(pu - p, pu - p) < dot(p - pd, p - pd) ? pu - p : p - pd;
    vec3 n = normalize(cross(dx, dy));
    return dot(n, uCameraPos - p) < 0.0 ? -n : n;
}

// 1 = the shadow map lets the sun reach p, 0 = in its shadow (same offset and bias as lit.frag)
float sunReaches(vec3 p, vec3 n, float facing)
{
    if (!uShadowsEnabled) return 1.0;
    float weight;
    int c = sunCascade(p, uShadowSoftness, weight);
    if (c >= SHADOW_CASCADES) return 1.0;
    float texelWorld = uCascadeTexel[c];
    vec3 s = cascadeCoord(c, p + n * texelWorld * 2.5 * (1.0 - facing));
    float bias = uShadowBias * 400.0 * texelWorld * mix(1.5, 6.0, 1.0 - facing) / uCascadeDepth[c];
    float soft = softAmount(c);
    float blurred = soft > 0.0 ? 1.0 - softFilter(c, s.xy, s.z - bias, cascadeSlope(c, n), shadowAngle(gl_FragCoord.xy), 8) : 0.0;
    if (soft >= 1.0) return blurred;
    float texel = 2.0 / float(textureSize(uShadowMap, 0).x);
    float lit = 0.0;
    for (int i = 0; i < 4; ++i)
        lit += s.z - bias > cascadeDepth(c, s.xy + (vec2(i & 1, i >> 1) * 2.0 - 1.0) * texel) ? 0.0 : 0.25;
    return mix(lit, blurred, soft);
}

// How much the depth of the surface at this pixel (z) changes over one pixel across and one down
float depthPerPixel(float z)
{
    float r = linearDepth(texture(uDepth, vUV + vec2(uTexel.x, 0)).r), l = linearDepth(texture(uDepth, vUV - vec2(uTexel.x, 0)).r);
    float u = linearDepth(texture(uDepth, vUV + vec2(0, uTexel.y)).r), d = linearDepth(texture(uDepth, vUV - vec2(0, uTexel.y)).r);
    return min(abs(r - z), abs(l - z)) + min(abs(u - z), abs(d - z));   // the closer neighbour: not across an edge
}

void main()
{
    vec3 color = texture(uInput, vUV).rgb;
    float depth = texture(uDepth, vUV).r;
    if (depth >= 0.99999) { FragColor = vec4(color, 1.0); return; }

    vec3 p = worldPos(vUV, depth);
    float dist = length(p - uCameraPos);
    float fade = (1.0 - smoothstep(uFadeStart, max(uFadeEnd, uFadeStart + 0.01), dist)) * uSunFade * uIntensity;
    if (fade <= 0.0) { FragColor = vec4(color, 1.0); return; }

    vec3 n = normalAt(p);
    float facing = clamp(dot(n, uSunDir), 0.0, 1.0);
    fade *= smoothstep(0.0, 0.08, facing);
    if (fade > 0.0) fade *= sunReaches(p, n, facing);
    if (fade <= 0.0) { FragColor = vec4(color, 1.0); return; }

    // Scale the ray with distance so far pixels do not march across the whole screen, and never start inside the surface.
    float len = uLength * clamp(dist / 10.0, 1.0, 3.0);
    vec3 end = p + uSunDir * len;
    vec4 c0 = uViewProj * vec4(p, 1.0);
    vec4 c1 = uViewProj * vec4(end, 1.0);
    if (c0.w <= 0.0001 || c1.w <= 0.0001) { FragColor = vec4(color, 1.0); return; }   // ray leaves the view in front/behind

    // Ignore tiny differences (self-shadowing, depth noise). The depth read for a point of the ray is that of the middle
    // of a pixel: on a surface seen at a shallow angle that alone is a large difference, which showed as rows of dots.
    float bias = 0.02 + 0.004 * c0.w + depthPerPixel(c0.w);
    float jitter = ign(gl_FragCoord.xy);
    float shadow = 0.0;
    for (int i = 0; i < uSteps; i++)
    {
        float t = (float(i) + jitter + 0.5) / float(uSteps);
        // t grows quadratically: fine steps near the surface (where contact shadows live), wider ones further out
        t = t * t;
        vec4 at = mix(c0, c1, t);
        vec3 s = vec3(at.xy / at.w * 0.5 + 0.5, at.w);   // xy = uv, z = linear view depth
        if (s.x < 0.0 || s.x > 1.0 || s.y < 0.0 || s.y > 1.0) break;

        float sceneZ = linearDepth(texture(uDepth, s.xy).r);
        float diff = s.z - sceneZ;   // > 0: the ray is behind the visible surface
        // Nor anything much deeper than the blocker is thick
        if (diff > bias && diff < uThickness) { shadow = 1.0; break; }
    }

    // Fade out the ends of the ray (a hit at the very end of the march is the least reliable)
    FragColor = vec4(color * (1.0 - shadow * fade), 1.0);
}
