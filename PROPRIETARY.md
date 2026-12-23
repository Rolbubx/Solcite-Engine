# Proprietary components

The components below are **Proprietary** under part 2 of the [LICENSE](LICENSE). You can use them inside SolciteEngine and in
the games you make with it, but you cannot take them out, copy them, change them or use them in anything else.

A file is also Proprietary when its header says so, even if it is missing from this list.

To make another feature Proprietary: put `Proprietary (NAME)` in the header of its files, and add it here.

## SAAIL: Solcite Adaptive Approximate Indirect Lighting

- `SolciteEngine/Core/Renderer.Saail.cs`
- `SolciteEngine/Core/SaailDetail.cs`
- `SolciteEngine/Core/SaailGrids.cs`
- `SolciteEngine/Core/SaailSettings.cs`
- `SolciteEngine/Core/GlobalField.cs`
- `SolciteEngine/Core/FieldAtlas.cs`
- `SolciteEngine/Core/FieldBodies.cs`
- `SolciteEngine/Core/FieldBricks.cs`
- `SolciteEngine/Core/MeshDistanceField.cs`
- `SolciteEngine/Core/MeshFieldStore.cs`
- `SolciteEngine/Core/LightingCache.cs`
- `SolciteEngine/Core/SurfaceBodies.cs`
- `SolciteEngine/Core/ProbeTracer.cs`
- `SolciteEngine/Editor/Export/DistanceFieldExporter.cs`
- `SolciteEngine/Shaders/saail_detail.glsl`
- `SolciteEngine/Shaders/saail_detail_blend.comp`
- `SolciteEngine/Shaders/saail_detail_filter.comp`
- `SolciteEngine/Shaders/saail_detail_hold.comp`
- `SolciteEngine/Shaders/saail_detail_trace.comp`
- `SolciteEngine/Shaders/saail_find.glsl`
- `SolciteEngine/Shaders/saail_motion.frag`
- `SolciteEngine/Shaders/saail_motion.vert`
- `SolciteEngine/Shaders/saail_probes.frag`
- `SolciteEngine/Shaders/saail_probes.vert`
- `SolciteEngine/Shaders/saail_state.comp`
- `SolciteEngine/Shaders/saail_trace.comp`
- `SolciteEngine/Shaders/field.glsl`
- `SolciteEngine/Shaders/field_merge.comp`
- `SolciteEngine/Shaders/field_view.frag`
- `SolciteEngine/Shaders/field_view.vert`
- `SolciteEngine/Shaders/cache.glsl`
- `SolciteEngine/Shaders/cache_light.comp`
- `SolciteEngine/Shaders/cache_resolve.comp`
- `SolciteEngine/Shaders/cache_surfaces.frag`
- `SolciteEngine/Shaders/cache_surfaces.geom`
- `SolciteEngine/Shaders/cache_surfaces.vert`
- `SolciteEngine/Shaders/cache_view.frag`
- `SolciteEngine/Shaders/gi_detail.glsl`
- `tests/SolciteEngine.Tests/SaailTests.cs`
- `tests/SolciteEngine.Tests/DistanceFieldTests.cs`
- `tests/SolciteEngine.Tests/LightingCacheTests.cs`
- `docs/plans/saail.md`

## ASAIL: Advanced Solcite Approximate Indirect Lighting

- `SolciteEngine/Core/TriangleScene.cs`
- `SolciteEngine/Core/TriangleTree.cs`
- `SolciteEngine/Core/TriangleTreeStore.cs`
- `SolciteEngine/Core/TriangleView.cs`
- `SolciteEngine/Core/SurfaceTextures.cs`
- `SolciteEngine/Editor/Export/TriangleTreeExporter.cs`
- `SolciteEngine/Shaders/asail_rays.comp`
- `SolciteEngine/Shaders/asail_surfaces.comp`
- `SolciteEngine/Shaders/surface_texture.comp`
- `SolciteEngine/Shaders/triangle_looks.glsl`
- `SolciteEngine/Shaders/triangle_view.comp`
- `SolciteEngine/Shaders/triangle_view.frag`
- `SolciteEngine/Shaders/triangles.glsl`
- `tests/SolciteEngine.Tests/TriangleTreeTests.cs`
- `docs/plans/asail.md`

## SAOS: Solcite Advanced Optimization System

- `SolciteEngine/Core/ClusterCuller.cs`
- `SolciteEngine/Core/ClusterLod.cs`
- `SolciteEngine/Core/ClusterStreamer.cs`
- `SolciteEngine/Core/SoftwareRasterizer.cs`
- `SolciteEngine/Core/StreamedMesh.cs`
- `SolciteEngine/Core/RangeAllocator.cs`
- `SolciteEngine/Core/MeshLodCache.cs`
- `SolciteEngine/Editor/Export/LodCacheExporter.cs`
- `SolciteEngine/Shaders/cluster_cull.comp`
- `SolciteEngine/Shaders/cluster_raster.comp`
- `SolciteEngine/Shaders/software_surface.glsl`
- `SolciteEngine/Shaders/software_surface.vert`
- `tests/SolciteEngine.Tests/ClusterCullerTests.cs`
- `tests/SolciteEngine.Tests/ClusterLodTests.cs`
- `tests/SolciteEngine.Tests/ClusterOcclusionTests.cs`
- `tests/SolciteEngine.Tests/ClusterStreamingTests.cs`
- `tests/SolciteEngine.Tests/SoftwareRasterizerTests.cs`
- `tests/SolciteEngine.Tests/LodCacheTests.cs`
- `docs/plans/cluster-streaming.md`

## Files shared with the rest of the engine

Some other files contain a part of these components, such as `SolciteEngine/Core/Renderer.cs`,
`SolciteEngine/Core/IrradianceMaps.cs`, `SolciteEngine/Core/ProbePlacement.cs`, `SolciteEngine/Shaders/lit.frag` and
`SolciteEngine/Shaders/gi_probes.glsl`. In those files, only the code that exists for SAAIL, ASAIL or SAOS is Proprietary. The
rest is under part 1 of the license.
