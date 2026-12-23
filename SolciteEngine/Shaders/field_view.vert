// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
// The whole screen, with the ray through each pixel (Renderer.Saail.cs, the DistanceField view).
uniform mat4 uFromClip;   // clip space to the world, seen from the camera

out vec3 vRay;

void main()
{
    vec2 corner = vec2(gl_VertexID == 1 ? 3.0 : -1.0, gl_VertexID == 2 ? 3.0 : -1.0);
    vec4 far = uFromClip * vec4(corner, 1.0, 1.0);
    vRay = far.xyz / far.w;
    gl_Position = vec4(corner, 0.0, 1.0);
}
