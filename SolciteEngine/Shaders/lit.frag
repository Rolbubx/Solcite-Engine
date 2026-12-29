// SOFTWARE_RASTER: the surface comes from the software rasterizer instead of the vertex shader. What only the graphics card
// knows of its own triangles (changes from pixel to pixel, which side shows) goes by the names below
#ifdef SOFTWARE_RASTER
#include "software_surface.glsl"
#else
uniform float uMipBias;   // below 0 while the scene is drawn small, to be scaled up: as sharp textures as at full size
#define SURFACE_TEXTURE(map, uv) texture(map, uv, uMipBias)
#define SURFACE_FRONT gl_FrontFacing
#define SURFACE_POSITION_X dFdx(fs.worldPos)
#define SURFACE_POSITION_Y dFdy(fs.worldPos)
#define SURFACE_INVERSE gl_FragCoord.w
#define SURFACE_INVERSE_SLOPE vec2(dFdx(gl_FragCoord.w), dFdy(gl_FragCoord.w))
in VS_OUT
{
    vec3 worldPos;
    vec3 normal;
    vec3 tangent;
    vec2 uv;
    vec4 color;
    vec3 localPos;     // the model's own coordinates (for custom shaders)
    vec3 objectPos;    // the object's origin in the world
} fs;
flat in ivec2 vDecalMask;          // per object: bit i set = decal i touches it
#endif

out vec4 FragColor;

struct DirLight   { vec3 direction; vec3 color; };

// per frame
uniform vec3 uViewPos;
uniform vec3 uAmbient;

#include "sky_light.glsl"
uniform float uIblSpecular;
uniform bool uHasDirLight;
uniform DirLight uDirLight;

#include "lights.glsl"

uniform bool uShadowsEnabled;
uniform float uShadowBias;
#include "sun_shadow.glsl"

#include "smls_shadow.glsl"
uniform vec4 uHighlight; // a > 0: flat colour override (selection outline)
uniform int uDebugView;  // 0 = final picture, else one of the DebugView values
uniform float uReflection;   // screen-space reflection strength of this surface; below 0 = from metallic and roughness

uniform float uFogDensity;   // per metre
uniform vec3 uFogColor;

#include "cloud_field.glsl"
#include "cloud_shadow.glsl"

// per object
uniform vec4 uColor;       // linear tint, a = opacity
uniform float uShininess;
uniform float uSpecularStrength;
uniform bool uUnlit;
uniform bool uReceiveShadow;
uniform bool uHasDiffuse;
uniform float uAlphaCutoff;   // texture pixels less opaque than this are cut away (leaves, grass, fences)
uniform bool uDepthLaid;      // the depth prepass has cut this surface already
uniform bool uHasSpecular;
uniform bool uHasNormal;
uniform sampler2D uDiffuseMap;
#ifndef TERRAIN_LAYERS
uniform sampler2D uSpecularMap;
uniform sampler2D uNormalMap;
#endif

// reflection probe (a photo of the scene, blurred per roughness level) serving this object
uniform bool uHasProbe;
uniform samplerCube uProbeMap;
uniform vec3 uProbeCenter;
uniform float uProbeRadius;
uniform bool uProbeBox;
uniform vec3 uProbeBoxMin;
uniform vec3 uProbeBoxMax;
uniform float uProbeIntensity;
uniform float uProbeLevels;
uniform float uProbeDiffuse;

// PBR
uniform float uMetallic;
uniform float uRoughness;
uniform vec3 uEmissive;
uniform bool uHasMR;
uniform bool uHasAO;
uniform bool uHasEmissive;
#ifndef TERRAIN_LAYERS
uniform sampler2D uMRMap;        // g = roughness, b = metallic
uniform sampler2D uAoMap;        // r = occlusion
#endif
uniform sampler2D uEmissiveMap;


// Shadow from one cascade; returns 0 (lit) .. 1 (shadowed)
float cascadeShadow(int c, vec3 n, vec3 surface, float facing)
{
    // Normal-offset: look up the shadow from slightly above the surface, so the bias is small and edges do not stair-step
    float texelWorld = uCascadeTexel[c];
    vec3 p = cascadeCoord(c, fs.worldPos + n * texelWorld * 2.5 * (1.0 - facing));

    // uShadowBias scales a bias of a few texels of this cascade (1 x at its default, 0.0025)
    float bias = uShadowBias * 400.0 * texelWorld * mix(1.5, 6.0, 1.0 - facing) / uCascadeDepth[c];
    float soft = softAmount(c);
    float shadow = soft < 1.0 ? cascadeFilter(c, p.xy, p.z - bias) : 0.0;
    if (soft > 0.0)
        shadow = mix(shadow, softFilter(c, p.xy, p.z - bias, cascadeSlope(c, surface), shadowAngle(gl_FragCoord.xy), 32), soft);
    return shadow;
}

float shadowFactor(vec3 n, vec3 lightDir)
{
    float weight;
    int c = sunCascade(fs.worldPos, uShadowSoftness, weight);
    if (c >= SHADOW_CASCADES) return 0.0;
    float facing = clamp(dot(n, lightDir), 0.0, 1.0);
    vec3 surface = normalize(SURFACE_FRONT ? fs.normal : -fs.normal);   // without the normal map: the blur follows the real shape
    float shadow = cascadeShadow(c, n, surface, facing);
    if (weight < 1.0)
        shadow = mix(c + 1 < SHADOW_CASCADES ? cascadeShadow(c + 1, n, surface, facing) : 0.0, shadow, weight);
    return shadow;
}

// ---- rain on surfaces ----------------------------------------------------------------------------
uniform float uWetness;      // 0..1, surfaces darken, get glossy and form puddles
uniform float uRainAmount;   // 0..1, how many drops hit the puddles
uniform float uWeatherTime;
uniform float uFogReflect;      // fog density per metre, for fogging the mirrored image
uniform bool uPuddleMirror;
uniform sampler2D uPuddleReflection;
uniform vec2 uScreenSize;
uniform float uPuddleLevel;

// Dry under a roof (not on GPUs without a texture unit left for the map)
#ifdef RAIN_MAP_IN_LIT
#include "rain_map.glsl"
#else
float rainReaches(vec3 p) { return 1.0; }
float rainReachesSoft(vec3 p) { return 1.0; }
#endif

// Puddle objects placed in the scene
uniform int uPlacedCount;
uniform vec4 uPlacedCenter[16];   // xyz = middle, w = how far up and down it reaches
uniform vec4 uPlacedShape[16];    // xy = radii, zw = direction of its X axis
uniform vec4 uPlacedLook[16];     // x = reflection, y = how ragged the shore is

// Decals: images projected into the box of a Decal object (Renderer.CollectDecals fills the block)
#define MAX_DECALS 64
struct DecalData
{
    vec4 toBoxX, toBoxY, toBoxZ;   // world -> box (-0.5..0.5 inside): box = vec3(dot(toBoxX, p), dot(toBoxY, p), dot(toBoxZ, p))
    vec4 color;                    // rgb = linear tint, a = opacity
    vec4 maps;                     // x = colour layer, y = normal layer (-1 = none), z = normal strength, w = cos(angle limit)
    vec4 look;                     // x = roughness, y = metallic, z = material strength, w = glow
};
layout(std140) uniform DecalBlock { DecalData uDecals[MAX_DECALS]; };
uniform sampler2DArray uDecalMaps; // every decal image, one per layer (colour layers hold sRGB values)

float rainHash(vec2 p)
{
    p = fract(p * vec2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return fract(p.x * p.y);
}

float valueNoise(vec2 p)
{
    vec2 i = floor(p), f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(rainHash(i), rainHash(i + vec2(1.0, 0.0)), f.x),
               mix(rainHash(i + vec2(0.0, 1.0)), rainHash(i + vec2(1.0, 1.0)), f.x), f.y);
}

float puddleNoise(vec2 p)
{
    // Mostly broad, rounded blobs (real puddles fill dips in the ground) with only a little fine wobble on the shore
    return valueNoise(p * 0.32) * 0.72 + valueNoise(p * 0.9 + 11.0) * 0.2 + valueNoise(p * 2.6 + 5.0) * 0.08;
}

// Slope (dh/dx, dh/dz) of the expanding rings that falling drops leave on a flat water surface.
// rate = fraction of the ground cells that get drops (0..1).
vec2 rainRipples(vec2 p, float t, float rate)
{
    const float CELL = 0.55;
    vec2 id = floor(p / CELL);
    vec2 slope = vec2(0.0);
    for (int j = -1; j <= 1; ++j)
        for (int i = -1; i <= 1; ++i)
        {
            vec2 c = id + vec2(float(i), float(j));
            if (rainHash(c) > rate) continue;
            float period = 0.8 + 0.7 * rainHash(c + 7.1);
            float age = fract(t / period + rainHash(c + 3.3)) * period;       // seconds since the drop hit
            vec2 centre = (c + vec2(rainHash(c + 1.7), rainHash(c + 9.2))) * CELL;
            vec2 d = p - centre;
            float dist = length(d);
            // Capillary waves outrun the gravity waves: a sharp, tightly packed ring leads, a softer one trails
            float x1 = dist - age * 0.75;
            float x2 = dist - age * 0.48;
            float fade = exp(-age * 3.5) * smoothstep(0.0, 0.03, age);
            float w1 = exp(-x1 * x1 * 1800.0) * cos(x1 * 95.0);
            float w2 = exp(-x2 * x2 * 500.0) * cos(x2 * 55.0) * 0.55;
            slope += d / max(dist, 1e-4) * (w1 + w2) * fade;
        }
    return slope * 0.7;
}

// Cook-Torrance: GGX distribution, Smith visibility, Schlick Fresnel. The light colours of this engine already include
// the 1/pi of the diffuse term, so the specular lobe is scaled by pi to match.
vec3 pbrLight(vec3 n, vec3 v, vec3 l, vec3 lightColor, vec3 diffuseColor, vec3 f0, float rough, float specFade)
{
    float nl = max(dot(n, l), 0.0);
    if (nl <= 0.0) return vec3(0.0);
    vec3 h = normalize(l + v);
    float nh = max(dot(n, h), 0.0);
    float nv = max(dot(n, v), 1e-3);
    float vh = max(dot(v, h), 0.0);

    float a = max(rough * rough, 0.0025);
    float a2 = a * a;
    float d = nh * nh * (a2 - 1.0) + 1.0;
    float D = a2 / (3.14159265 * d * d);

    float k = (rough + 1.0) * (rough + 1.0) / 8.0;
    float G = (nl / (nl * (1.0 - k) + k)) * (nv / (nv * (1.0 - k) + k));

    vec3 F = f0 + (vec3(1.0) - f0) * pow(1.0 - vh, 5.0);
    vec3 spec = 3.14159265 * D * G * F / (4.0 * nv) * specFade;
    return lightColor * (diffuseColor * nl + spec);
}

// ---- caustics: the light that waves focus onto everything under the water -----------------------------
#define MAX_CAUSTIC_WATERS 4
uniform int uCausticCount;
uniform vec4 uCausticWater[MAX_CAUSTIC_WATERS];   // centre x, z, half width, half depth
uniform vec4 uCausticInfo[MAX_CAUSTIC_WATERS];    // level, water time, strength, wave length

vec2 cstHash(vec2 p)
{
    p = vec2(dot(p, vec2(127.1, 311.7)), dot(p, vec2(269.5, 183.3)));
    return fract(sin(p) * 43758.5453);
}

// Bright where two cells meet: one layer of drifting, wobbling cells (the network of light lines under waves).
float cstLayer(vec2 q, float t)
{
    vec2 cell = floor(q), f = fract(q);
    float d1 = 8.0, d2 = 8.0;
    for (int j = -1; j <= 1; ++j)
    for (int i = -1; i <= 1; ++i)
    {
        vec2 g = vec2(float(i), float(j));
        vec2 o = 0.5 + 0.42 * sin(t * 0.9 + 6.2831 * cstHash(cell + g));
        vec2 r = g + o - f;
        float d = dot(r, r);
        if (d < d1) { d2 = d1; d1 = d; } else if (d < d2) { d2 = d; }
    }
    return exp(-(sqrt(d2) - sqrt(d1)) * 9.0);
}

// Extra sunlight on a point under one of the waters (0 when it is above or outside every water).
float causticLight(vec3 p)
{
    float light = 0.0;
    for (int i = 0; i < uCausticCount; ++i)
    {
        vec4 rect = uCausticWater[i], info = uCausticInfo[i];
        float depth = info.x - p.y;
        if (depth <= 0.0 || info.z <= 0.0) continue;
        vec2 inside = rect.zw - abs(p.xz - rect.xy);
        if (min(inside.x, inside.y) < 0.0) continue;

        float t = info.y;
        vec2 q = p.xz / (0.6 + info.w * 0.25);          // cells about the size of the small waves
        float a = cstLayer(q + vec2(t * 0.11, -t * 0.07), t);
        float b = cstLayer(q * 1.37 + vec2(-t * 0.09, t * 0.13) + 3.7, t * 1.2);
        float pattern = pow(a * 0.65 + b * 0.65, 2.2);
        // Strongest just under the surface (fading in over the first few cm), dimmer with depth, gone at the shore edge.
        float fade = smoothstep(0.0, 0.12, depth) * exp(-depth * 0.35) * smoothstep(0.0, 0.5, min(inside.x, inside.y));
        light += pattern * fade * info.z * 0.9;
    }
    return light;
}

// How wet the shore is at p: fully just above the water, drying out up to the wet band's height (x of uShoreWet),
// with an uneven upper edge like the line the last big wave reached
uniform vec4 uShoreWet[MAX_CAUSTIC_WATERS];

float shoreWetness(vec3 p)
{
    float wet = 0.0;
    for (int i = 0; i < uCausticCount; ++i)
    {
        float band = uShoreWet[i].x;
        if (band <= 0.0) continue;
        vec4 rect = uCausticWater[i];
        vec2 inside = rect.zw - abs(p.xz - rect.xy);
        if (min(inside.x, inside.y) < 0.0) continue;
        float above = p.y - uCausticInfo[i].x;
        float edge = band * (0.75 + 0.25 * sin(p.x * 0.9 + sin(p.z * 0.7) * 2.0) * sin(p.z * 0.53 + p.x * 0.21));
        wet = max(wet, (1.0 - smoothstep(edge * 0.6, edge, above)) * step(-0.5, above));
    }
    return wet;
}

// A normal map's direction in tangent space. Z is rebuilt: compressed normal maps (BC5) only hold X and Y.
vec3 tangentNormal(sampler2D map, vec2 uv)
{
    vec2 xy = SURFACE_TEXTURE(map, uv).rg * 2.0 - 1.0;
    return vec3(xy, sqrt(max(1.0 - dot(xy, xy), 0.0)));
}

//@USER_DECLARATIONS@

#ifdef TERRAIN_LAYERS
// ---- a terrain's painted textures (Core/Terrain.Layers.cs) ----------------------------------------
uniform sampler2DArray uTerrainWeights;   // one texel per grid point, four layers to a slice
uniform sampler2DArray uTerrainImages;    // one slice per layer
uniform int uTerrainLayerCount;
uniform vec2 uTerrainSize;
uniform float uTerrainCells;
uniform float uTerrainTiling[8];          // copies per metre

// The ground colour here: the painted colour, covered by the textures as much as their weights say. Laid flat on the
// world, and from the sides where the ground is steep, so that cliffs are not stretched.
vec3 terrainColor(vec3 paint)
{
    vec2 at = (fs.localPos.xz / uTerrainSize + 0.5) * uTerrainCells;
    vec2 uv = (at + 0.5) / (uTerrainCells + 1.0);
    vec4 first = texture(uTerrainWeights, vec3(uv, 0.0)), second = texture(uTerrainWeights, vec3(uv, 1.0));

    vec3 side = pow(abs(normalize(fs.normal)), vec3(8.0));
    side /= side.x + side.y + side.z;
    float bias = exp2(uMipBias);
    vec3 p = fs.worldPos, dx = SURFACE_POSITION_X * bias, dy = SURFACE_POSITION_Y * bias;

    vec3 sum = vec3(0.0);
    float total = 0.0;
    for (int i = 0; i < uTerrainLayerCount; ++i)
    {
        float w = i < 4 ? first[i] : second[i - 4];
        if (w <= 0.002) continue;
        float tiling = uTerrainTiling[i], layer = float(i);
        vec3 texel = vec3(0.0);
        if (side.y > 0.02) texel += side.y * textureGrad(uTerrainImages, vec3(p.xz * tiling, layer), dx.xz * tiling, dy.xz * tiling).rgb;
        if (side.x > 0.02) texel += side.x * textureGrad(uTerrainImages, vec3(p.zy * tiling, layer), dx.zy * tiling, dy.zy * tiling).rgb;
        if (side.z > 0.02) texel += side.z * textureGrad(uTerrainImages, vec3(p.xy * tiling, layer), dx.xy * tiling, dy.xy * tiling).rgb;
        sum += w * texel / (step(0.02, side.x) * side.x + step(0.02, side.y) * side.y + step(0.02, side.z) * side.z);
        total += w;
    }
    // Broad light and dark patches, so that the repeats do not show from far away
    sum *= 0.86 + 0.28 * valueNoise(p.xz * 0.11);
    // Rounding can make the weights add up to a little over 1
    return total > 1.0 ? sum / total : paint * (1.0 - total) + sum;
}
#endif

#include "gi_probes.glsl"
#include "gi_detail.glsl"

void main()
{
#ifdef SOFTWARE_RASTER
    if (!softwareSurface()) discard;
#endif
#ifdef TERRAIN_LAYERS
    vec4 base = uColor * vec4(terrainColor(fs.color.rgb), fs.color.a);
#else
    vec4 base = vec4(uColor.rgb, uColor.a) * vec4(fs.color.rgb, fs.color.a);
#endif
    if (uHasDiffuse)
    {
        vec4 texel = SURFACE_TEXTURE(uDiffuseMap, fs.uv);
        // After the depth prepass, the depth test does the cutting. The slightly looser test here only keeps apart two surfaces in one
        // place: with the same one, a rounding between the two passes would leave a hole
        if (texel.a < (uDepthLaid ? uAlphaCutoff * 0.9 : uAlphaCutoff)) discard;
        // Edge of a cutout: the colour is blended with that of the see-through pixels (often dark, which draws an
        // outline). Keep the shape, but take the colour a few texels further inside the opaque area.
        if (uAlphaCutoff > 0.05 && texel.a < 0.98)
        {
            vec2 px = 1.0 / vec2(textureSize(uDiffuseMap, 0));
            vec2 inward = vec2(SURFACE_TEXTURE(uDiffuseMap, fs.uv + vec2(px.x, 0.0)).a - SURFACE_TEXTURE(uDiffuseMap, fs.uv - vec2(px.x, 0.0)).a,
                               SURFACE_TEXTURE(uDiffuseMap, fs.uv + vec2(0.0, px.y)).a - SURFACE_TEXTURE(uDiffuseMap, fs.uv - vec2(0.0, px.y)).a);
            if (dot(inward, inward) > 1e-6)
                texel.rgb = SURFACE_TEXTURE(uDiffuseMap, fs.uv + normalize(inward) * px * 3.0).rgb;
        }
        base *= texel;
    }

    if (uHighlight.a > 0.0)
    {
        FragColor = vec4(uHighlight.rgb, 1.0);
        return;
    }

    if (uUnlit)
    {
        FragColor = uDebugView >= 9 ? vec4(0.0, 0.0, 0.0, base.a) : uDebugView > 0 ? vec4(pow(base.rgb, vec3(1.0 / 2.2)), base.a) : base;
        return;
    }

    vec3 albedo = base.rgb;
    vec3 n = normalize(fs.normal);
    if (!SURFACE_FRONT) n = -n;
#ifndef TERRAIN_LAYERS
    if (uHasNormal)
    {
        vec3 t = normalize(fs.tangent - n * dot(n, fs.tangent));
        vec3 b = cross(n, t);
        vec3 tn = tangentNormal(uNormalMap, fs.uv);
        n = normalize(mat3(t, b, n) * tn);
    }
#endif

    vec3 v = normalize(uViewPos - fs.worldPos);
#ifdef TERRAIN_LAYERS
    vec3 specColor = vec3(uSpecularStrength);
#else
    vec3 specColor = (uHasSpecular ? SURFACE_TEXTURE(uSpecularMap, fs.uv).rgb : vec3(1.0)) * uSpecularStrength;
#endif

    // Custom shaders (.shader files) fill these in; the plain lit shader leaves them at their defaults
    vec3 userEmission = vec3(0.0);
    float userShin = uShininess;
    float userSpec = 1.0;
    float userAlpha = 1.0;   // below 0.5 a custom shader cuts the pixel away
    //@USER_CALL@
    specColor *= userSpec;

    // Decals: blended into the surface before lighting, so they take the light, shadows and reflections of what they
    // lie on. Only the decals whose box touches this object are tried (vDecalMask), lowest order first.
    float decalAmount = 0.0, decalRoughSum = 0.0, decalMetalSum = 0.0;
    if (vDecalMask != ivec2(0))
    {
        vec3 dpdx = SURFACE_POSITION_X, dpdy = SURFACE_POSITION_Y;   // outside the loop: derivatives need uniform flow
        vec3 surface = normalize(fs.normal);
        if (!SURFACE_FRONT) surface = -surface;
        vec4 wp = vec4(fs.worldPos, 1.0);
        for (int word = 0; word < 2; ++word)
        {
            int bits = word == 0 ? vDecalMask.x : vDecalMask.y;
            while (bits != 0)
            {
                int i = findLSB(bits) + word * 32;
                bits &= bits - 1;
                vec3 p = vec3(dot(uDecals[i].toBoxX, wp), dot(uDecals[i].toBoxY, wp), dot(uDecals[i].toBoxZ, wp));
                if (any(greaterThan(abs(p), vec3(0.5)))) continue;

                // Fade on surfaces turned away from the projection, and towards the top and bottom of the box
                vec4 maps = uDecals[i].maps;
                float facing = dot(surface, normalize(uDecals[i].toBoxY.xyz));
                float fade = smoothstep(maps.w, min(maps.w + 0.15, 1.0001), facing) * (1.0 - smoothstep(0.4, 0.5, abs(p.y)));
                if (fade <= 0.0) continue;

                // Width along the box's X, height along its -Z; mip level from the world position's own derivatives
                vec2 uv = vec2(p.x + 0.5, 0.5 - p.z);
                vec2 gx = vec2(dot(uDecals[i].toBoxX.xyz, dpdx), -dot(uDecals[i].toBoxZ.xyz, dpdx));
                vec2 gy = vec2(dot(uDecals[i].toBoxX.xyz, dpdy), -dot(uDecals[i].toBoxZ.xyz, dpdy));
                vec4 c;
                if (maps.x >= 0.0)
                {
                    c = textureGrad(uDecalMaps, vec3(uv, maps.x), gx, gy);
                    c.rgb = pow(c.rgb, vec3(2.2));   // colour layers hold sRGB values
                }
                else
                {
                    vec2 edge = smoothstep(vec2(0.0), vec2(0.04), min(uv, 1.0 - uv));   // no image: a soft-edged rectangle
                    c = vec4(1.0, 1.0, 1.0, edge.x * edge.y);
                }
                float mask = c.a * fade;
                if (mask <= 0.002) continue;

                vec4 tint = uDecals[i].color;
                float cover = clamp(mask * tint.a, 0.0, 1.0);
                albedo = mix(albedo, c.rgb * tint.rgb, cover);
                userEmission += c.rgb * tint.rgb * uDecals[i].look.w * cover;

                if (maps.y >= 0.0 && maps.z > 0.0)
                {
                    // The decal's relief, in a frame lying on the surface with its X along the image's width
                    vec3 tn = textureGrad(uDecalMaps, vec3(uv, maps.y), gx, gy).rgb * 2.0 - 1.0;
                    tn = vec3(tn.xy * maps.z, tn.z);
                    vec3 t = uDecals[i].toBoxX.xyz - n * dot(n, uDecals[i].toBoxX.xyz);
                    if (dot(t, t) < 1e-10) t = cross(uDecals[i].toBoxZ.xyz, n);
                    t = normalize(t);
                    n = normalize(mix(n, normalize(mat3(t, cross(n, t), n) * tn), mask));
                }

                float m = clamp(mask * uDecals[i].look.z, 0.0, 1.0);
                decalRoughSum = decalRoughSum * (1.0 - m) + uDecals[i].look.x * m;
                decalMetalSum = decalMetalSum * (1.0 - m) + uDecals[i].look.y * m;
                decalAmount = decalAmount * (1.0 - m) + m;
            }
        }
    }

    if (uDebugView == 6) { albedo = vec3(0.5); specColor = vec3(0.0); userEmission = vec3(0.0); }
    float debugShadow = 0.0;

    // Wet surfaces: darker, glossier, with rippling puddles on flat ground
    float puddle = 0.0, puddleDepth = 0.0, wetAmt = 0.0, shin = userShin;
    if (uWetness > 0.001)
    {
        vec3 ng = normalize(fs.normal);
        if (!SURFACE_FRONT) ng = -ng;
        float flatness = smoothstep(0.85, 0.97, ng.y);
        float open = rainReachesSoft(fs.worldPos + ng * 0.15);   // off the surface: a wall under open sky stays wet
        float pn = puddleNoise(fs.worldPos.xz);
        float level = 0.62 - 0.3 * uWetness;                       // puddles spread as it keeps raining
        // The shoreline is exactly one pixel wide however close or far you are (fwidth), so it never looks soft
#ifdef SOFTWARE_RASTER
        float change = abs(puddleNoise((fs.worldPos + SURFACE_POSITION_X).xz) - pn) + abs(puddleNoise((fs.worldPos + SURFACE_POSITION_Y).xz) - pn);
#else
        float change = fwidth(pn);
#endif
        float edge = change * 1.1 + 0.0005;
        puddle = smoothstep(level - edge, level + edge, pn) * flatness * smoothstep(0.08, 0.5, uWetness) * open;   // they shrink and vanish as the ground dries
        // How deep the water is: nothing at the shore, full in the middle of the puddle (a dip fills from the bottom)
        puddleDepth = smoothstep(level, level + 0.14, pn) * puddle;
        float rim = smoothstep(level - 0.16, level, pn) * (1.0 - puddle) * flatness;               // damp ground that fades out round each puddle
        wetAmt = max(uWetness * (1.0 - puddle), rim * uWetness) * open;

        // Wet ground is darker; the ground under deeper water darker still (more water, more absorbed light)
        albedo *= (1.0 - 0.4 * wetAmt) * mix(1.0, mix(0.62, 0.38, puddleDepth), puddle);
        if (puddle > 0.0)
        {
            vec2 slope = rainRipples(fs.worldPos.xz, uWeatherTime, uRainAmount);
        n = normalize(mix(n, normalize(vec3(-slope.x * 1.6, 1.0, -slope.y * 1.6)), puddle));
        }
        shin = mix(userShin, 400.0, clamp(wetAmt * 0.8 + puddle, 0.0, 1.0));
        specColor = mix(specColor * (1.0 + 2.0 * wetAmt), vec3(1.5), puddle);
    }

    // Placed puddles: water wherever a Puddle object meets ground that is flat enough to hold it
    float placed = 0.0, placedDeep = 0.0, placedDamp = 0.0, placedMirror = 0.0;
    if (uPlacedCount > 0)
    {
        vec3 up = normalize(fs.normal);
        if (!SURFACE_FRONT) up = -up;
        float flatness = smoothstep(0.85, 0.97, up.y);
        float wobble = puddleNoise(fs.worldPos.xz * 6.0) - 0.5;
        float pixel = length(abs(SURFACE_POSITION_X.xz) + abs(SURFACE_POSITION_Y.xz));   // outside the loop: derivatives need uniform flow
        for (int i = 0; i < uPlacedCount; ++i)
        {
            if (abs(fs.worldPos.y - uPlacedCenter[i].y) > uPlacedCenter[i].w) continue;
            vec2 rel = fs.worldPos.xz - uPlacedCenter[i].xz;
            vec2 side = uPlacedShape[i].zw;
            vec2 local = vec2(dot(rel, side), dot(rel, vec2(-side.y, side.x)));
            float d = length(local / uPlacedShape[i].xy) + wobble * uPlacedLook[i].y;
            float edge = pixel / min(uPlacedShape[i].x, uPlacedShape[i].y) + 0.002;
            float water = (1.0 - smoothstep(1.0 - edge, 1.0 + edge, d)) * flatness;
            if (water > placed) { placed = water; placedMirror = uPlacedLook[i].x; }
            placedDeep = max(placedDeep, (1.0 - smoothstep(0.45, 1.0, d)) * flatness);
            placedDamp = max(placedDamp, (1.0 - smoothstep(1.0, 1.25, d)) * flatness);
        }
    }
    if (placedDamp > 0.0)
    {
        float damp = placedDamp * (1.0 - max(puddle, placed));
        albedo *= (1.0 - 0.4 * damp) * mix(1.0, mix(0.62, 0.38, placedDeep), max(placed - puddle, 0.0));
        vec2 slope = rainRipples(fs.worldPos.xz, uWeatherTime, uRainAmount * rainReaches(fs.worldPos + vec3(0.0, 0.15, 0.0)));
        n = normalize(mix(n, normalize(vec3(-slope.x * 1.6, 1.0, -slope.y * 1.6)), placed));
        shin = mix(shin, 400.0, clamp(damp * 0.8 + placed, 0.0, 1.0));
        specColor = mix(specColor * (1.0 + 2.0 * damp), vec3(1.5), placed);
        wetAmt = max(wetAmt * (1.0 - placed), damp);
        puddleDepth = max(puddleDepth, placedDeep * placed);
        puddle = max(puddle, placed);
    }

    // Wet sand: the band of shore the waves keep wet is darker and glossy
    float shoreWet = shoreWetness(fs.worldPos);
    if (shoreWet > 0.001)
    {
        albedo *= 1.0 - 0.3 * shoreWet;
        shin = mix(shin, 260.0, shoreWet * 0.8);
        specColor *= 1.0 + 2.5 * shoreWet;
    }

    // Foliage: a texture with holes in it (its smallest mip is the average opacity) lets light through its leaves
    bool foliage = uHasDiffuse && textureLod(uDiffuseMap, vec2(0.5), 16.0).a < 0.9;

    // PBR inputs: metallic and roughness (scaled by the glTF map), reflectance at normal incidence, occlusion
#ifdef TERRAIN_LAYERS
    vec4 mr = vec4(1.0);
#else
    vec4 mr = uHasMR ? SURFACE_TEXTURE(uMRMap, fs.uv) : vec4(1.0);
#endif
    float metallic = uDebugView == 6 ? 0.0 : clamp(uMetallic * mr.b, 0.0, 1.0);
    float rough = clamp(uRoughness * mr.g, 0.0, 1.0);
    if (decalAmount > 0.0 && uDebugView != 6)
    {
        // The decals' own material over the surface's (before rain makes it glossier)
        rough = mix(rough, decalRoughSum / decalAmount, decalAmount);
        metallic = mix(metallic, decalMetalSum / decalAmount, decalAmount);
    }
    rough *= sqrt((userShin + 2.0) / (shin + 2.0));   // wet surfaces get glossier
    rough = clamp(rough, 0.03, 1.0);
#ifdef TERRAIN_LAYERS
    float occlusion = 1.0;
#else
    float occlusion = uHasAO ? SURFACE_TEXTURE(uAoMap, fs.uv).r : 1.0;
#endif
    vec3 f0 = mix(clamp(specColor * 0.08, 0.0, 0.3), albedo, metallic);
    vec3 diffuseColor = albedo * (1.0 - metallic);

    // How much this pixel belongs to the probe: full inside, fading out towards the edge of its range
    float probeWeight = uHasProbe ? 1.0 - smoothstep(0.6, 1.0, length(fs.worldPos - uProbeCenter) / uProbeRadius) : 0.0;

    vec3 skyDiffuse = uIbl ? shLight(n, vec3(1.0, 0.6666667, 0.25)) * uIblDiffuse : uAmbient;
    vec3 ambientDiffuse = skyDiffuse;
    ambientDiffuse = giDetailed(giAmbient(ambientDiffuse, fs.worldPos, n), n, fs.worldPos);
    // How much of the sky's light gets here, going by what the probes and the detail left of it: walls hide its reflection too
    const vec3 LUMA = vec3(0.2126, 0.7152, 0.0722);
    float skyShare = uGi ? clamp(dot(ambientDiffuse, LUMA) / max(dot(skyDiffuse, LUMA), 1e-4), 0.0, 1.0) : 1.0;
    if (uHasProbe && uProbeDiffuse > 0.0)
        ambientDiffuse = mix(ambientDiffuse, textureLod(uProbeMap, n, uProbeLevels).rgb * uProbeIntensity, probeWeight * uProbeDiffuse);
    vec3 result = ambientDiffuse * diffuseColor * occlusion * (foliage ? 2.2 : 1.0);

    if (uHasDirLight)
    {
        vec3 l = normalize(-uDirLight.direction);
        float shadow = (uShadowsEnabled && uReceiveShadow && uCloudStorm < 0.97) ? shadowFactor(n, l) * (1.0 - uCloudStorm) : 0.0;   // no hard shadows under an overcast sky
        float sunSpec = pow(1.0 - uCloudStorm, 2.0);   // an overcast sky leaves no sun glints
        float clouds = uCloudShadows ? cloudShadowFactor(fs.worldPos, l) : 1.0;
        debugShadow = 1.0 - (1.0 - shadow) * clouds;
        result += (1.0 - shadow) * clouds * pbrLight(n, v, l, uDirLight.color, diffuseColor, f0, rough, sunSpec);
        // Sun through and between the leaves: both sides get some, even inside the crown's own shadow
        if (foliage) result += clouds * uDirLight.color * diffuseColor * 0.45 * mix(1.0, 0.5, shadow);
        result += (1.0 - shadow) * clouds * uDirLight.color * albedo * max(dot(n, l), 0.0) * causticLight(fs.worldPos);
    }

    // Point and spot lights: walks the tree, skipping every branch whose box this point is outside of
    for (int i = 0; i < uLightTexels;)
    {
        vec4 a = lightTexel(i), b = lightTexel(i + 1);
        if (b.w < 0.0)
        {
            bool inside = all(greaterThanEqual(fs.worldPos, a.xyz)) && all(lessThanEqual(fs.worldPos, b.xyz));
            i = inside ? i + 2 : int(a.w);
            continue;
        }

        int light = i;
        i += b.w < 0.5 ? 2 : b.w < 1.5 ? 4 : b.w < 2.75 ? 8 : 5;   // 3 + side: a point light with shadows
        vec3 toLight = a.xyz - fs.worldPos;
        float dist = length(toLight);
        if (dist >= a.w) continue;
        vec3 l = toLight / max(dist, 1e-5);
        float att = rangeAttenuation(dist, a.w);
        if (b.w > 0.5 && b.w < 2.75)
        {
            vec4 axis = lightTexel(light + 2);    // direction, cos outer
            vec4 cone = lightTexel(light + 3);    // cos inner, shadow tile, tan of half the shadow's field of view
            att *= clamp((dot(l, -axis.xyz) - axis.w) / max(cone.x - axis.w, 1e-4), 0.0, 1.0);
            if (att <= 0.0) continue;
            if (b.w > 1.5 && uReceiveShadow)
            {
                mat4 lightSpace = mat4(lightTexel(light + 4), lightTexel(light + 5), lightTexel(light + 6), lightTexel(light + 7));
                att *= 1.0 - spotShadow(lightSpace, cone.yz, b.w - 2.0, cone.w, a.w, fs.worldPos, n, l);
            }
        }
        else if (b.w > 2.75 && uReceiveShadow)
            att *= 1.0 - pointShadow(light + 2, b.w - 3.0, a.xyz, a.w, fs.worldPos, n, l);
        result += att * pbrLight(n, v, l, b.rgb, diffuseColor, f0, rough, 1.0);
    }

    // The surroundings reflected on the surface: the sky's light (harmonics) or the flat ambient; sharp when glossy, soft when rough
    {
        vec3 r = reflect(-v, n);
        vec3 skyLight;
        float specAmount = 1.0;
        if (uIbl)
        {
            vec3 sharp = shLight(r, vec3(1.0, 0.9, 0.55));
            vec3 soft = shLight(r, vec3(1.0, 0.6666667, 0.25));
            skyLight = mix(sharp, soft, smoothstep(0.1, 0.6, rough));
            specAmount = uIblSpecular;
        }
        else
        {
            skyLight = uAmbient * 1.5;
        }
        skyLight *= skyShare;
        if (uHasProbe)
        {
            // The probe's photo of the surroundings, looked up at the blur level of this roughness. The photo was taken from
            // the probe, so the direction is bent to where the reflected ray hits the box around it (the reflection then
            // sticks to the walls instead of floating at infinity).
            vec3 dir = r;
            if (uProbeBox)
            {
                vec3 first = (uProbeBoxMax - fs.worldPos) / r;
                vec3 second = (uProbeBoxMin - fs.worldPos) / r;
                vec3 furthest = max(first, second);
                float hit = min(min(furthest.x, furthest.y), furthest.z);
                if (hit > 0.0) dir = fs.worldPos + r * hit - uProbeCenter;
            }
            vec3 probeLight = textureLod(uProbeMap, dir, rough * uProbeLevels).rgb * uProbeIntensity;
            skyLight = mix(skyLight, probeLight, probeWeight);
            specAmount = mix(specAmount, 1.0, probeWeight);
        }
        float ndv = clamp(dot(n, v), 0.0, 1.0);
        vec3 fres = f0 + (max(vec3(1.0 - rough), f0) - f0) * pow(1.0 - ndv, 5.0);
        result += skyLight * fres * specAmount * occlusion * (1.0 - 0.5 * rough);
    }

    if (uWetness > 0.001 || puddle > 0.0)
    {
        // Water films mirror the sky: bright fog colour at the horizon, darker overhead, so ripples are visible
        // Water reflects only about 2% looking straight down and nearly everything at a grazing angle (Schlick's Fresnel)
        float fresnel = 0.02 + 0.98 * pow(1.0 - max(dot(n, v), 0.0), 5.0);
        vec3 r = reflect(-v, n);
        vec3 skyRefl = mix(max(uFogColor, uAmbient * 2.0), uAmbient * 1.6, smoothstep(0.0, 0.7, r.y));
        if (uPuddleMirror)
        {
            // The real mirrored scene, bent by the ripples; only valid for puddles at the mirror height
            vec2 muv = gl_FragCoord.xy / uScreenSize + n.xz * 0.035;
            vec3 mirror = texture(uPuddleReflection, clamp(muv, vec2(0.002), vec2(0.998))).rgb;
            mirror = mix(mirror, uFogColor, 1.0 - exp(-uFogReflect * 60.0));   // the mirror image is not fogged
            float valid = 1.0 - smoothstep(0.04, 0.2, abs(fs.worldPos.y - uPuddleLevel));
            skyRefl = mix(skyRefl, mirror, valid);
        }
        // The thin film at the shore reflects less than the deep middle; the ground shows through it
        float film = mix(0.55, 1.0, smoothstep(0.0, 0.35, puddleDepth));
        result = mix(result, skyRefl, clamp(fresnel * puddle * film, 0.0, 1.0));
        result += skyRefl * fresnel * wetAmt * 0.25;
    }

    if (uDebugView > 0)
    {
        vec3 c = vec3(0.75);   // 2: wireframe
        if (uDebugView == 1) c = vec3(0.15 + 0.65 * abs(dot(normalize(fs.normal), normalize(uViewPos - fs.worldPos))));
        else if (uDebugView == 3) c = pow(base.rgb, vec3(1.0 / 2.2));
        else if (uDebugView == 4) c = n * 0.5 + 0.5;
        else if (uDebugView == 5) c = vec3(log(1.0 + length(uViewPos - fs.worldPos)) / log(501.0));
        else if (uDebugView == 6) c = pow(result / (1.0 + result), vec3(1.0 / 2.2));
        else if (uDebugView == 7) c = vec3(1.0 - debugShadow);
        else if (uDebugView >= 9) c = pow(ambientDiffuse * occlusion / (1.0 + ambientDiffuse * occlusion), vec3(1.0 / 2.2));   // 9: indirect light, 10: with the probes
        FragColor = vec4(c, base.a);
        return;
    }

    if (uFogDensity > 0.0)
    {
        // Height fog: thicker near the ground
        float dist = length(uViewPos - fs.worldPos);
        float density = uFogDensity * exp(-0.02 * max(fs.worldPos.y, 0.0));
        result = mix(result, uFogColor, 1.0 - exp(-dist * density));
    }

    vec3 emissive = uEmissive * (uHasEmissive ? SURFACE_TEXTURE(uEmissiveMap, fs.uv).rgb : vec3(1.0));
    result += userEmission + emissive;

    // Screen-space reflections read this back from the HDR image's alpha: 1 - how mirror-like this surface is
    // (smooth and metallic = high). Alpha 1 (every other shader, blended objects) means "no screen-space reflection".
    float smoothness = 1.0 - rough;
    float mirrorness = uReflection >= 0.0 ? clamp(uReflection, 0.0, 1.0) : smoothness * smoothness * mix(0.2, 1.0, metallic);
    mirrorness = mix(mirrorness, placedMirror, placed);   // the water's own setting wins over the ground's
    FragColor = vec4(result, base.a >= 0.999 ? 1.0 - mirrorness : base.a);
}
