// Screen-space reflections. The lit shader leaves "1 - mirrorness" in the scene's alpha; from every glossy pixel a
// ray is marched through the depth buffer along the mirrored view direction. A hit shows what is on screen there;
// a miss (sky, off screen, behind the camera) keeps the reflection the lit shader already put in the image
// (sky light / reflection probe), so the two blend into each other.
in vec2 vUV;
out vec4 FragColor;

uniform sampler2D uInput;   // the scene (HDR); alpha = 1 - mirrorness
uniform sampler2D uDepth;
uniform sampler2D uCasters;  // depth of the objects that cast reflections only
uniform vec2 uTexel;
uniform mat4 uViewProj;
uniform mat4 uInvViewProj;
uniform vec3 uCameraPos;
uniform float uNear;
uniform float uFar;
uniform float uMaxDistance;   // world units
uniform float uThickness;     // world units: blockers thinner than this can be hit, anything deeper is passed behind
uniform float uIntensity;
uniform float uFadeStart;     // distance from the camera where the effect starts to fade
uniform float uFadeEnd;
uniform int uSteps;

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

// xy = uv, z = linear depth of the world point; z <= 0 when it is behind the camera
vec3 project(vec3 w)
{
    vec4 c = uViewProj * vec4(w, 1.0);
    if (c.w <= 0.0001) return vec3(0.0, 0.0, -1.0);
    return vec3(c.xy / c.w * 0.5 + 0.5, c.w);
}

void main()
{
    vec4 src = texture(uInput, vUV);
    float depth = texture(uDepth, vUV).r;
    float mirror = 1.0 - src.a;
    if (depth >= 0.99999 || mirror < 0.02) { FragColor = vec4(src.rgb, 1.0); return; }

    vec3 p = worldPos(vUV, depth);
    float dist = length(p - uCameraPos);
    float fade = 1.0 - smoothstep(uFadeStart, max(uFadeEnd, uFadeStart + 0.01), dist);
    if (fade <= 0.0) { FragColor = vec4(src.rgb, 1.0); return; }

    // Normal rebuilt from the depth (the neighbour closer in depth on each axis, so edges do not bend it)
    vec3 pr = positionAt(vUV + vec2(uTexel.x, 0)), pl = positionAt(vUV - vec2(uTexel.x, 0));
    vec3 pu = positionAt(vUV + vec2(0, uTexel.y)), pd = positionAt(vUV - vec2(0, uTexel.y));
    vec3 dx = dot(abs(pr - p), vec3(1.0)) < dot(abs(p - pl), vec3(1.0)) ? pr - p : p - pl;
    vec3 dy = dot(abs(pu - p), vec3(1.0)) < dot(abs(p - pd), vec3(1.0)) ? pu - p : p - pd;
    vec3 n = normalize(cross(dx, dy));
    vec3 v = normalize(uCameraPos - p);
    if (dot(n, v) < 0.0) n = -n;
    float nv = clamp(dot(n, v), 0.0, 1.0);
    vec3 r = reflect(-v, n);

    // A ray heading back at the camera cannot hit anything the camera sees: fade those out
    float away = 1.0 - smoothstep(-0.2, 0.4, dot(r, v));
    // Mirror-like surfaces reflect more at grazing angles (Schlick-like boost)
    float amount = clamp(mirror * (1.0 + 3.0 * pow(1.0 - nv, 4.0)), 0.0, 1.0) * uIntensity * fade * away;
    if (amount <= 0.01) { FragColor = vec4(src.rgb, 1.0); return; }

    // March with steps that grow along the ray, jittered per pixel; start off the surface to avoid hitting itself
    float jitter = ign(gl_FragCoord.xy);
    float stepLen = uMaxDistance / float(uSteps) * 0.35;
    float growth = 1.0 + 2.2 / float(uSteps);   // the last steps are roughly 9x longer than the first
    float t = stepLen * (0.5 + jitter) + 0.02 * dist * (1.0 - nv + 0.2);
    float prevT = 0.0;
    bool hit = false;
    vec2 hitUV = vec2(0.0);
    float edge = 1.0;

    for (int i = 0; i < uSteps; i++)
    {
        if (t > uMaxDistance) break;
        vec3 s = project(p + r * t);
        if (s.z <= 0.0 || s.x < 0.0 || s.x > 1.0 || s.y < 0.0 || s.y > 1.0) break;

        float sceneD = texture(uCasters, s.xy).r;   // the ray only meets objects that cast reflections
        float sceneZ = linearDepth(sceneD);
        float diff = s.z - sceneZ;   // > 0: the ray went behind the visible surface
        float thick = max(uThickness, t * 0.06);
        if (diff > 0.0 && diff < thick)
        {
            if (sceneD >= 0.99999) break;   // nothing there: keep the lit shader's own sky reflection
            // Binary search between the last step and this one for a sharper hit
            float lo = prevT, hi = t;
            for (int k = 0; k < 5; k++)
            {
                float mid = 0.5 * (lo + hi);
                vec3 sm = project(p + r * mid);
                float dm = sm.z - linearDepth(texture(uCasters, sm.xy).r);
                if (dm > 0.0) hi = mid; else lo = mid;
            }
            vec3 sh = project(p + r * hi);
            hitUV = sh.xy;
            // Something that casts no reflection stands in front of the hit: its colour must not show
            float casterZ = linearDepth(texture(uCasters, hitUV).r);
            if (casterZ - linearDepth(texture(uDepth, hitUV).r) > 0.1 + 0.01 * casterZ) break;
            hit = true;
            // Fade near the screen edges and with the ray's length
            vec2 e = min(hitUV, 1.0 - hitUV);
            edge = smoothstep(0.0, 0.08, min(e.x, e.y)) * (1.0 - smoothstep(0.6, 1.0, hi / uMaxDistance));
            break;
        }
        prevT = t;
        t += stepLen;
        stepLen *= growth;
    }

    if (!hit) { FragColor = vec4(src.rgb, 1.0); return; }

    vec3 reflected = texture(uInput, hitUV).rgb;
    // Never let one very bright pixel (the sun disc, a lamp) smear across the floor
    reflected = min(reflected, vec3(8.0));
    FragColor = vec4(mix(src.rgb, reflected, clamp(amount * edge, 0.0, 1.0)), 1.0);
}
