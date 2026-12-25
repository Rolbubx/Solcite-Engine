// One quad per particle, turned to the camera (Core/Renderer.Particles.cs).
layout(location = 0) in vec4 aPositionSize;
layout(location = 1) in vec4 aColor;          // linear
layout(location = 2) in vec4 aStretchAngle;   // xyz: what motion adds to its length, w: turn in radians
layout(location = 3) in float aFrame;          // the picture of the sprite sheet

uniform mat4 uView;
uniform mat4 uProjection;
uniform vec3 uOrigin;
uniform vec2 uSheet;        // pictures across and down
out vec2 vUv;
out vec4 vColor;
out float vViewDepth;
out vec3 vWorld;

void main()
{
    vec2 corner = vec2(gl_VertexID & 1, gl_VertexID >> 1) - 0.5;
    vec3 world = uOrigin + aPositionSize.xyz;
    vec4 view = uView * vec4(world, 1.0);
    float size = aPositionSize.w;

    vec2 c = cos(aStretchAngle.w) * corner + sin(aStretchAngle.w) * vec2(-corner.y, corner.x);
    vec2 offset = c * size;
    vec2 motion = (uView * vec4(aStretchAngle.xyz, 0.0)).xy;
    float length_ = length(motion);
    if (length_ > 1e-4)   // drawn out along its motion instead of turned
    {
        vec2 along = motion / length_;
        offset = along * (corner.y * (size + length_)) + vec2(along.y, -along.x) * (corner.x * size);
    }
    view.xy += offset;

    // Sheets read left to right from the top; textures are loaded with their top at v = 1
    float column = mod(aFrame, uSheet.x), row = floor(aFrame / uSheet.x);
    vUv = (vec2(column, uSheet.y - 1.0 - row) + corner + 0.5) / uSheet;
    vColor = aColor;
    vViewDepth = -view.z;
    vWorld = world;
    gl_Position = uProjection * view;
}
