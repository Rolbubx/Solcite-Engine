// Pass 1 of 3: the raw (noisy) occlusion, 1 = open, 0 = fully occluded. Blurred by fx_ssao_blur, applied by fx_ssao_apply.
in vec2 vUV;
out vec4 FragColor;

uniform sampler2D uDepth;
uniform vec2 uTexel;
uniform mat4 uViewProj;
uniform mat4 uInvViewProj;
uniform vec3 uCameraPos;
uniform float uNear;
uniform float uFar;
uniform float uRadius;      // world units
uniform float uIntensity;   // 0..1+
uniform float uPower;       // contrast of the occlusion
uniform float uBias;        // world units, avoids self-shadowing on flat ground
uniform float uFadeStart;   // distance where the effect starts to fade out
uniform float uFadeEnd;     // distance where it is gone

#define SAMPLES 16

float linearDepth(float d)
{
    float z = d * 2.0 - 1.0;
    return 2.0 * uNear * uFar / (uFar + uNear - z * (uFar - uNear));
}

vec3 worldPos(vec2 uv, float depth)
{
    vec4 p = uInvViewProj * vec4(uv * 2.0 - 1.0, depth * 2.0 - 1.0, 1.0);
    return p.xyz / p.w;
}

vec3 positionAt(vec2 uv) { return worldPos(uv, texture(uDepth, uv).r); }

float ign(vec2 p) { return fract(52.9829189 * fract(dot(p, vec2(0.06711056, 0.00583715)))); }

void main()
{
    float depth = texture(uDepth, vUV).r;
    if (depth >= 0.99999) { FragColor = vec4(1.0); return; }   // sky

    vec3 p = worldPos(vUV, depth);
    float dist = length(p - uCameraPos);
    float fade = 1.0 - smoothstep(uFadeStart, max(uFadeEnd, uFadeStart + 0.01), dist);
    if (fade <= 0.0) { FragColor = vec4(1.0); return; }

    // Normal from the depth: take the neighbour on each axis that is closer in depth (so edges do not bend it)
    vec3 pr = positionAt(vUV + vec2(uTexel.x, 0)), pl = positionAt(vUV - vec2(uTexel.x, 0));
    vec3 pu = positionAt(vUV + vec2(0, uTexel.y)), pd = positionAt(vUV - vec2(0, uTexel.y));
    vec3 dx = abs(pr - p).x + abs(pr - p).y + abs(pr - p).z < abs(p - pl).x + abs(p - pl).y + abs(p - pl).z ? pr - p : p - pl;
    vec3 dy = abs(pu - p).x + abs(pu - p).y + abs(pu - p).z < abs(p - pd).x + abs(p - pd).y + abs(p - pd).z ? pu - p : p - pd;
    vec3 n = normalize(cross(dx, dy));
    if (dot(n, uCameraPos - p) < 0.0) n = -n;

    // A basis around the normal, turned by a different angle at every pixel
    float angle = 6.2831853 * ign(gl_FragCoord.xy);
    vec3 helper = abs(n.y) < 0.99 ? vec3(0, 1, 0) : vec3(1, 0, 0);
    vec3 t = normalize(cross(helper, n));
    vec3 b = cross(n, t);
    vec3 t2 = t * cos(angle) + b * sin(angle);
    vec3 b2 = cross(n, t2);

    float occlusion = 0.0;
    for (int i = 0; i < SAMPLES; ++i)
    {
        // Spiral on the hemisphere, denser near the centre
        float fi = (float(i) + 0.5) / float(SAMPLES);
        float phi = float(i) * 2.399963;                 // golden angle
        float r = sqrt(fi);
        float h = sqrt(1.0 - fi);                        // cosine-weighted height
        float scale = mix(0.15, 1.0, fi * fi);
        vec3 dir = t2 * (cos(phi) * r) + b2 * (sin(phi) * r) + n * h;
        vec3 sp = p + dir * uRadius * scale;

        vec4 clip = uViewProj * vec4(sp, 1.0);
        vec2 suv = clip.xy / clip.w * 0.5 + 0.5;
        if (clip.w <= 0.0 || suv.x < 0.0 || suv.x > 1.0 || suv.y < 0.0 || suv.y > 1.0) continue;

        float sceneDepth = texture(uDepth, suv).r;
        if (sceneDepth >= 0.99999) continue;
        float sceneZ = linearDepth(sceneDepth);
        float sampleZ = linearDepth(clip.z / clip.w * 0.5 + 0.5);

        // Occluded when the scene is in front of the sample; ignore blockers far in front (a different surface)
        float diff = sampleZ - sceneZ;
        float range = smoothstep(0.0, 1.0, uRadius / max(abs(linearDepth(depth) - sceneZ), 1e-4));
        occlusion += (diff > uBias ? 1.0 : 0.0) * range;
    }

    float ao = 1.0 - clamp(occlusion / float(SAMPLES) * uIntensity, 0.0, 1.0);
    ao = mix(1.0, pow(ao, uPower), fade);
    FragColor = vec4(ao, ao, ao, 1.0);
}
