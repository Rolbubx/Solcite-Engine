// The surface of a FluidVolume, made here from the arrays of its simulation (Core/Fluid/FluidRenderer.cs). There are no
// vertex buffers: an instance is a block of 16 x 16 squares, and a square lies between the middles of four columns.
//
// Where the water ends, the surface goes on level into the dry column next to it: the ground rises through it, so the
// depth test draws the shore. Where the next column is far below, the surface goes out over the ledge and a curtain
// falls from its edge. Squares with such a ledge take many more vertices: they are drawn on their own (uLedges).
layout(location = 0) in ivec3 aBlock;   // z = 1 when it has ledges

uniform mat4 uView;
uniform mat4 uProjection;

uniform sampler2DArray uFloor;     // a layer per space of the column; 1e9 = no space
uniform sampler2DArray uCeiling;   // 1e9 = open to the sky
uniform sampler2DArray uDepth;
uniform sampler2DArray uFlowX;     // m2/s through the west and north side
uniform sampler2DArray uFlowZ;
uniform int uLayer;
uniform ivec2 uTexels;             // columns, and one more on every side
uniform vec3 uCorner;              // world position of the first column's corner
uniform float uCell;
uniform bool uLedges;

out vec3 vWorldPos;
out vec4 vClip;
out vec2 vSlope;    // of the surface along x and z
out vec2 vFlow;     // m/s
out float vDepth;
out float vFall;    // on a curtain: metres below its top. On the surface: below 0
out float vAlong;   // on a curtain: metres along it
out float vLanding; // 1 where a waterfall comes down

const float SOLID = 5e8;
const float WET = 0.0035;   // more than the film that stays behind on wet ground (FluidSolver.Film): that is not drawn
const int BLOCK = 16;
const float REACH = 0.96;   // how far over a ledge the surface goes, in columns

struct Column { float floor, top, depth, ceiling; };

float at(sampler2DArray map, ivec2 t, int layer) { return texelFetch(map, ivec3(t, layer), 0).r; }

Column column(ivec2 t)
{
    t = clamp(t, ivec2(0), uTexels - 1);
    float ground = at(uFloor, t, uLayer);
    if (ground < SOLID)
    {
        float depth = at(uDepth, t, uLayer), ceiling = at(uCeiling, t, uLayer);
        // Water that presses against its ceiling is drawn as high as it would stand, inside the solid: next to a boat or
        // a boulder the surface then stays level instead of diving under it. Never out of the top of that solid, if that is dry.
        float top = ground + depth;
        if (top > ceiling)
        {
            int layers = textureSize(uFloor, 0).z;
            for (int layer = uLayer + 1; layer < layers; ++layer)
            {
                float next = at(uFloor, t, layer);
                if (next >= SOLID) continue;
                float above = at(uDepth, t, layer);   // under water itself: the same surface as that water
                top = above > WET ? next + above : max(ceiling, min(top, next - 0.02));
                break;
            }
        }
        return Column(ground, top, depth, ceiling);
    }
    // No space in this layer: solid, unless the one below is open to the sky (then we look down over a ledge)
    for (int layer = uLayer - 1; layer >= 0; --layer)
    {
        ground = at(uFloor, t, layer);
        if (ground >= SOLID) continue;
        if (at(uCeiling, t, layer) < SOLID) break;
        float top = ground + at(uDepth, t, layer);
        return Column(top, top, 0.0, 1e9);
    }
    return Column(1e9, 1e9, 0.0, 1e9);
}

bool wet(Column c) { return c.depth > WET; }

// The water of a stands on a ledge over b (FluidRenderer.HasLedge has the same limit)
bool over(Column a, Column b) { return wet(a) && a.floor > b.top + 1.5 * uCell; }
bool parted(Column a, Column b) { return over(a, b) || over(b, a); }

vec2 slopeAt(ivec2 t, Column c)
{
    vec4 h = vec4(c.top);
    Column n;
    n = column(t - ivec2(1, 0)); if (wet(n) && !parted(c, n)) h.x = n.top;
    n = column(t + ivec2(1, 0)); if (wet(n) && !parted(c, n)) h.y = n.top;
    n = column(t - ivec2(0, 1)); if (wet(n) && !parted(c, n)) h.z = n.top;
    n = column(t + ivec2(0, 1)); if (wet(n) && !parted(c, n)) h.w = n.top;
    return vec2(h.y - h.x, h.w - h.z) / (2.0 * uCell);
}

const ivec2 SIDES[5] = ivec2[5](ivec2(0, 0), ivec2(-1, 0), ivec2(1, 0), ivec2(0, -1), ivec2(0, 1));

// How much water falls into the column, or into the ones next to it
float landingAt(ivec2 t)
{
    float landing = 0.0;
    for (int i = 0; i < 5; ++i)
    {
        Column c = column(t + SIDES[i]);
        if (!wet(c)) continue;
        for (int j = 1; j < 5; ++j)
        {
            Column n = column(t + SIDES[i] + SIDES[j]);
            if (over(n, c)) landing = max(landing, smoothstep(0.003, 0.03, n.depth) * (i == 0 ? 1.0 : 0.6));
        }
    }
    return landing;
}

vec2 flowAt(ivec2 t, float depth)
{
    vec2 q = 0.5 * vec2(at(uFlowX, t, uLayer) + at(uFlowX, min(t + ivec2(1, 0), uTexels - 1), uLayer),
                        at(uFlowZ, t, uLayer) + at(uFlowZ, min(t + ivec2(0, 1), uTexels - 1), uLayer));
    vec2 v = q / max(depth, 0.02);
    return v * min(1.0, 4.0 / max(length(v), 1e-4));
}

void hide()
{
    gl_Position = vec4(2.0, 2.0, 2.0, 1.0);   // every corner in the same place: no triangle
    vClip = gl_Position;
    vWorldPos = vec3(0.0);
    vSlope = vFlow = vec2(0.0);
    vDepth = vAlong = vLanding = 0.0;
    vFall = -1.0;
}

void main()
{
    const vec2 CORNERS[6] = vec2[6](vec2(0, 0), vec2(0, 1), vec2(1, 1), vec2(0, 0), vec2(1, 1), vec2(1, 0));
    int each = uLedges ? 48 : 6;
    int square = gl_VertexID / each, k = gl_VertexID % each;
    ivec2 origin = aBlock.xy * BLOCK + ivec2(square % BLOCK, square / BLOCK);
    if (any(greaterThanEqual(origin, uTexels - 1))) { hide(); return; }

    Column c[4];
    int count = 0;
    for (int i = 0; i < 4; ++i)
    {
        c[i] = column(origin + ivec2(i & 1, i >> 1));
        if (wet(c[i])) ++count;
    }
    bool ledge = parted(c[0], c[1]) || parted(c[2], c[3]) || parted(c[0], c[2]) || parted(c[1], c[3]);
    if (count == 0 || ledge != uLedges) { hide(); return; }

    // The height of the surface over each column; a dry one takes it from the water next to it, but not above its ground
    float h[4];
    bool shown[4];
    for (int i = 0; i < 4; ++i)
    {
        h[i] = c[i].top;
        shown[i] = wet(c[i]);
        if (shown[i]) continue;
        float sum = 0.0, n = 0.0;
        for (int j = 0; j < 4; ++j)
            if (wet(c[j]) && !over(c[j], c[i])) { sum += c[j].top; n += 1.0; }
        if (n == 0.0) continue;
        h[i] = min(c[i].floor, sum / n);
        shown[i] = true;
    }

    vec2 local;     // in columns, from the middle of the first one
    float height;
    int own;        // the column whose water this is
    vFall = -1.0;
    vAlong = 0.0;
    if (!uLedges)
    {
        local = CORNERS[k];
        own = int(local.x) + 2 * int(local.y);
        height = h[own];
    }
    else if (k < 24)
    {
        // A quarter of the square for each column, up to the middle of it, or all the way over a ledge
        own = k / 6;
        if (!shown[own]) { hide(); return; }
        int side = own ^ 1, front = own ^ 2, across = own ^ 3;
        vec2 s = CORNERS[k % 6];
        vec2 dir = vec2((own & 1) == 0 ? 1.0 : -1.0, (own >> 1) == 0 ? 1.0 : -1.0);
        for (int i = 0; i < 4; ++i)   // dry ones: from this water, not from what is above or below the ledge
            if (!wet(c[i]) && wet(c[own])) h[i] = min(c[i].floor, h[own]);
        bool joinedX = shown[side] && !parted(c[own], c[side]), joinedZ = shown[front] && !parted(c[own], c[front]);
        local = vec2(own & 1, own >> 1) + dir * s * vec2(joinedX ? 0.5 : REACH, joinedZ ? 0.5 : REACH);
        height = h[own];
        bool x = s.x > 0.5 && joinedX, z = s.y > 0.5 && joinedZ;
        if (x && z) height = shown[across] && !parted(c[side], c[across]) && !parted(c[front], c[across])
            ? 0.25 * (h[0] + h[1] + h[2] + h[3]) : (h[own] + h[side] + h[front]) / 3.0;
        else if (x) height = 0.5 * (h[own] + h[side]);
        else if (z) height = 0.5 * (h[own] + h[front]);
    }
    else
    {
        // The curtain from one column to the next, half as wide as they are: the next square has the other half
        const ivec2 PAIRS[4] = ivec2[4](ivec2(0, 1), ivec2(2, 3), ivec2(0, 2), ivec2(1, 3));
        int e = (k - 24) / 6;
        ivec2 pair = PAIRS[e];
        if (over(c[pair.y], c[pair.x])) pair = pair.yx;
        Column low = c[pair.y];
        own = pair.x;
        if (!over(c[own], low) || low.ceiling <= c[own].floor || c[own].depth < 0.004) { hide(); return; }
        vec2 from = vec2(own & 1, own >> 1), to = vec2(pair.y & 1, pair.y >> 1);
        int beside = own ^ (e < 2 ? 2 : 1);
        vec2 aside = vec2(beside & 1, beside >> 1) - from;
        vec2 s = CORNERS[k % 6];
        float width = shown[beside] && !parted(c[own], c[beside]) ? 0.5 : REACH;
        local = from + (to - from) * REACH + aside * s.x * width;
        float top = h[own];
        if (width == 0.5 && s.x > 0.5) top = 0.5 * (top + h[beside]);
        height = mix(top, low.top - 0.02, s.y);
        vFall = top - height;
        vAlong = dot(local + vec2(origin), abs(aside)) * uCell;
    }

    ivec2 texel = origin + ivec2(own & 1, own >> 1);
    vDepth = c[own].depth;
    vSlope = wet(c[own]) ? slopeAt(texel, c[own]) : vec2(0.0);
    vFlow = wet(c[own]) ? flowAt(texel, c[own].depth) : vec2(0.0);
    vLanding = aBlock.z > 0 && wet(c[own]) ? landingAt(texel) : 0.0;
    vWorldPos = uCorner + vec3((float(origin.x) + local.x - 0.5) * uCell, height, (float(origin.y) + local.y - 0.5) * uCell);
    vClip = uProjection * uView * vec4(vWorldPos, 1.0);
    gl_Position = vClip;
}
