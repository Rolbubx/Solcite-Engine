// Proprietary (SAOS). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
// SAOS: what lit.frag gets from the graphics card for a triangle it drew, worked out for the triangle the software
// rasterizer found at this pixel (SoftwareRasterizer.cs, cluster_raster.comp).
struct Surface
{
    vec3 worldPos;
    vec3 normal;
    vec3 tangent;
    vec2 uv;
    vec4 color;
    vec3 localPos;
    vec3 objectPos;
};
Surface fs;
ivec2 vDecalMask;
bool softwareFront;
float softwareInverse;              // one over the depth
vec2 softwareInverseSlope;
vec2 softwareUvX, softwareUvY;      // changes from this pixel to the next
vec3 softwarePositionX, softwarePositionY;

layout(std430, binding = 0) readonly buffer Records { uvec4 records[]; };
struct Copy { mat4 model; vec4 normal[3]; };       // normal[0].w and normal[1].w = the decals' mask
layout(std430, binding = 1) readonly buffer Copies { Copy copies[]; };
layout(std430, binding = 2) readonly buffer Vertices { uint vertexData[]; };
layout(std430, binding = 3) readonly buffer Indices { uint indexData[]; };
layout(r32ui, binding = 0) uniform readonly uimage2D uTriangles;
layout(r32ui, binding = 1) uniform readonly uimage2D uDepths;

flat in int vLayer;
uniform mat4 uModel;
uniform mat3 uNormalMatrix;
uniform ivec2 uDecalMask;
uniform bool uInstanced;
uniform vec2 uUvScale;
uniform mat4 uView;
uniform mat4 uProjection;

uniform int uRecordFirst;
uniform int uRecordRoom;
uniform bool uPacked;
uniform vec2 uSoftwareScreen;
uniform ivec2 uGrid;
uniform int uSamples;
uniform ivec2 uPlaces[8];
uniform vec2 uSoftwareRange;        // near, far
uniform float uPixelAngle;          // the size of a pixel at a distance of one

struct Corner { vec3 position; vec3 normal; vec3 tangent; vec2 uv; vec4 color; };

Corner cornerOf(uint i, uint baseVertex)
{
    uint v = (uPacked ? (indexData[i >> 1] >> ((i & 1u) * 16u)) & 0xFFFFu : indexData[i]) + baseVertex;
    uint at = v * (uPacked ? 10u : 15u);
    Corner c;
    c.position = uintBitsToFloat(uvec3(vertexData[at], vertexData[at + 1u], vertexData[at + 2u]));
    if (uPacked)   // PackedVertex
    {
        vec2 a = unpackSnorm2x16(vertexData[at + 3u]), b = unpackSnorm2x16(vertexData[at + 4u]), d = unpackSnorm2x16(vertexData[at + 5u]);
        c.normal = vec3(a, b.x);
        c.tangent = vec3(b.y, d);
        c.uv = uintBitsToFloat(uvec2(vertexData[at + 6u], vertexData[at + 7u]));
        c.color = vec4(unpackUnorm2x16(vertexData[at + 8u]), unpackUnorm2x16(vertexData[at + 9u]));
    }
    else           // Vertex
    {
        c.normal = uintBitsToFloat(uvec3(vertexData[at + 3u], vertexData[at + 4u], vertexData[at + 5u]));
        c.uv = uintBitsToFloat(uvec2(vertexData[at + 6u], vertexData[at + 7u]));
        c.tangent = uintBitsToFloat(uvec3(vertexData[at + 8u], vertexData[at + 9u], vertexData[at + 10u]));
        c.color = uintBitsToFloat(uvec4(vertexData[at + 11u], vertexData[at + 12u], vertexData[at + 13u], vertexData[at + 14u]));
    }
    return c;
}

float softwareLinear(float d)
{
    float n = uSoftwareRange.x, f = uSoftwareRange.y;
    return 2.0 * n * f / (f + n - (d * 2.0 - 1.0) * (f - n));
}

// Fills in the surface seen at this pixel; false if this draw has none there
bool softwareSurface()
{
    ivec2 pixel = ivec2(gl_FragCoord.xy);
    uint names[8];
    float depths[8];
    int mine = 0, best = -1;
    for (int s = 0; s < uSamples; s++)
    {
        ivec2 at = pixel * uGrid + ivec2(s % uGrid.x, s / uGrid.x);
        names[s] = imageLoad(uTriangles, at).r;
        // What other draws put there is not below the room either: the difference wraps round
        if (names[s] == 0xFFFFFFFFu || (names[s] >> 7) - uint(uRecordFirst) >= uint(uRecordRoom)) continue;
        depths[s] = uintBitsToFloat(imageLoad(uDepths, at).r);
        mine |= 1 << s;
        if (best < 0 || depths[s] < depths[best]) best = s;
    }
    if (mine == 0) return false;

    // One pixel often holds many triangles of one surface: they are shaded together, once. Where an edge leaves something
    // further back in some samples, that is shaded too, the second time over (vLayer = 1)
    if (uSamples > 1)
    {
        float z = softwareLinear(depths[best]), reach = z * (1.0 + uPixelAngle * 4.0);
        int near = 0, next = -1;
        for (int s = 0; s < uSamples; s++)
        {
            if ((mine & (1 << s)) == 0) continue;
            if (softwareLinear(depths[s]) <= reach) near |= 1 << s;
            else if (next < 0 || depths[s] < depths[next]) next = s;
        }
        if (vLayer == 0) mine = near;
        else
        {
            if (next < 0) return false;
            mine &= ~near;
            best = next;
        }
        gl_SampleMask[0] = mine;
    }
    gl_FragDepth = depths[best];

    uint name = names[best];
    uvec4 record = records[name >> 7];
    uint first = record.x + (name & 127u) * 3u;
    Corner a = cornerOf(first, record.y), b = cornerOf(first + 1u, record.y), c = cornerOf(first + 2u, record.y);

    Copy copy = copies[record.z];
    mat4 model = copy.model;
    mat3 normalMatrix = uInstanced ? mat3(copy.normal[0].xyz, copy.normal[1].xyz, copy.normal[2].xyz) : uNormalMatrix;
    vDecalMask = uInstanced ? floatBitsToInt(vec2(copy.normal[0].w, copy.normal[1].w)) : uDecalMask;

    mat3 places = mat3((model * vec4(a.position, 1.0)).xyz, (model * vec4(b.position, 1.0)).xyz, (model * vec4(c.position, 1.0)).xyz);
    mat4 toClip = uProjection * uView;
    vec4 pa = toClip * vec4(places[0], 1.0), pb = toClip * vec4(places[1], 1.0), pc = toClip * vec4(places[2], 1.0);

    // Where to shade: the middle of the samples it stands for
    vec2 place = vec2(0.0);
    for (int s = 0; s < uSamples; s++)
        if ((mine & (1 << s)) != 0) place += vec2(uPlaces[s]);
    place = vec2(pixel) + place / (256.0 * float(bitCount(mine)));
    vec2 ndc = place / uSoftwareScreen * 2.0 - 1.0;

    // The weights of the corners, one over the depth, and how both change over a pixel. All of them are flat over the
    // screen once divided by the depth
    vec3 inverse = 1.0 / vec3(pa.w, pb.w, pc.w);
    vec2 na = pa.xy * inverse.x, nb = pb.xy * inverse.y, nc = pc.xy * inverse.z;
    vec2 ab = nb - na, ac = nc - na, d = ndc - na;
    float area = ab.x * ac.y - ab.y * ac.x;
    softwareFront = area > 0.0;
    float turn = abs(area) > 1e-20 ? 1.0 / area : 0.0;
    vec3 slopeX = vec3(nb.y - nc.y, nc.y - na.y, na.y - nb.y) * turn, slopeY = vec3(nc.x - nb.x, na.x - nc.x, nb.x - na.x) * turn;
    // It may lie a little outside of the triangle, but a sliver must not be stretched far
    vec3 flatWeights = turn == 0.0 ? vec3(1.0, 0.0, 0.0) : clamp(vec3(1.0, 0.0, 0.0) + slopeX * d.x + slopeY * d.y, -0.5, 1.5);
    flatWeights /= flatWeights.x + flatWeights.y + flatWeights.z;
    slopeX *= inverse * (2.0 / uSoftwareScreen.x);
    slopeY *= inverse * (2.0 / uSoftwareScreen.y);
    vec3 over = flatWeights * inverse;
    softwareInverse = over.x + over.y + over.z;
    softwareInverseSlope = vec2(slopeX.x + slopeX.y + slopeX.z, slopeY.x + slopeY.y + slopeY.z);
    vec3 weights = over / softwareInverse;
    vec3 weightsX = (slopeX - weights * softwareInverseSlope.x) / softwareInverse;
    vec3 weightsY = (slopeY - weights * softwareInverseSlope.y) / softwareInverse;

    mat3 normals = mat3(normalize(normalMatrix * a.normal), normalize(normalMatrix * b.normal), normalize(normalMatrix * c.normal));
    mat3 turned = mat3(model);
    mat3 tangents = mat3(normalize(turned * a.tangent), normalize(turned * b.tangent), normalize(turned * c.tangent));
    mat3x2 uvs = mat3x2(a.uv * uUvScale, b.uv * uUvScale, c.uv * uUvScale);
    fs.worldPos = places * weights;
    fs.normal = normals * weights;
    fs.tangent = tangents * weights;
    fs.uv = uvs * weights;
    fs.color = a.color * weights.x + b.color * weights.y + c.color * weights.z;
    fs.localPos = a.position * weights.x + b.position * weights.y + c.position * weights.z;
    fs.objectPos = model[3].xyz;
    softwareUvX = uvs * weightsX;
    softwareUvY = uvs * weightsY;
    softwarePositionX = places * weightsX;
    softwarePositionY = places * weightsY;
    return true;
}

uniform float uMipBias;   // as in lit.frag
#define SURFACE_TEXTURE(map, uv) textureGrad(map, uv, softwareUvX * exp2(uMipBias), softwareUvY * exp2(uMipBias))
#define SURFACE_FRONT softwareFront
#define SURFACE_POSITION_X softwarePositionX
#define SURFACE_POSITION_Y softwarePositionY
#define SURFACE_INVERSE softwareInverse
#define SURFACE_INVERSE_SLOPE softwareInverseSlope
