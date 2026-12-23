// Proprietary (ASAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
// The triangles of the scene, for rays (Core/TriangleScene.cs): a tree of boxes over the objects, and one per mesh in its own
// space, over its triangles. Walked with a short stack, the closer box first. Needs OpenGL 4.3, in a compute shader.
struct TreeNode
{
    vec3 leftMin;      // links: from 0 up another node, below 0 a leaf, ~(first << 3 | count - 1)
    int left;
    vec3 leftMax;
    int right;
    vec3 rightMin;
    int pad0;
    vec3 rightMax;
    int pad1;
};

struct TreeTriangle   // a corner and the edges from it; where the corners are on the texture, as halves
{
    vec3 a;
    uint uvA;
    vec3 ab;
    uint uvB;
    vec3 ac;
    uint uvC;
};

struct TreeInstance
{
    vec4 toLocalX, toLocalY, toLocalZ;   // each a coordinate in the mesh's space: dot(it, vec4(p, 1))
    int nodeStart;
    int triangleStart;
    int id;
    int shadow;     // 0 = lets shadow rays through
};

layout(std430, binding = 4) readonly buffer TreeNodes { TreeNode treeNodes[]; };
layout(std430, binding = 5) readonly buffer TreeTriangles { TreeTriangle treeTriangles[]; };
layout(std430, binding = 6) readonly buffer TreeInstances { TreeInstance treeInstances[]; };
layout(std430, binding = 7) readonly buffer TreeTop { TreeNode treeTop[]; };
uniform int uTreeInstances;

#define TREE_STACK 56              // TriangleTree.MaxDepth + TriangleScene.MaxTopDepth, and the two marks below
#define TREE_END 0x7fffffff        // nothing left
#define TREE_OUT 0x7ffffffe        // back from a mesh to the objects

struct TreeHit
{
    float t;        // how far, in lengths of the ray's direction; below 0 = nothing
    vec3 normal;    // of the triangle, towards where the ray comes from
    int id;         // the object part it belongs to: TriangleScene's number of it...
    int instance;   // ...and where it is in treeInstances
    int triangle;
    vec2 at;        // how far along its two edges
};

vec3 treeInverse(vec3 d)
{
    return 1.0 / mix(d, vec3(1e-20), lessThan(abs(d), vec3(1e-20)));
}

// Where a ray enters a box, or 1e38 if it does not before most
float treeBox(vec3 low, vec3 high, vec3 from, vec3 inverse, float most)
{
    vec3 a = (low - from) * inverse, b = (high - from) * inverse;
    vec3 near3 = min(a, b), far3 = max(a, b);
    float near = max(max(near3.x, near3.y), max(near3.z, 0.0));
    float far = min(min(far3.x, far3.y), far3.z) * 1.0000005;   // rounding must not lose a hit at the edge (Ize 2013)
    return near <= far && near < most ? near : 1e38;
}

// The closest triangle within most lengths of d; with any = true the first one found, for shadows
TreeHit traceTriangles(vec3 from, vec3 d, float most, bool any)
{
    TreeHit hit = TreeHit(-1.0, vec3(0.0), -1, -1, -1, vec2(0.0));
    if (uTreeInstances == 0) return hit;
    int stack[TREE_STACK];
    stack[0] = TREE_END;
    int top = 1, node = 0, instance = -1, nodeStart = 0, triangleStart = 0, found = -1, triangle = -1;
    vec2 at = vec2(0.0);
    vec3 o = from, dir = d, inverse = treeInverse(d), normal = vec3(0.0);
    while (node != TREE_END)
    {
        if (node == TREE_OUT)
        {
            instance = -1;
            o = from;
            dir = d;
            inverse = treeInverse(d);
        }
        else if (node >= 0)
        {
            TreeNode n;
            if (instance < 0) n = treeTop[node]; else n = treeNodes[nodeStart + node];
            float l = treeBox(n.leftMin, n.leftMax, o, inverse, most), r = treeBox(n.rightMin, n.rightMax, o, inverse, most);
            if (l < 1e38 || r < 1e38)
            {
                bool leftFirst = l <= r;
                if (max(l, r) < 1e38) stack[top++] = leftFirst ? n.right : n.left;
                node = leftFirst ? n.left : n.right;
                continue;
            }
        }
        else if (instance < 0)
        {
            instance = ~node >> 3;
            TreeInstance inside = treeInstances[instance];
            if (any && inside.shadow == 0)
            {
                instance = -1;
                node = stack[--top];
                continue;
            }
            nodeStart = inside.nodeStart;
            triangleStart = inside.triangleStart;
            // Not made unit length, so that distances stay those of the world
            o = vec3(dot(inside.toLocalX, vec4(from, 1.0)), dot(inside.toLocalY, vec4(from, 1.0)), dot(inside.toLocalZ, vec4(from, 1.0)));
            dir = vec3(dot(inside.toLocalX.xyz, d), dot(inside.toLocalY.xyz, d), dot(inside.toLocalZ.xyz, d));
            inverse = treeInverse(dir);
            stack[top++] = TREE_OUT;
            node = 0;
            continue;
        }
        else
        {
            int first = triangleStart + (~node >> 3), count = (~node & 7) + 1;
            for (int i = first; i < first + count; ++i)
            {
                // Moeller and Trumbore 1997
                vec3 ab = treeTriangles[i].ab, ac = treeTriangles[i].ac;
                vec3 p = cross(dir, ac);
                float det = dot(ab, p);
                if (det == 0.0) continue;
                vec3 s = (o - treeTriangles[i].a) / det;
                float u = dot(s, p);
                if (u < 0.0 || u > 1.0) continue;
                vec3 q = cross(s, ab);
                float v = dot(dir, q), t = dot(ac, q);
                if (v < 0.0 || u + v > 1.0 || t <= 0.0 || t >= most) continue;
                most = t;
                found = instance;
                triangle = i;
                at = vec2(u, v);
                normal = cross(ab, ac);
                if (any) break;
            }
            if (any && found >= 0) break;
        }
        node = stack[--top];
    }
    if (found < 0) return hit;
    TreeInstance on = treeInstances[found];
    normal = normalize(normal);   // tiny triangles, scaled up: their product alone can be too small to go on with
    normal = normalize(normal.x * on.toLocalX.xyz + normal.y * on.toLocalY.xyz + normal.z * on.toLocalZ.xyz);
    return TreeHit(most, dot(normal, d) > 0.0 ? -normal : normal, on.id, found, triangle, at);
}
