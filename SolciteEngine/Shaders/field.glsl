// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
// SAAIL's global distance field (Core/GlobalField.cs): metres to the closest surface around the camera, negative inside.
// Three levels, each as wide as the grid of probes of the same number. A level's texture repeats, so a place in the world
// is read where it is, whatever the camera did.
#define FIELD_BRICK 8.0   // points per probe spacing (FieldBricks.Side)
#define FIELD_LEVELS 3    // SaailGrids.Levels

uniform sampler3D uField0;
uniform sampler3D uField1;
uniform sampler3D uField2;
uniform vec3 uFieldCounts;                  // probes, and so bricks, along each axis
uniform float uFieldSpacing[FIELD_LEVELS];  // metres between the probes: the distances end there
uniform vec3 uFieldMin[FIELD_LEVELS];       // the box a level covers
uniform vec3 uFieldMax[FIELD_LEVELS];

float fieldAt(int level, vec3 p)
{
    vec3 uvw = (p / uFieldSpacing[level] + 0.5) / uFieldCounts;
    if (level == 0) return textureLod(uField0, uvw, 0.0).r;
    if (level == 1) return textureLod(uField1, uvw, 0.0).r;
    return textureLod(uField2, uvw, 0.0).r;
}

// The finest level that holds p, or -1 outside all of them
int fieldLevel(vec3 p)
{
    for (int level = 0; level < FIELD_LEVELS; ++level)
    {
        vec3 edge = vec3(uFieldSpacing[level] / FIELD_BRICK);
        if (all(greaterThan(p, uFieldMin[level] + edge)) && all(lessThan(p, uFieldMax[level] - edge))) return level;
    }
    return -1;
}

vec3 fieldNormal(int level, vec3 p)
{
    float e = uFieldSpacing[level] / FIELD_BRICK;
    vec3 g = vec3(fieldAt(level, p + vec3(e, 0.0, 0.0)) - fieldAt(level, p - vec3(e, 0.0, 0.0)),
                  fieldAt(level, p + vec3(0.0, e, 0.0)) - fieldAt(level, p - vec3(0.0, e, 0.0)),
                  fieldAt(level, p + vec3(0.0, 0.0, e)) - fieldAt(level, p - vec3(0.0, 0.0, e)));
    float len = length(g);
    return len > 1e-6 ? g / len : vec3(0.0, 1.0, 0.0);
}

// Follows a ray until it meets something: how far that is and in which level, or -1. A surface counts as a little
// over half a point thick, so that a sheet right between two rows of points still stops it.
// A ray may start within that thickness: it only meets a surface there if it gets no further away from it.
float fieldTrace(vec3 from, vec3 direction, float most, out int level)
{
    float t = 0.0, before = -1e9;
    bool leaving = true;
    level = -1;
    for (int i = 0; i < 256 && t < most; ++i)
    {
        vec3 p = from + direction * t;
        level = fieldLevel(p);
        if (level < 0) return -1.0;
        float point = uFieldSpacing[level] / FIELD_BRICK;
        float d = fieldAt(level, p);
        leaving = leaving && d < point * 0.6 && d >= before - point * 0.01 && t < point * 3.0;
        before = d;
        if (d < point * 0.6 && !leaving) return max(t + d - point * 0.6, 0.0);   // back to where it began
        t += max(d - point * 0.25, point * 0.25);
    }
    return -1.0;
}
