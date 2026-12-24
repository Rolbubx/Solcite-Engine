in vec2 vUV;
out vec4 FragColor;

uniform sampler2D uInput;
uniform sampler2D uDepth;
uniform vec2 uTexel;
uniform mat4 uInvViewProj;
uniform vec3 uCameraPos;
uniform vec3 uFront;
uniform float uNear;
uniform float uFar;
uniform float uTime;

uniform float uLevel;            // height of the still water
uniform float uCrest;            // no wave reaches higher above it
uniform vec4 uWaterRect;         // xy = centre (x, z), zw = half size
uniform vec3 uAbsorption;        // per metre
uniform vec3 uShallowColor;
uniform vec3 uDeepColor;
uniform float uDepthColorRate;
uniform vec3 uLight;             // sky and sun, as they reach the surface
uniform float uDimming;          // how much of the absorption counts for the light on its way down
uniform float uDistortion;
uniform float uWaterline;

uniform bool uWaves;
uniform sampler2D uOceanDisplacement;
uniform float uPatchSize;
uniform float uOceanTexel;
uniform float uSpacing;          // metres between two vertices of the nearest tiles
uniform vec2 uGridOrigin;        // where one of them is, undisplaced

// The same waves as water.vert
const float CASCADE_SCALE = 0.37;
const mat2 CASCADE_TURN = mat2(0.825336, 0.564642, -0.564642, 0.825336);
const float DETAIL_WEIGHT = 0.2;

vec3 wavesAt(vec2 xz)
{
    vec2 large = CASCADE_TURN * (xz * CASCADE_SCALE) + 0.5 * uPatchSize;
    vec4 a = textureLod(uOceanDisplacement, large / uPatchSize, max(log2(uSpacing * CASCADE_SCALE * 2.0 / uOceanTexel), 0.0));
    vec4 b = textureLod(uOceanDisplacement, xz / uPatchSize, max(log2(uSpacing * 2.0 / uOceanTexel), 0.0));
    vec2 sideways = transpose(CASCADE_TURN) * a.gb + b.gb * DETAIL_WEIGHT;
    return vec3(sideways.x, a.r + b.r * DETAIL_WEIGHT, sideways.y);
}

// The surface as it is drawn, which between its vertices is flat: right in front of the lens a centimetre is a lot.
// The triangles are those of Water.BuildGrid.
vec3 meshAt(vec2 xz)
{
    vec2 grid = (xz - uGridOrigin) / uSpacing;
    vec2 cell = floor(grid), f = grid - cell;
    vec2 at = uGridOrigin + cell * uSpacing;
    vec3 first = wavesAt(at), last = wavesAt(at + uSpacing);
    vec3 middle = f.y > f.x ? wavesAt(at + vec2(0.0, uSpacing)) : wavesAt(at + vec2(uSpacing, 0.0));
    float low = min(f.x, f.y), high = max(f.x, f.y);
    return first * (1.0 - high) + middle * (high - low) + last * low;
}

// Height of the surface over a point. The waves also push it sideways, so look for the piece that ended up there.
float surfaceAt(vec2 xz)
{
    if (!uWaves) return uLevel;
    vec2 from = xz;
    vec3 wave = meshAt(from);
    for (int i = 0; i < 5; ++i)
    {
        from = xz - wave.xz;
        wave = meshAt(from);
    }
    return uLevel + wave.y;
}

float linearDepth(float d)
{
    float z = d * 2.0 - 1.0;
    return 2.0 * uNear * uFar / (uFar + uNear - z * (uFar - uNear));
}

void main()
{
    // Where this pixel's ray enters the picture: on the near plane, as the water's surface is cut there too
    vec4 h = uInvViewProj * vec4(vUV * 2.0 - 1.0, -1.0, 1.0);
    vec3 start = h.xyz / h.w;
    vec3 dir = normalize(start - uCameraPos);
    vec2 inside = uWaterRect.zw - abs(start.xz - uWaterRect.xy);

    float surface = surfaceAt(start.xz);
    float under = surface - start.y;
    float pixels = under / max(fwidth(under), 1e-7);        // from the waterline, in pixels: > 0 in the water
    float wet = min(inside.x, inside.y) < 0.0 ? 0.0 : smoothstep(-0.75, 0.75, pixels);

    // The water climbs the lens a little: a dark line, that bends what is next to it
    float thickness = 0.006 * uWaterline / uTexel.y;
    float line = thickness > 0.0 && min(inside.x, inside.y) >= 0.0 ? exp(-pixels * pixels / (thickness * thickness)) : 0.0;
    vec2 uv = vUV;
    if (line > 0.01)
    {
        vec2 across = vec2(dFdx(under), dFdy(under));
        uv += across / max(length(across), 1e-9) * uTexel * line * thickness * sign(pixels);
    }

    // The picture sways, less right at the waterline
    float calm = wet * smoothstep(0.0, 0.08 / uTexel.y, pixels);
    uv += vec2(sin(vUV.y * 21.0 + uTime * 1.7) + 0.5 * sin(vUV.y * 47.0 - uTime * 2.3),
               cos(vUV.x * 17.0 + uTime * 1.3)) * 0.0011 * uDistortion * calm;
    uv = clamp(uv, uTexel * 0.5, 1.0 - uTexel * 0.5);
    vec3 color = texture(uInput, uv).rgb;

    if (wet > 0.0)
    {
        // How far the ray goes through the water: to what it meets, or out of the water's sides or top
        // (the furthest of the pixels around: along an edge, light of what is far behind would shine through the haze)
        vec2 next = 1.0 / vec2(textureSize(uDepth, 0));
        float depth = max(max(texture(uDepth, uv + vec2(next.x, 0.0)).r, texture(uDepth, uv - vec2(next.x, 0.0)).r),
                          max(texture(uDepth, uv + vec2(0.0, next.y)).r, texture(uDepth, uv - vec2(0.0, next.y)).r));
        depth = max(depth, texture(uDepth, uv).r);
        float far = depth < 0.99999 ? linearDepth(depth) / max(dot(dir, uFront), 1e-3) : uFar;
        far = min(far, uFar);
        vec2 toSide = (uWaterRect.zw - sign(dir.xz) * (start.xz - uWaterRect.xy)) / max(abs(dir.xz), 1e-6);
        far = min(far, min(toSide.x, toSide.y));
        if (dir.y > 1e-4) far = min(far, max(uLevel + uCrest - start.y, 0.0) / dir.y);
        far = max(far, 0.0);

        // Light loses its colour on the way down to a point, then on the way to the eye. Both add up along the ray to a
        // plain exponential, so the haze needs no marching.
        vec3 a = uAbsorption;
        float deep = max(under, 0.0);
        vec3 down = exp(-a * uDimming * deep);
        float slope = 1.0 - uDimming * dir.y;                // > 0, as uDimming < 1
        vec3 haze = down * (1.0 - exp(-a * far * slope)) / slope;
        vec3 body = mix(uShallowColor, uDeepColor, 1.0 - exp(-(far + deep) * uDepthColorRate)) * uLight;

        float bottom = max(deep - dir.y * far, 0.0);         // how deep what it meets lies
        vec3 seen = color * exp(-a * (far + uDimming * bottom)) + body * haze;
        color = mix(color, seen, wet);
    }

    color *= 1.0 - 0.55 * line;
    FragColor = vec4(color, 1.0);
}
