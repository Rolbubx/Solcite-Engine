// Hi-Z pyramid: each texel is the FARTHEST depth of the 2x2 texels below it (3 at an odd edge, so nothing is dropped).
// An object whose nearest point is behind that farthest depth is hidden for sure. Written to two targets: the level's own
// texture (the next level reads it) and the same level of the pyramid the test pass samples.
in vec2 vUV;
layout(location = 0) out float OutLevel;
layout(location = 1) out float OutMip;

uniform sampler2D uSrc;     // the scene depth, or the level below
uniform ivec2 uSrcSize;

void main()
{
    ivec2 p = ivec2(gl_FragCoord.xy);
    ivec2 newSize = max(uSrcSize / 2, ivec2(1));
    ivec2 taps = ivec2(2) + ivec2(((uSrcSize.x & 1) == 1 && p.x == newSize.x - 1) ? 1 : 0,
                               ((uSrcSize.y & 1) == 1 && p.y == newSize.y - 1) ? 1 : 0);
    ivec2 last = uSrcSize - 1;
    float d = 0.0;
    for (int j = 0; j < taps.y; j++)
        for (int i = 0; i < taps.x; i++)
            d = max(d, texelFetch(uSrc, min(p * 2 + ivec2(i, j), last), 0).r);
    OutLevel = d;
    OutMip = d;
}
