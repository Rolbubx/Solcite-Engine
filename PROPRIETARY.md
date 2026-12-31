# Proprietary components

The components below are **Proprietary** under part 2 of the [LICENSE](LICENSE). You can use them inside SolciteEngine and in
the games you make with it, but you cannot take them out, copy them, change them or use them in anything else. One exception: for your own game, you may change
SAAIL and ASAIL to fix bugs or to optimise them, but not redistribute them outside that game (part 2.1 e of the license).

Every proprietary file is listed here, and says so in its header.

To make another feature Proprietary: put `Proprietary (NAME)` in the header of its files, and list them here.
This never applies to what someone else contributed (part 3 of the license).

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

## SMLS: Solcite Multiple Light System

- `SolciteEngine/Core/Renderer.Smls.cs`
- `SolciteEngine/Core/SmlsAtlas.cs`
- `SolciteEngine/Core/SmlsCache.cs`
- `SolciteEngine/Shaders/smls_shadow.glsl`
- `tests/SolciteEngine.Tests/SmlsTests.cs`

## Files shared with the rest of the engine

Only the regions below are Proprietary in these files. The rest of each file is under part 1 of the license. Lines are those
of the version of the file next to this list; if they no longer match, the names decide.

Single statements elsewhere that only call these components, hold their settings or switch them on are not Proprietary.

| File | Lines | Component | Region |
|---|---|---|---|
| `SolciteEngine/Core/Renderer.cs` | 58 to 60 | SAOS | fields `_clusterCuller`, `_software` and `_streamer` |
| `SolciteEngine/Core/Renderer.cs` | 171 to 236 | SAOS | from `GpuClusters` to `Cones`, with their comments |
| `SolciteEngine/Core/Renderer.cs` | 428 to 439 | SAOS | in `Render`: starting the cluster culler and geometry streaming |
| `SolciteEngine/Core/Renderer.cs` | 530 to 536 | SAOS | in `Render`: starting cluster occlusion and the software rasterizer |
| `SolciteEngine/Core/Renderer.cs` | 604 to 610 | SAOS | in `Render`: the end of the cluster frame |
| `SolciteEngine/Core/Renderer.cs` | 727 to 787 | SAOS | from `_streaming` to the end of `DrawRejectedClusters` |
| `SolciteEngine/Core/Renderer.cs` | 1572 to 1576 | SAOS | `ClusterError` |
| `SolciteEngine/Core/Mesh.cs` | 39 to 61 | SAOS | from `Clusters` to `_clusterStart` |
| `SolciteEngine/Core/Mesh.cs` | 77 to 122 | SAOS | from `LoadOrBuildLevels` to the end of `SetLevels` |
| `SolciteEngine/Core/Mesh.cs` | 135 to 195 | SAOS | from `StartStreaming` to the end of `DropFull` |
| `SolciteEngine/Core/Mesh.cs` | 216 to 224 | SAOS | `WholeLodFor` |
| `SolciteEngine/Core/Mesh.cs` | 450 to 504 | SAOS | from `UpdateCut` to the end of the two `DrawIndirect` |
| `SolciteEngine/Core/GameObject.cs` | 232 to 300 | SAOS | from `_cuts` to the end of `SelectClusters` |
| `SolciteEngine/Core/GameObject.cs` | 304 to 307 | SAOS | in `DrawPart`: everything but the last line of code |
| `SolciteEngine/Core/GameObject.cs` | 694 to 708 | SAAIL | `DrawSurfaces` |
| `SolciteEngine/Core/GameObject.cs` | 732 to 748 | SAOS | `DrawClusterColors` |
| `SolciteEngine/Core/GameObject.cs` | 876 to 883 | SAAIL | from `PlaceBefore` to `RememberPlace` |
| `SolciteEngine/Core/MeshLod.cs` | 40 to 41 | SAOS | `MinClusteredTriangles` |
| `SolciteEngine/Core/MeshLod.cs` | 109 to 184 | SAOS | `Split`, `Reduce`, `Partition` and `Cone` |
| `SolciteEngine/Core/InstanceBatcher.cs` | 187 to 193 | SAOS | in `DrawInstances`: the first `if` block |
| `SolciteEngine/Core/OcclusionCuller.cs` | 43 to 48 | SAOS | `Pyramid`, `_latest` and `_latestFrame` |
| `SolciteEngine/Core/OcclusionCuller.cs` | 112 to 142 | SAOS | from `Latest` to the end of `Remember` |
| `SolciteEngine/Core/IrradianceMaps.cs` | 104 to 111 | SAAIL | `SetShifts` |
| `SolciteEngine/Shaders/lit.frag` | 1 to 4 | SAOS | the `SOFTWARE_RASTER` branch that includes `software_surface.glsl`, with the comment above it |
| `SolciteEngine/Shaders/lit.frag` | 320 to 322 | SAOS | in `main`: the `SOFTWARE_RASTER` branch that calls `softwareSurface` |
| `SolciteEngine/Shaders/lit.frag` | 458 to 459 | SAOS | in `main`: the `SOFTWARE_RASTER` branch of the puddles |
| `SolciteEngine/Shaders/gi_probes.glsl` | 78 to 91 | SAAIL | `giReceived`, with its comment |
| `SolciteEngine/Shaders/gi_probes.glsl` | 170 | SAAIL | in `gridLight`: the `uGiLevels > 1` line |
| `SolciteEngine/UI/DebugUI.cs` | 58 to 77 | ASAIL | `DrawTriangleReport` |
| `SolciteEngine/UI/DebugUI.cs` | 764 to 798 | SAAIL, ASAIL | `DrawSaail` |
| `SolciteEngine/Program.cs` | 262 to 283 | SAOS | `AddDenseMeshes` |
| `SolciteEngine/Core/LightTree.cs` | 23 to 27 | SMLS | `LightShadow`, with its comment |
