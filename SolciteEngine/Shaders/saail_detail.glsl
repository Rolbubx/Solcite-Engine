// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
// What the steps of SAAIL's detail pass share (Core/SaailDetail.cs). They work at half the resolution of the picture; places
// are relative to the camera, so that they stay exact far from the world's origin.
layout(local_size_x = 8, local_size_y = 8) in;

uniform vec3 uRayCorner;   // from the camera to the lower-left corner of the picture, one metre deep...
uniform vec3 uRayX;        // ...and from one texel to the next
uniform vec3 uRayY;

vec3 rayThrough(ivec2 at) { return uRayCorner + uRayX * (float(at.x) + 0.5) + uRayY * (float(at.y) + 0.5); }

vec2 packNormal(vec3 n)
{
    n /= abs(n.x) + abs(n.y) + abs(n.z);
    return n.z >= 0.0 ? n.xy : (1.0 - abs(n.yx)) * vec2(n.x >= 0.0 ? 1.0 : -1.0, n.y >= 0.0 ? 1.0 : -1.0);
}

vec3 unpackNormal(vec2 p)
{
    vec3 n = vec3(p, 1.0 - abs(p.x) - abs(p.y));
    if (n.z < 0.0) n.xy = (1.0 - abs(n.yx)) * vec2(n.x >= 0.0 ? 1.0 : -1.0, n.y >= 0.0 ? 1.0 : -1.0);
    return normalize(n);
}

float luminance(vec3 c) { return dot(c, vec3(0.2126, 0.7152, 0.0722)); }
