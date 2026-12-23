// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
in vec2 vUv;
in vec4 vBefore;
out vec4 FragColor;   // where it was (0..1), one over its depth there, 1 = moved as a whole, 2 = has bones: only roughly there

uniform bool uCutout;
uniform float uAlphaCutoff;
uniform sampler2D uDiffuseMap;
uniform float uKind;

void main()
{
    if (uCutout && texture(uDiffuseMap, vUv).a < uAlphaCutoff) discard;
    FragColor = vBefore.w > 0.01 ? vec4(vBefore.xy / vBefore.w * 0.5 + 0.5, 1.0 / vBefore.w, uKind) : vec4(-1.0, -1.0, 1.0, uKind);
}
