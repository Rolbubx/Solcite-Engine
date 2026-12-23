// One probe of an irradiance volume: its surroundings (a small cubemap with mips) summed into spherical harmonics of
// order 1. One pixel, three targets: the four coefficients of red, of green and of blue.
layout(location = 0) out vec4 OutRed;
layout(location = 1) out vec4 OutGreen;
layout(location = 2) out vec4 OutBlue;

uniform samplerCube uSource;

#define SIDE 8               // texels per face that are summed (the 32 px capture's mip 2)
#define MIP 2.0
#define MAX_RADIANCE 16.0    // the sun disc is far brighter than the sky: clamped, or probes flicker

const float PI = 3.14159265;

vec3 faceDirection(int face, vec2 p)
{
    if (face == 0) return vec3(1.0, -p.y, -p.x);
    if (face == 1) return vec3(-1.0, -p.y, p.x);
    if (face == 2) return vec3(p.x, 1.0, p.y);
    if (face == 3) return vec3(p.x, -1.0, -p.y);
    if (face == 4) return vec3(p.x, -p.y, 1.0);
    return vec3(-p.x, -p.y, -1.0);
}

void main()
{
    vec4 red = vec4(0.0), green = vec4(0.0), blue = vec4(0.0);
    float total = 0.0;
    for (int face = 0; face < 6; ++face)
        for (int j = 0; j < SIDE; ++j)
            for (int i = 0; i < SIDE; ++i)
            {
                vec2 p = (vec2(i, j) + 0.5) / float(SIDE) * 2.0 - 1.0;
                float weight = pow(1.0 + dot(p, p), -1.5);   // the solid angle the texel covers
                vec3 d = normalize(faceDirection(face, p));
                vec3 light = min(textureLod(uSource, d, MIP).rgb, vec3(MAX_RADIANCE));
                vec4 basis = vec4(0.282095, 0.488603 * d.y, 0.488603 * d.z, 0.488603 * d.x) * weight;
                red += basis * light.r;
                green += basis * light.g;
                blue += basis * light.b;
                total += weight;
            }
    float scale = 4.0 * PI / total;
    OutRed = red * scale;
    OutGreen = green * scale;
    OutBlue = blue * scale;
}
