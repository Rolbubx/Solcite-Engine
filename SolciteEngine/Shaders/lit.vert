layout(location = 0) in vec3 aPosition;
layout(location = 1) in vec3 aNormal;
layout(location = 2) in vec2 aUV;
layout(location = 3) in vec3 aTangent;
layout(location = 4) in vec4 aColor;
layout(location = 5) in vec4 aBoneIds;      // skinned meshes: the four bones that move this vertex...
layout(location = 6) in vec4 aBoneWeights;  // ...and how much each does
layout(location = 7) in mat4 aInstanceModel;        // instanced draws: one of each per copy (locations 7..10)...
layout(location = 11) in mat3 aInstanceNormalMatrix; // ...(11..13)...
layout(location = 14) in ivec2 aInstanceDecalMask;   // ...and 14

uniform mat4 uModel;
uniform mat4 uView;
uniform mat4 uProjection;
uniform mat3 uNormalMatrix;
uniform ivec2 uDecalMask;  // per object: bit i set = decal i touches it
uniform bool uInstanced;   // take the three above from the instance attributes instead
#ifndef DEPTH_ONLY
flat out ivec2 vDecalMask;
#endif
uniform vec2 uUvScale;
uniform vec4 uClipPlane;   // keep geometry where dot(worldPos, xyz) + w >= 0 (reflection pass; GL_CLIP_DISTANCE0)
uniform float uVertexSnap; // screen shaders with 'vertexSnap N': vertices snap to a grid N rows high (0 = off)
uniform vec2 uScreenSize;
uniform bool uSkinned;
uniform mat4 uBones[128];
uniform bool uShaped;           // blend shapes: what they add to each vertex, position then normal (Core/BlendShapes.cs)
uniform samplerBuffer uShapes;

// The depth prepass (Renderer.DepthPrepass) compiles this same file with DEPTH_ONLY, and the lit pass then only draws where
// the depth is equal: the position must come out the same to the bit in both, whatever else each program works out
invariant gl_Position;
precise gl_Position;

#ifdef DEPTH_ONLY
out vec2 vUv;
#else
out VS_OUT
{
    vec3 worldPos;
    vec3 normal;
    vec3 tangent;
    vec2 uv;
    vec4 color;
    vec3 localPos;     // the model's own coordinates (for custom shaders)
    vec3 objectPos;    // the object's origin in the world
} vs;
#endif

// Custom shaders (.shader files with a 'vertex' block) put their function here
//@USER_VERTEX_DECLARATIONS@

void main()
{
    vec3 localPosition = aPosition;
    vec3 localNormal = aNormal;
    vec3 localTangent = aTangent;
    if (uShaped)
    {
        localPosition += texelFetch(uShapes, gl_VertexID * 2).xyz;
        localNormal += texelFetch(uShapes, gl_VertexID * 2 + 1).xyz;
    }
    if (uSkinned)
    {
        mat4 skin = uBones[int(aBoneIds.x + 0.5)] * aBoneWeights.x + uBones[int(aBoneIds.y + 0.5)] * aBoneWeights.y +
                    uBones[int(aBoneIds.z + 0.5)] * aBoneWeights.z + uBones[int(aBoneIds.w + 0.5)] * aBoneWeights.w;
        localPosition = (skin * vec4(localPosition, 1.0)).xyz;
        localNormal = mat3(skin) * localNormal;
        localTangent = mat3(skin) * aTangent;
    }
    mat4 model = uInstanced ? aInstanceModel : uModel;
    mat3 normalMatrix = uInstanced ? aInstanceNormalMatrix : uNormalMatrix;
#ifndef DEPTH_ONLY
    vDecalMask = uInstanced ? aInstanceDecalMask : uDecalMask;
#endif
    vec3 worldPos = (model * vec4(localPosition, 1.0)).xyz;
    vec3 worldNormal = normalize(normalMatrix * localNormal);
    vec2 uv = aUV * uUvScale;
    vec3 objectPos = (model * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
    //@USER_VERTEX_CALL@

    vec4 world = vec4(worldPos, 1.0);
#ifdef DEPTH_ONLY
    vUv = uv;
#else
    vs.worldPos = worldPos;
    vs.normal = normalize(worldNormal);
    vs.tangent = normalize(mat3(model) * localTangent);
    vs.uv = uv;
    vs.color = aColor;
    vs.localPos = localPosition;
    vs.objectPos = objectPos;
    gl_ClipDistance[0] = dot(world, uClipPlane);
#endif
    gl_Position = uProjection * uView * world;

    // PS1 look: the console had no sub-pixel precision, so vertices jumped from one coarse screen position to the next.
    if (uVertexSnap > 0.0 && gl_Position.w > 0.0)
    {
        vec2 grid = vec2(uVertexSnap * uScreenSize.x / max(uScreenSize.y, 1.0), uVertexSnap) * 0.5;
        gl_Position.xy = floor(gl_Position.xy / gl_Position.w * grid + 0.5) / grid * gl_Position.w;
    }
}
