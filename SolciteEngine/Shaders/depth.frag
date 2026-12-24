in vec2 vUv;

uniform bool uCutout;          // the part has a colour texture: its transparent pixels cast no shadow
uniform float uAlphaCutoff;
uniform sampler2D uDiffuseMap;
uniform float uMipBias;        // 0 but in the depth prepass, which must cut as lit.frag does

void main()
{
    if (uCutout && texture(uDiffuseMap, vUv, uMipBias).a < uAlphaCutoff) discard;
    // Depth is written automatically.
}
