// Needs shadowFilter from sun_shadow.glsl.
// spot light shadows: one tile of an atlas per spot
uniform sampler2D uSpotShadowMap;
uniform float uSpotTile;   // a tile's side in the atlas, 0..1

// 0 (lit) .. 1 (shadowed) from a spot's shadow map at a point (corner: its tile in the atlas, tanHalf: of half its field of view): the surface distance along the spot's axis against what the map saw
float spotShadow(mat4 lightSpace, vec2 corner, float tanHalf, float range, vec3 at, vec3 n, vec3 l)
{
    float nl = clamp(dot(n, l), 0.0, 1.0);
    vec4 w0 = lightSpace * vec4(at, 1.0);
    if (w0.w <= 0.0) return 0.0;
    float texelWorld = 2.0 * w0.w * tanHalf / 1024.0;   // world size of one shadow texel at this distance
    vec4 lp = lightSpace * vec4(at + n * texelWorld * 1.5 * (1.0 - nl), 1.0);
    vec3 p = lp.xyz / lp.w * 0.5 + 0.5;
    if (p.z > 1.0 || p.x < 0.0 || p.x > 1.0 || p.y < 0.0 || p.y > 1.0) return 0.0;

    const float NEAR = 0.1;
    float far = max(range, NEAR + 1.0);
    float fragDist = lp.w - texelWorld * (1.0 + 2.0 * (1.0 - nl));   // world-space bias, bigger on grazing surfaces

    // The map stores perspective depth: turn the distance into one to compare with the texels
    float ref = (far + NEAR - 2.0 * NEAR * far / max(fragDist, NEAR)) / (far - NEAR) * 0.5 + 0.5;
    float size = 1024.0;   // texels across a tile
    vec2 uv = clamp(p.xy, vec2(2.0 / size), vec2(1.0 - 2.0 / size));   // stay inside this spot's tile
    float atlas = size / uSpotTile;
    return shadowFilter(uSpotShadowMap, corner + uv * uSpotTile, atlas, ref);
}
