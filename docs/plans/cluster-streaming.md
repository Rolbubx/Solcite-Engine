<!-- Proprietary (SAOS). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2. -->

# Plan: cluster streaming (SAOS phase 5)

Status: **implemented**, together with a software rasterizer. The [reference](../REFERENCE.md#performance) describes what
was built. The rest of this page is the original plan; what differs from it:

- The pool holds groups of clusters of any size (`RangeAllocator`), not pages of 256 KB.
- Groups are put together from the mesh in system memory, not read from the disk cache, whose files only gained the
  groups' numbers.
- Vertices take 40 bytes rather than 28, with full-precision texture coordinates, and only in the pool.
- The shader asks for every group the view needs at once, not only the next finer one, so detail arrives in a few frames.
- When the pool is too small for the view, the error allowed rises for all meshes (`ClusterStreamer.Strain`).
- It is on by default: `Renderer.GeometryStreaming`.

## Summary

Streaming keeps in video memory only the clusters the camera needs. It is worth building for scenes whose **unique**
geometry does not fit; no scene measured so far comes close. The recommendation is to shrink what is stored first
(stages A and B, no streaming), and to build streaming (C and D) when a real scene needs it.

## What a big mesh costs today

Video memory, in MB (vertex: 60 bytes):

| Mesh | Triangles | Vertices | Full indices | Whole levels | Cluster indices | Cluster data | Total |
|---|---|---|---|---|---|---|---|
| Reef scan | 956k | 45.9 | 10.9 | 10.0 | 22.2 | 1.5 | **90.5** |
| Dirt road, part 1 | 94k | 11.7 | 1.1 | 1.0 | 2.3 | 0.2 | **16.3** |
| Generated terrain | 205k | 5.9 | 2.3 | 2.3 | 4.7 | 0.3 | **15.5** |

Copies of a mesh cost nothing more. On a 6 GB card there is room for dozens of different meshes like the reef.

What one view needs of the reef's hierarchy, at one pixel of error, 1080p (of 15,841 clusters):

| Camera distance, in mesh radii past 0.6 | 0 | 0.3 | 1 | 4 | 16 |
|---|---|---|---|---|---|
| Clusters in the cut | 6,260 | 5,473 | 3,549 | 2,410 | 1,581 |
| MB, if each cluster has its own vertices | 48 | 43 | 30 | 22 | 15 |

This counts the whole cut, out-of-view parts included. Giving each cluster its own vertices, which pages need, repeats
vertices (2.6 times for the reef, at most: a page can share some), so **the paged reef with everything loaded is 130 MB,
more than today's 90**. Streaming pays off only once most of a mesh is *not* loaded.

It does not reduce system memory: `Mesh.Vertices` and `Mesh.Indices` stay, for physics, ray casts, distance fields and the
editor.

## Stage A: smaller vertices (no streaming)

28 bytes instead of 60: position 3 floats, normal and tangent 10-10-10-2, UV 2 half floats, colour 4 bytes. OpenGL decodes
these by itself, so **no shader changes**, custom ones included. Positions stay exact, so no new cracks.

- Reef: vertices 45.9 to 21.4 MB.
- Risk: half-float UVs lose precision on heavily tiled meshes. Keep float UVs for a mesh whose UVs leave [-8, 8].
- `Vertex` (public API) is unchanged; only the upload converts.

## Stage B: store the finest triangles once (no streaming)

The leaf clusters are the full mesh in another triangle order, and are the first entries of `ClusterLod.Indices`. Level 0
can point at them, and the full index buffer goes (reef: 10.9 MB). To check: nothing may rely on the triangle order of
level 0 on the GPU.

A and B together take the reef from 90 to about 55 MB, for a small fraction of the work of streaming.

## Stage C: pages, all loaded

A format change with no streaming yet, so it can be checked for identical pictures.

- **Unit of loading: a group** (the clusters simplified together). The cut may only change group by group, or cracks open.
- **Pages** of 256 KB, each holding whole groups that are close together in the mesh: compact vertices and 16-bit indices
  local to each cluster.
- **One pool** of page slots (a vertex buffer and an index buffer) for all meshes. A cluster's draw command gets its
  `firstIndex` and `baseVertex` from its page's slot; `cluster_cull.comp` already writes both fields.
- **Roots always loaded** (reef: 981 clusters, 109k triangles), so there is always something to draw.
- **Whole-mesh levels** of a clustered mesh currently index the full vertex buffer, which would keep all of it loaded.
  Each needed level gets a compact vertex copy of its own; the fine ones are dropped, the clusters cover them.
- The disk cache writes the pages (`FormatVersion` and `BuildVersion` go up), and **Compile** ships them.

## Stage D: streaming

**The cut with missing pages.** Each cluster knows the group it belongs to (`own`, loaded or not) and the group it was made
from (`finer`):

```
draw = loaded(own)
   and (errorHidden(cluster) or not loaded(finer))
   and not errorHidden(parent)
```

The parent's clusters see the same `loaded(own)` as their `finer`, so exactly one side draws, and there is no crack, as
long as **a group is loaded only when every coarser group above it is** (load parents first, evict children first). The same
rule goes in `ClusterLod.Select`, so the CPU path (transparent, basic view) agrees.

**Requests.** When a cluster would not be fine enough and `finer` is not loaded, the compute shader notes the group and how
far off the error is. The list is read back with fences, as the triangle count is now, so it is 1 to 3 frames late and
never waits for the GPU. Every pass asks, camera first.

**Loading.** A background thread reads pages from the cache file; the main thread uploads at most a few MB per frame.
Least recently wanted pages are evicted when the pool is full. Loaded bits change **only at the start of a frame**, so the
early and late occlusion passes, and all shadow passes, see the same cut.

**Settings.** `Renderer.ClusterStreaming` (off by default at first), a pool size in MB, and pool use and pending pages in
the F2 window.

**Without compute shaders** (OpenGL 4.1, macOS): everything is loaded, as today.

## What the player would see

- After a camera cut or a teleport, coarse geometry for a few frames, then it sharpens.
- A pool too small for the view shows as coarse patches, never as holes.
- A screenshot or a test needs "load everything this view wants, then draw".

## Tests

- No window needed: with random loaded sets (closed upwards), every cut is a closed surface.
- GPU: the shader and `ClusterLod.Select` pick the same clusters with the same loaded set.
- GPU: with a pool that holds everything, pictures are identical with streaming on and off.
- GPU: with a tiny pool, no holes while the camera flies through.
- A damaged or cut-short page file is rejected, as `.lod` files are today.

## Effort and order

| Stage | Size | Stands on its own | Gain |
|---|---|---|---|
| A | small | yes | about half the vertex memory |
| B | small | yes | about 12% of a clustered mesh |
| C | large | yes, no visible gain | none (costs memory) |
| D | large | needs C | memory follows the view |

## Not covered

Streaming textures (often the larger share of video memory in real scenes), skinned meshes (not clustered), terrain,
system memory, and a software rasterizer (out of scope).
