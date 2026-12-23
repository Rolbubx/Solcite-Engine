<!-- Proprietary (ASAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2. -->

# Plan: ASAIL (Advanced Solcite Approximate Indirect Lighting)

Status: all five phases are implemented. Their speed on a GTX 1060 is not measured yet.

## Goal

A mode of [SAAIL](saail.md) whose rays, at full length, meet the real triangles of the scene instead of its distance field:
sharper indirect shadows, no light through thin walls, right bounces from small things. Compute shaders (OpenGL 4.3), no
ray tracing hardware. SAAIL stays the default, and stays underneath: its probes give the further bounces and light water,
grass and transparent objects.

The card to aim for is a **GTX 1060** at 1080p: `Low` should take 4 ms or less.

## Phases

1. **Triangles for rays** (done). A tree of boxes per mesh, built in the background and cached on disk, one over the objects, a
   shader that walks them, and the `TriangleScene` debug view, which measures what rays cost.
2. **Light** (done). A `Mode` setting (`Standard`, `Advanced`), `--asail`, and full-length rays from the points on screen that take the
   place of the probes' light there. With a time budget: fewer rays when it is exceeded. Compared with a reference render.
3. **Noise** (done). Stronger smoothing over time and space; normal maps kept in the indirect light.
4. **Light at the hits** (done). A shadow ray to the sun, the colour from the material.
5. **The rest** (done). Export of the trees with a game, README. Collaboration, MCP and undo handle `Mode` like any setting.

If triangles are too slow: triangles for the first few metres, the distance field beyond.

## Where phase 1 lives

- `Core/TriangleTree.cs`: the tree of one mesh (surface area heuristic over bins), its layout for the GPU.
  Its files hold only how it divides the triangles; the rest follows from the mesh. For 396,000 triangles: 3.2 MB instead
  of 32, read in 0.2 s instead of built in 3
- `Editor/Export/TriangleTreeExporter.cs`: the files a game ships with
- `Core/TriangleTreeStore.cs`: builds trees on background threads; those of 5,000 triangles or more are kept in
  `%LocalAppData%/SolciteEngine/triangle-trees` (at most 1 GB)
- `Core/TriangleScene.cs`: all meshes in two GPU buffers, and the tree over the objects, made again when something moves
- `Shaders/triangles.glsl`: `traceTriangles(from, direction, most, any)`
- `Core/TriangleView.cs`, `Shaders/triangle_view.comp/.frag`: the debug view and its timings
- `tests/SolciteEngine.Tests/TriangleTreeTests.cs`: with `SOLCITE_GL_TESTS=1` the GPU's hits are compared with those of `TriangleBvh`

## Where phases 2 and 3 live

ASAIL is `Core/SaailDetail.cs` with `Far` set; the shaders it shares with SAAIL's detail are compiled with `ASAIL` defined.

1. `asail_surfaces.comp`: the surface at each point
2. `asail_rays.comp`: the rays (first `saail_find.glsl`'s march over the screen, then triangles), their light, and where it comes from
3. `saail_detail_blend.comp`: added up over time. Points without a ray this frame keep what they have
4. `saail_detail_hold.comp`: held to what the last frames found; how much the light varies
5. `saail_detail_filter.comp`: four runs, each wider, that stop where the light differs by more than chance explains
6. `gi_detail.glsl`: the result on the surface, with its normal map

`SaailDetail.PickRays` sets the number of rays from their measured time.

## Where phase 4 lives

- `Shaders/triangle_looks.glsl`: `lookOf(hit, width, color, glow)`. Each triangle holds its corners' places on the texture, in
  what was padding; `Core/TriangleScene.cs` sends the materials when they change, and the colours of painted meshes
- `Core/SurfaceTextures.cs`: small copies of all colour and glow textures in one array (87 KB each, at most 256)
- `Core/LightingCache.cs`, `cache_light.comp`: with ASAIL the cache keeps a second set of cells: the light that falls on a
  surface, without the sun's and without the surface's colour
- `asail_rays.comp`, `lightOf`: colour x (that light + the sun, if a ray to it is free) + glow

In a room lit by the sun between slats, behind the camera, this took the brightness from 79 % to 100 % of the reference and
nearly halved the error (10.0 to 5.6 steps of 255). In `--testroom`, lit by a lamp, there is nothing to gain (4.2
to 4.7 at `Low`): a lamp's light still comes from the cells.

What the comparison with a reference (a path tracer for `--testroom`) taught:

- Clamping and smoothing that treat bright and dark alike by value lose light: most rays find little, a few much. Asking less
  of outliers and allowing for the variance of both texels brought the brightness from 85 % to 96 - 103 % of the reference.
- Every 4 x 4 points share an evenly spread set of directions. Without it blotches stay; with a set that is not exactly even,
  the same error everywhere looks like light.
- The variance must not shrink in the smoothing as if neighbours were independent, or later runs keep the spots of earlier ones.

Notes:

- Longer rays made SAAIL's detail worse because the probes' light, which stayed, holds what they find too. ASAIL replaces that light.
- 200 different shapes, 908,000 triangles, took 102 MB. A mesh of more than 400,000 triangles goes in as a simplified version.
- A tree is at most 32 levels deep and the one over the objects 20, so that the shader's stack cannot overflow.
- Software rendering (llvmpipe) does not time compute shaders: the view then says "Measuring the GPU..." or shows next to nothing.
- Left out for now: models with bones, transparent objects; cut-out leaves count as solid. Edited meshes and terrains keep their
  last shape until they rest for 10 frames.
