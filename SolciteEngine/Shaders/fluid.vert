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
uniform vec3 uViewPos;

out vec3 vWorldPos;
out vec4 vClip;
out vec2 vSlope;    // of the surface along x and z
out vec2 vFlow;     // m/s
out float vDepth;
out float vFall;    // on a curtain: metres below its top. On the surface: below 0
out float vAlong;   // on a curtain: metres along it
out float vLanding; // 1 where a waterfall comes down
out float vLip;     // 1 where the surface bends over a ledge
out float vSide;    // on a curtain: 0 at a side with nothing next to it, 1 inside
out float vLift;    // metres the depth is drawn nearer to the eye than the surface is

const float SOLID = 5e8;
const float WET = 0.0035;   // more than the film that stays behind on wet ground (FluidSolver.Film): that is not drawn
const int BLOCK = 16;
const float REACH = 0.96;   // how far over a ledge the surface goes, in columns
const float BEND = 0.6;     // and how far it has come down there, in depths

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

// The water of a (at ta) stands on a ledge over b, the column next to it (at tb). FluidRenderer.HasLedge has the same
// limit. A steep slope is no ledge: the ground before or after goes down about as much, and the water runs as one sheet.
bool over(Column a, Column b, ivec2 ta, ivec2 tb)
{
    float drop = a.floor - b.top;
    if (!wet(a) || drop <= 1.5 * uCell) return false;
    if (drop > 5.0 * uCell) return true;
    float before = column(ta + ta - tb).floor - a.floor, after = b.top - column(tb + tb - ta).top;
    bool on = before > 0.55 * drop && before < 1.8 * drop && after > -0.3 * drop;
    bool off = after > 0.55 * drop && after < 1.8 * drop && before > -0.3 * drop;
    return !on && !off;
}
bool parted(Column a, Column b, ivec2 ta, ivec2 tb) { return over(a, b, ta, tb) || over(b, a, tb, ta); }

const ivec2 SIDES[5] = ivec2[5](ivec2(0, 0), ivec2(-1, 0), ivec2(1, 0), ivec2(0, -1), ivec2(0, 1));

// The height to draw the water of a column at, and the slope there. Fast water zigzags from column to column, which
// would show as spikes: the average with both neighbours takes that out, and leaves level and evenly sloping water as it is.
float surfaceAt(ivec2 t, Column c, out vec2 slope)
{
    vec4 h = vec4(c.top);
    bvec4 there = bvec4(false);
    for (int i = 0; i < 4; ++i)
    {
        ivec2 to = t + SIDES[i + 1];
        Column n = column(to);
        if (!wet(n) || parted(c, n, t, to)) continue;
        h[i] = n.top;
        there[i] = true;
    }
    slope = vec2(h.y - h.x, h.w - h.z) / (2.0 * uCell);
    float top = c.top;
    if (there.x && there.y) top += 0.25 * (h.x + h.y - 2.0 * c.top);
    if (there.z && there.w) top += 0.25 * (h.z + h.w - 2.0 * c.top);
    return max(top, c.top - max(c.depth - 0.02, 0.0));   // not into the ground
}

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
            ivec2 from = t + SIDES[i] + SIDES[j];
            Column n = column(from);
            if (over(n, c, from, t + SIDES[i])) landing = max(landing, smoothstep(0.003, 0.03, n.depth) * (i == 0 ? 1.0 : 0.6));
        }
    }
    return landing;
}

// Averaged with the columns around it, by how much water they have
vec2 flowAt(ivec2 t)
{
    vec2 q = vec2(0.0);
    float depth = 0.0;
    for (int i = 0; i < 5; ++i)
    {
        ivec2 n = clamp(t + SIDES[i], ivec2(0), uTexels - 1);
        if (at(uFloor, n, uLayer) >= SOLID) continue;
        float weight = i == 0 ? 2.0 : 1.0;
        q += weight * 0.5 * vec2(at(uFlowX, n, uLayer) + at(uFlowX, min(n + ivec2(1, 0), uTexels - 1), uLayer),
                                 at(uFlowZ, n, uLayer) + at(uFlowZ, min(n + ivec2(0, 1), uTexels - 1), uLayer));
        depth += weight * max(at(uDepth, n, uLayer), 0.0);
    }
    vec2 v = q / max(depth, 0.04);
    return v * min(1.0, 4.0 / max(length(v), 1e-4));
}

void hide()
{
    gl_Position = vec4(2.0, 2.0, 2.0, 1.0);   // every corner in the same place: no triangle
    vClip = gl_Position;
    vWorldPos = vec3(0.0);
    vSlope = vFlow = vec2(0.0);
    vDepth = vAlong = vLanding = vLip = vLift = 0.0;
    vSide = 1.0;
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
    ivec2 t[4];
    int count = 0;
    for (int i = 0; i < 4; ++i)
    {
        t[i] = origin + ivec2(i & 1, i >> 1);
        c[i] = column(t[i]);
        if (wet(c[i])) ++count;
    }
    bool ledge = parted(c[0], c[1], t[0], t[1]) || parted(c[2], c[3], t[2], t[3]) ||
                 parted(c[0], c[2], t[0], t[2]) || parted(c[1], c[3], t[1], t[3]);
    if (count == 0 || ledge != uLedges) { hide(); return; }

    // The height of the surface over each column; a dry one takes it from the water next to it, but not above its ground
    float h[4];
    bool shown[4];
    vec2 slope[4];
    int corner = int(CORNERS[k % 6].x) + 2 * int(CORNERS[k % 6].y);
    bool all = uLedges || !wet(c[corner]);   // else only the one this vertex is at
    for (int i = 0; i < 4; ++i)
    {
        h[i] = c[i].top;
        slope[i] = vec2(0.0);
        shown[i] = wet(c[i]);
        if (shown[i] && (all || i == corner)) h[i] = surfaceAt(t[i], c[i], slope[i]);
    }
    for (int i = 0; i < 4; ++i)
    {
        if (shown[i]) continue;
        float sum = 0.0, n = 0.0;
        for (int j = 0; j < 4; ++j)
            if (wet(c[j]) && !(uLedges && c[j].floor > c[i].top + 1.5 * uCell)) { sum += h[j]; n += 1.0; }
        if (n == 0.0) continue;
        h[i] = min(c[i].floor, sum / n);
        shown[i] = true;
    }

    vec2 local;     // in columns, from the middle of the first one
    float height;
    int own;        // the column whose water this is
    vFall = -1.0;
    vAlong = vLip = 0.0;
    vSide = 1.0;
    vec2 bend = vec2(0.0);   // out over the ledge
    if (!uLedges)
    {
        local = CORNERS[k];
        own = corner;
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
        if (dir.x * dir.y < 0.0) s = s.yx;   // mirrored: the other way round, so that its top stays its front
        for (int i = 0; i < 4; ++i)   // dry ones: from this water, not from what is above or below the ledge
            if (!wet(c[i]) && wet(c[own])) h[i] = min(c[i].floor, h[own]);
        bool joinedX = shown[side] && !parted(c[own], c[side], t[own], t[side]);
        bool joinedZ = shown[front] && !parted(c[own], c[front], t[own], t[front]);
        float reach = wet(c[own]) ? REACH : 0.5;   // from a dry one (the wall next to the ledge) nothing flows over
        local = vec2(own & 1, own >> 1) + dir * s * vec2(joinedX ? 0.5 : reach, joinedZ ? 0.5 : reach);
        height = h[own];
        bool x = s.x > 0.5 && joinedX, z = s.y > 0.5 && joinedZ;
        if (x && z) height = shown[across] && !parted(c[side], c[across], t[side], t[across]) && !parted(c[front], c[across], t[front], t[across])
            ? 0.25 * (h[0] + h[1] + h[2] + h[3]) : (h[own] + h[side] + h[front]) / 3.0;
        else if (x) height = 0.5 * (h[own] + h[side]);
        else if (z) height = 0.5 * (h[own] + h[front]);
        // It bends down before it falls
        if (s.x > 0.5 && over(c[own], c[side], t[own], t[side])) bend.x = dir.x;
        if (s.y > 0.5 && over(c[own], c[front], t[own], t[front])) bend.y = dir.y;
        if (bend != vec2(0.0))
        {
            vLip = 1.0;
            int beside = bend.x != 0.0 ? front : side;
            bool half_ = bend.x != 0.0 ? z : x;
            height -= BEND * (half_ && wet(c[beside]) ? 0.5 * (c[own].depth + c[beside].depth) : c[own].depth);
        }
    }
    else
    {
        // The curtain from one column to the next, half as wide as they are: the next square has the other half
        const ivec2 PAIRS[4] = ivec2[4](ivec2(0, 1), ivec2(2, 3), ivec2(0, 2), ivec2(1, 3));
        int e = (k - 24) / 6;
        ivec2 pair = PAIRS[e];
        if (over(c[pair.y], c[pair.x], t[pair.y], t[pair.x])) pair = pair.yx;
        Column low = c[pair.y];
        own = pair.x;
        if (!over(c[own], low, t[own], t[pair.y]) || low.ceiling <= c[own].floor || c[own].depth < 0.004) { hide(); return; }
        vec2 from = vec2(own & 1, own >> 1), to = vec2(pair.y & 1, pair.y >> 1);
        int beside = own ^ (e < 2 ? 2 : 1);
        vec2 aside = vec2(beside & 1, beside >> 1) - from;
        vec2 s = CORNERS[k % 6];
        float width = shown[beside] && !parted(c[own], c[beside], t[own], t[beside]) ? 0.5 : REACH;
        local = from + (to - from) * REACH + aside * s.x * width;
        float top = h[own], depth = c[own].depth;
        if (width == 0.5 && s.x > 0.5)
        {
            top = 0.5 * (top + h[beside]);
            if (wet(c[beside])) depth = 0.5 * (depth + c[beside].depth);
        }
        else if (s.x > 0.5) vSide = 0.0;
        top += 0.004 - BEND * depth;   // a little into the surface: no gaps between them
        height = mix(top, low.top - 0.02, s.y);
        vFall = top - height;
        vAlong = dot(local + vec2(origin), abs(aside)) * uCell;
    }

    vDepth = c[own].depth;
    vSlope = bend == vec2(0.0) ? slope[own] : -1.4 * normalize(bend);
    vFlow = wet(c[own]) ? flowAt(t[own]) : vec2(0.0);
    vLanding = aBlock.z > 0 && wet(c[own]) ? landingAt(t[own]) : 0.0;
    vWorldPos = uCorner + vec3((float(origin.x) + local.x - 0.5) * uCell, height, (float(origin.y) + local.y - 0.5) * uCell);
    vClip = uProjection * uView * vec4(vWorldPos, 1.0);
    gl_Position = vClip;

    // A thin sheet on a steep slope lies closer to the ground than the columns are fine: bumps of the ground would come
    // through as speckles. There it is drawn a little nearer than it is (the fragment shader fades it out where it is thin).
    vLift = 0.0;
    if (vFall < 0.0 && !uLedges)
    {
        vec3 toEye = uViewPos - vWorldPos;
        float far = length(toEye);
        vLift = min(uCell * 0.8 * smoothstep(0.35, 1.3, length(slope[own])), far * 0.2);
        vec4 nearer = uProjection * uView * vec4(vWorldPos + toEye / max(far, 1e-3) * vLift, 1.0);
        if (nearer.w > 0.0) gl_Position.z = nearer.z / nearer.w * vClip.w;
    }
}
