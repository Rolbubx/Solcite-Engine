// Proprietary (SMLS). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
// The shadows of the spot and point lights (Core/Renderer.Smls.cs): tiles of one atlas, of different sizes.
// Needs lights.glsl, and shadowFilter from sun_shadow.glsl.
uniform sampler2D uSpotShadowMap;   // the atlas

// 0 (lit) .. 1 (shadowed) from one tile (corner and side: 0..1 of the atlas) at uv within it, for a point dist away along the map's axis
float smlsFilter(vec2 corner, float side, vec2 uv, float range, float dist)
{
    const float NEAR = 0.1;
    float far = max(range, NEAR + 1.0);
    // The map stores perspective depth: turn the distance into one to compare with the texels
    float ref = (far + NEAR - 2.0 * NEAR * far / max(dist, NEAR)) / (far - NEAR) * 0.5 + 0.5;
    float atlas = float(textureSize(uSpotShadowMap, 0).x);
    float size = side * atlas;   // texels across the tile
    uv = clamp(uv, vec2(2.0 / size), vec2(1.0 - 2.0 / size));   // stay inside this tile
    return shadowFilter(uSpotShadowMap, corner + uv * side, atlas, ref);
}

// A spot's shadow at a point (tanHalf: of half the map's field of view)
float spotShadow(mat4 lightSpace, vec2 corner, float side, float tanHalf, float range, vec3 at, vec3 n, vec3 l)
{
    float nl = clamp(dot(n, l), 0.0, 1.0);
    vec4 w0 = lightSpace * vec4(at, 1.0);
    if (w0.w <= 0.0) return 0.0;
    float texelWorld = 2.0 * w0.w * tanHalf / (side * float(textureSize(uSpotShadowMap, 0).x));   // of one texel at this distance
    vec4 lp = lightSpace * vec4(at + n * texelWorld * 1.5 * (1.0 - nl), 1.0);
    vec3 p = lp.xyz / lp.w * 0.5 + 0.5;
    if (p.z > 1.0 || p.x < 0.0 || p.x > 1.0 || p.y < 0.0 || p.y > 1.0) return 0.0;
    return smlsFilter(corner, side, p.xy, range, lp.w - texelWorld * (1.0 + 2.0 * (1.0 - nl)));   // world-space bias, bigger on grazing surfaces
}

// A point light's shadow: six tiles, one for each face of a cube. Their corners are three texels of the light's data.
float pointShadow(int corners, float side, vec3 light, float range, vec3 at, vec3 n, vec3 l)
{
    float nl = clamp(dot(n, l), 0.0, 1.0);
    float size = side * float(textureSize(uSpotShadowMap, 0).x);
    float tanHalf = size / (size - 4.0);   // as SmlsAtlas.PointMatrix: two texels beyond 90 degrees on every side
    vec3 d = at - light;
    float along = max(abs(d.x), max(abs(d.y), abs(d.z)));
    float texelWorld = 2.0 * along * tanHalf / size;
    d += n * texelWorld * 1.5 * (1.0 - nl);

    vec3 a = abs(d);
    int face = a.x >= a.y && a.x >= a.z ? (d.x >= 0.0 ? 0 : 1) : a.y >= a.z ? (d.y >= 0.0 ? 2 : 3) : (d.z >= 0.0 ? 4 : 5);
    vec3 axis = vec3(0.0);
    axis[face / 2] = (face & 1) == 0 ? 1.0 : -1.0;
    vec3 right = cross(axis, face / 2 == 1 ? vec3(0.0, 0.0, 1.0) : vec3(0.0, 1.0, 0.0));
    vec3 up = cross(right, axis);
    float depth = dot(d, axis);
    vec2 uv = vec2(dot(d, right), dot(d, up)) / (max(depth, 1e-5) * tanHalf) * 0.5 + 0.5;

    vec4 pair = lightTexel(corners + face / 2);
    vec2 corner = (face & 1) == 0 ? pair.xy : pair.zw;
    return smlsFilter(corner, side, uv, range, depth - texelWorld * (1.0 + 2.0 * (1.0 - nl)));
}
