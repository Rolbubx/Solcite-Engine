// Proprietary (ASAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
// Shows what triangle_view.comp found: the triangles as rays meet them, each part of an object in a tint of its own. Darker
// grains are where the second ray met something close by.
uniform sampler2D uHits;
uniform sampler2D uMore;
uniform vec2 uScreen;
uniform vec3 uViewPos;
uniform mat4 uViewProjection;

in vec3 vRay;

out vec4 FragColor;

void main()
{
    vec3 ray = normalize(vRay);
    ivec2 at = ivec2(gl_FragCoord.xy / uScreen * vec2(textureSize(uHits, 0)));
    vec4 hit = texelFetch(uHits, at, 0);
    if (hit.w < 0.0)
    {
        FragColor = vec4(mix(vec3(0.05, 0.06, 0.08), vec3(0.12, 0.14, 0.18), ray.y * 0.5 + 0.5), 1.0);
        gl_FragDepth = 1.0;
        return;
    }
    vec2 more = texelFetch(uMore, at, 0).xy;
    vec3 tint = 0.75 + 0.25 * cos(6.2831853 * (more.x * 0.618034 + vec3(0.0, 0.33, 0.67)));
    float light = 0.2 + 0.5 * max(dot(hit.xyz, normalize(vec3(0.5, 0.8, 0.3))), 0.0) + 0.3 * abs(dot(hit.xyz, ray));
    float open = more.y < 0.0 ? 1.0 : more.y / (more.y + 1.0);
    FragColor = vec4(tint * light * mix(0.5, 1.0, open), 1.0);
    vec4 clip = uViewProjection * vec4(uViewPos + ray * hit.w, 1.0);
    gl_FragDepth = clamp(clip.z / clip.w * 0.5 + 0.5, 0.0, 1.0);
}
