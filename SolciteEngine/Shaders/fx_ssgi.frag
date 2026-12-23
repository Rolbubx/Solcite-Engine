// Pass 1 of 3 of the screen-space global illumination: for every pixel a few cosine-weighted rays leave the surface
// and are marched through the depth buffer. Where a ray hits something on screen, the (already lit) colour of that
// pixel is the light bounced onto this one. The result is noisy: fx_ssgi_blur smooths it, fx_ssgi_apply adds it.
in vec2 vUV;
out vec4 FragColor;

uniform sampler2D uInput;   // the lit scene (HDR)
uniform sampler2D uDepth;
uniform vec2 uTexel;
uniform mat4 uViewProj;
uniform mat4 uInvViewProj;
uniform vec3 uCameraPos;
uniform float uNear;
uniform float uFar;
uniform float uRadius;      // world units: how far light can bounce
uniform float uThickness;   // world units: blockers deeper than this are passed behind
uniform float uMaxBrightness; // clamp of a bounced sample, tames fireflies from the sun's glints
uniform float uFadeStart;
uniform float uFadeEnd;
uniform float uFrame;       // changes every frame so TAA can average the noise
uniform int uRays;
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

float l1(vec3 v) { return abs(v.x) + abs(v.y) + abs(v.z); }

void main()
{
    float depth = texture(uDepth, vUV).r;
    if (depth >= 0.99999) { FragColor = vec4(0.0); return; }   // sky: nothing to light

    vec3 p = worldPos(vUV, depth);
    float dist = length(p - uCameraPos);
    float fade = 1.0 - smoothstep(uFadeStart, max(uFadeEnd, uFadeStart + 0.01), dist);
    if (fade <= 0.0) { FragColor = vec4(0.0); return; }

    // Normal rebuilt from the depth (the neighbour closer in depth on each axis, so edges do not bend it)
    vec3 pr = positionAt(vUV + vec2(uTexel.x, 0)), pl = positionAt(vUV - vec2(uTexel.x, 0));
    vec3 pu = positionAt(vUV + vec2(0, uTexel.y)), pd = positionAt(vUV - vec2(0, uTexel.y));
    vec3 dx = l1(pr - p) < l1(p - pl) ? pr - p : p - pl;
    vec3 dy = l1(pu - p) < l1(p - pd) ? pu - p : p - pd;
    vec3 n = normalize(cross(dx, dy));
    if (dot(n, uCameraPos - p) < 0.0) n = -n;

    vec3 helper = abs(n.y) < 0.99 ? vec3(0, 1, 0) : vec3(1, 0, 0);
    vec3 t = normalize(cross(helper, n));
    vec3 b = cross(n, t);

    float noiseA = ign(gl_FragCoord.xy + uFrame * 5.588238);
    float noiseB = ign(gl_FragCoord.yx * 1.37 + uFrame * 3.17);
    float pixelZ = linearDepth(depth);
    vec3 sum = vec3(0.0);

    for (int r = 0; r < uRays; ++r)
    {
        // Cosine-weighted direction on the hemisphere (stratified over the rays, rotated per pixel)
        float u1 = fract((float(r) + noiseA) / float(uRays));
        float phi = 6.2831853 * fract(noiseB + float(r) * 0.61803399);
        float sr = sqrt(u1);
        vec3 dir = normalize(t * (cos(phi) * sr) + b * (sin(phi) * sr) + n * sqrt(1.0 - u1));

        float jitter = fract(noiseA * 7.31 + float(r) * 0.37);
        for (int s = 1; s <= uSteps; ++s)
        {
            float k = (float(s) - 1.0 + jitter) / float(uSteps);
            float travel = uRadius * (0.04 + k * k * 0.96);   // small steps near the surface, longer further out
            vec3 sp = p + n * 0.03 + dir * travel;

            vec4 clip = uViewProj * vec4(sp, 1.0);
            if (clip.w <= 0.0001) break;
            vec2 suv = clip.xy / clip.w * 0.5 + 0.5;
            if (suv.x < 0.0 || suv.x > 1.0 || suv.y < 0.0 || suv.y > 1.0) break;

            float sceneDepth = texture(uDepth, suv).r;
            if (sceneDepth >= 0.99999) continue;   // sky behind the ray: keep going
            float diff = clip.w - linearDepth(sceneDepth);   // > 0: the ray is behind the visible surface
            if (diff > 0.02 && diff < uThickness)
            {
                vec3 radiance = min(texture(uInput, suv).rgb, vec3(uMaxBrightness));
                float falloff = 1.0 - travel / uRadius;     // far bounces matter less
                sum += radiance * falloff;
                break;
            }
        }
    }

    FragColor = vec4(sum / float(uRays) * fade, 1.0);
}
