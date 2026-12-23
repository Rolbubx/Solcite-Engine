// How far the walls are from one probe of an irradiance volume, from the depth of its pictures: the mean and mean square
// of one over the distance (on a flat wall it changes almost linearly with the direction, so blending between texels
// follows the wall; the distance itself would not) in OCT x OCT directions of an octahedral map, two directions per target (Core/IrradianceMaps.cs).
// gi_probes.glsl compares them with the distance to a surface to tell whether the probe can see it.
layout(location = 0) out vec4 Out0;
layout(location = 1) out vec4 Out1;
layout(location = 2) out vec4 Out2;
layout(location = 3) out vec4 Out3;
layout(location = 4) out vec4 Out4;
layout(location = 5) out vec4 Out5;

uniform samplerCube uDepth;
uniform float uNear;
uniform float uFar;
uniform float uMaxDistance;
uniform int uFirst;          // the layer that goes to target 0

#define OCT 8                // as in IrradianceMaps.cs and gi_probes.glsl
#define SAMPLES 4            // per side of a direction's square

vec3 octDirection(vec2 uv)
{
    vec2 f = uv * 2.0 - 1.0;
    vec3 d = vec3(f, 1.0 - abs(f.x) - abs(f.y));
    if (d.z < 0.0) d.xy = (1.0 - abs(d.yx)) * vec2(d.x >= 0.0 ? 1.0 : -1.0, d.y >= 0.0 ? 1.0 : -1.0);
    return normalize(d);
}

vec2 moments(int texel)
{
    vec2 sum = vec2(0.0);
    for (int j = 0; j < SAMPLES; ++j)
        for (int i = 0; i < SAMPLES; ++i)
        {
            vec2 uv = (vec2(texel % OCT, texel / OCT) + (vec2(i, j) + 0.5) / float(SAMPLES)) / float(OCT);
            vec3 d = octDirection(uv);
            float z = textureLod(uDepth, d, 0.0).r * 2.0 - 1.0;
            float along = 2.0 * uNear * uFar / (uFar + uNear - z * (uFar - uNear));   // along the face's axis
            vec3 a = abs(d);
            float distance = min(along / max(a.x, max(a.y, a.z)), uMaxDistance);
            float near = 1.0 / distance;
            sum += vec2(near, near * near);
        }
    return sum / float(SAMPLES * SAMPLES);
}

vec4 pair(int layer) { return vec4(moments(layer * 2), moments(layer * 2 + 1)); }

void main()
{
    Out0 = pair(uFirst);
    Out1 = pair(uFirst + 1);
    Out2 = pair(uFirst + 2);
    Out3 = pair(uFirst + 3);
    Out4 = pair(uFirst + 4);
    Out5 = pair(uFirst + 5);
}
