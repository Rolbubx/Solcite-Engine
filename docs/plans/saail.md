<!-- Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2. -->

# Plan: SAAIL (Solcite Adaptive Approximate Indirect Lighting)

Status: all five phases are implemented (see `docs/REFERENCE.md`, "SAAIL").

## Goal

Real-time diffuse indirect light everywhere, nothing baked and no box to place: a checkbox in the scene's Volume, off by
default. Built from published work (Lumen at SIGGRAPH 2021 and 2022; DDGI, Majercik et al. 2019) and the engine's own code.

## Phases

1. **Grids that follow the camera** (done). Three nested probe grids, each 4 times wider, blended at their edges. They move
   in whole probe steps with wrapped addressing, so only entering probes are redone, nearest and newest first, within a
   time budget. Grass and water receive the light.
2. **Distance fields** (done). A small signed distance field per static mesh, made in the background, cached on disk and shipped
   with built games. A compute shader merges them into a global field around the camera, one level per grid, updating only
   the regions that changed. Terrain from its heightmap; skinned meshes are skipped for now. Debug view of the field.
3. **Lighting cache** (done). The light leaving nearby surfaces: sun with shadows, point and spot lights, emissive, and last
   frame's indirect light for more bounces. Directional, so a wall lit outside does not glow inside. Includes surfaces
   behind the camera. Updates are spread over frames. Debug view of the cache.
4. **Traced probes** (done). Probes trace rays through the global field and read the cache where they hit, or the sky where they
   miss, in place of the 6 small renders. Blended over time, faster when the lighting changes.
5. **Detail** (done). Short screen-space traces first, then the field, so small objects get contact light. Filtered without
   smearing moving objects. A checkbox of its own (`Detail`), so SAAIL also works without it.

What needs OpenGL 4.3 (compute shaders, from phase 2 on) is greyed out on 4.1 with "Needs OpenGL 4.3". Phase 1 needs none
of it and stays as the way it works on 4.1.

## Where phase 1 lives

- `Core/SaailSettings.cs`: the settings, `Core/SaailGrids.cs`: grids and scheduling (CPU only, unit-tested)
- `Core/Renderer.Saail.cs`: captures, time budget, debug balls
- `Shaders/gi_probes.glsl`: the lookup, shared with irradiance volumes
- `tests/SolciteEngine.Tests/SaailTests.cs`

## Where phase 2 lives

- `Core/MeshDistanceField.cs`: measures a mesh, and its file; `Core/MeshFieldStore.cs`: background threads, disk cache
- `Core/GlobalField.cs` and `Shaders/field_merge.comp`: the merge. On the CPU, unit-tested: `Core/FieldBricks.cs` (which parts
  are out of date), `Core/FieldBodies.cs` (what moved), `Core/FieldAtlas.cs` (places in the texture of the meshes' fields)
- `Shaders/field.glsl`: reading and tracing the field, for phases 3 and 4; `Shaders/field_view.frag`: the debug view
- `Editor/Export/DistanceFieldExporter.cs`: the fields a game ships with
- `tests/SolciteEngine.Tests/DistanceFieldTests.cs`

Notes:

- A brick that just entered holds another place's distances until it is merged, normally within a frame or two.
- A surface counts as 0.6 of a point thick when traced (`fieldTrace`): a sheet between two rows of points would leak otherwise.
- Meshes stretched unevenly are exact if they are boxes. Others can be off beside their ends (a ball stretched 4 times: up to
  half a metre near its tips, under 0.2% of the points in the test scene).

## Where phase 3 lives

- `Core/LightingCache.cs`: the textures and both steps; `Core/SurfaceBodies.cs`: what changed (CPU only, unit-tested). Which
  bricks to redo comes from `Core/FieldBricks.cs`, as for the distance field
- `Shaders/cache_surfaces.vert/.geom/.frag` draws the objects into the cells, `Shaders/cache_resolve.comp` makes averages of it,
  `Shaders/cache_light.comp` lights them
- `Shaders/cache.glsl`: `cacheLight(level, p, n)`, the lookup for rays; `Shaders/cache_view.frag`: the debug view
- Shared with `lit.frag`: `sky_light.glsl`, `lights.glsl`, `smls_shadow.glsl`, `cloud_shadow.glsl`
- `Renderer.UpdateLightingCache` runs it after the probes; `tests/SolciteEngine.Tests/LightingCacheTests.cs`

Notes:

- A ray that hits: `fieldTrace`, `fieldNormal`, then `cacheLight` with the same level. `a = 0` means that no surface is known there.
- The light is in the units of `lit.frag`'s result, at intensity 1.
- Once probes read the cache and the cache reads the probes, light goes round in a loop: albedo below 1 keeps it finite.
- Filling a scene of thousands of objects draws each of them once per level and frame until all bricks are done. If that shows
  as a hitch on real hardware, draw equal objects as instances (`Core/InstanceBatcher.cs`).

## Where phase 4 lives

- `Core/ProbeTracer.cs`: the rays' buffer and both shaders. `Shaders/saail_trace.comp` places a probe, sends its rays and sums them
  up; `Shaders/saail_state.comp` tells the GPU which probes entered and how far they have come in
- `Renderer.TraceSaail`: the sky's picture, the cache, then as many probes as fit in the time. `UpdateSaail` keeps the pictures
  of phase 1 for OpenGL 4.1. Everything SAAIL has on the GPU is freed when it is turned off
- With rays, the shift layer of the probes' texture belongs to the GPU: the CPU only knows `SaailGrids.Shifts[i].W`

Notes:

- 64 rays (a group) per turn, one per texel of the 8x8 distance map; 2, 4 or 8 groups. The directions are fixed on purpose: a ray
  that finds other light than the last time means a change, and nothing else does. Do not rotate them at random.
- No probe is traced while bricks of the field or the cache still show another place (`Entering`), a few frames after a jump.
- `--gl41` gives the same scene with pictures instead of rays: a reference for the light, apart from skinned meshes.

## Where phase 5 lives

- `Core/SaailDetail.cs`: the depth of the scene at half the resolution, what moved, and the four steps below. `Renderer.UpdateSaailDetail`
  runs it just before the scene is drawn
- `Shaders/saail_detail_trace.comp` (rays), `saail_detail_blend.comp` (adds up over frames), `saail_detail_hold.comp` (drops
  light that is out of date), `saail_detail_filter.comp` (smooths, twice); shared: `saail_detail.glsl`
- `Shaders/saail_motion.vert/.frag`: where the points of moving objects were in the last frame
- `Shaders/gi_detail.glsl`: `giDetailed(ambient)`, how `lit.frag` takes it; only compiled where `SaailDetail.Possible`

Notes:

- The result is not a light but a change to the probes' light: what the rays found, and the share of the probes' that is left.
  So normal maps keep working at full resolution, and a point without a result simply keeps the light of the probes.
- Longer rays are not better: from 1.25 to 3 probe spacings the light in an open scene got further from a path tracer's, as the probes'
  light holds what the rays find too, smeared over all directions.
- A hit only takes the picture's light if the side it shows faces the ray: or the floor takes the light of a table's top.
- In the cache, a cell next to a thin wall may hold its sunlit outside. The light of a hit off screen is held to 4 times the probes'.
- There is no buffer of motion for the rest of the renderer: `TaaEffect` could use one like this step's.
