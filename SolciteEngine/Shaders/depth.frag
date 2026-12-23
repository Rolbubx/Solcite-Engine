in vec2 vUv;

uniform bool uCutout;          // the part has a colour texture: its transparent pixels cast no shadow
uniform float uAlphaCutoff;
uniform sampler2D uDiffuseMap;

void main()
{
    if (uCutout && texture(uDiffuseMap, vUv).a < uAlphaCutoff) discard;
    // Depth is written automatically.
}
