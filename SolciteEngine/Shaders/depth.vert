layout(location = 0) in vec3 aPosition;
layout(location = 2) in vec2 aUV;
layout(location = 5) in vec4 aBoneIds;
layout(location = 6) in vec4 aBoneWeights;
layout(location = 7) in mat4 aInstanceModel;   // instanced draws: one per copy

uniform mat4 uLightSpace;
uniform mat4 uModel;
uniform bool uInstanced;
uniform bool uSkinned;
uniform vec2 uUvScale;
out vec2 vUv;
uniform mat4 uBones[128];
uniform bool uShaped;           // blend shapes, as in lit.vert
uniform samplerBuffer uShapes;

void main()
{
    vUv = aUV * uUvScale;
    vec4 position = vec4(aPosition, 1.0);
    if (uShaped) position.xyz += texelFetch(uShapes, gl_VertexID * 2).xyz;
    if (uSkinned)
    {
        mat4 skin = uBones[int(aBoneIds.x + 0.5)] * aBoneWeights.x + uBones[int(aBoneIds.y + 0.5)] * aBoneWeights.y +
                    uBones[int(aBoneIds.z + 0.5)] * aBoneWeights.z + uBones[int(aBoneIds.w + 0.5)] * aBoneWeights.w;
        position = skin * position;
    }
    mat4 model = uInstanced ? aInstanceModel : uModel;
    gl_Position = uLightSpace * model * position;
}
