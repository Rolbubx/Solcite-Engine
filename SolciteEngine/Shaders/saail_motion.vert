// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
// Where the points of a moving object were in the last frame's picture (Core/SaailDetail.cs). Places as in depth.vert.
layout(location = 0) in vec3 aPosition;
layout(location = 2) in vec2 aUV;
layout(location = 5) in vec4 aBoneIds;
layout(location = 6) in vec4 aBoneWeights;

uniform mat4 uLightSpace;     // this frame's view and projection
uniform mat4 uModel;
uniform mat4 uBefore;         // the last frame's
uniform mat4 uModelBefore;
uniform bool uSkinned;
uniform vec2 uUvScale;
uniform mat4 uBones[128];
uniform bool uShaped;           // blend shapes, as in lit.vert
uniform samplerBuffer uShapes;
out vec2 vUv;
out vec4 vBefore;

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
    vBefore = uBefore * uModelBefore * position;
    gl_Position = uLightSpace * uModel * position;
}
