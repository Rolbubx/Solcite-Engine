# Performance

Press **F2** to see what is drawn and what it costs (in a built game: Debug builds only). The engine does all of this by itself.

## Solcite debug (F3)

An overlay at the top right of the picture, in the editor and in Debug builds (never in a Deploy build). **F3** goes from
compact (frame rate and frame time) to full to off. Full shows a graph of the last 180 frames, the scene, its actors,
the post effects switched on, memory, the scripts with their time per frame (OnStart, OnUpdate, OnFixedUpdate and
OnLateUpdate), the triangles on camera (flowing water is not counted) and the last warnings and errors. **Copy report**
or **Shift+F3** puts it all on the clipboard as text.

## Resolution

When the graphics card cannot hold 60 fps, the scene is drawn smaller (down to 60 %) and scaled back up. The UI
stays sharp. `--renderscale 0.7` fixes one scale; `--off DynamicResolution` turns it off. It needs TAA.

## Shadows

The two far sun shadow maps are drawn every 2nd and 4th frame, or at once when something in them changes.
`--off Staggering` draws all four every frame.

## Fewer triangles

- **Levels of detail**: imported meshes of 500 triangles or more get up to five simpler versions.
- **Clusters**: static meshes of 50,000 triangles or more pick detail part by part, without cracks.
- **SAOS** (OpenGL 4.3): the graphics card picks the clusters, skips hidden or back-facing ones, draws tiny
  triangles with compute shaders, and loads geometry as needed (up to 512 MB).
- **Cache**: these levels are built once, kept on disk and shipped by Save.

Levels of detail are not available on macOS, and terrain has none.

## Less work

- **Instancing**: identical opaque objects are drawn in one call.
- **Culling**: objects out of view or hidden behind others are skipped.
- **Depth prepass**: starts by itself in leafy scenes.

The debug window and the editor's **View** menu switch GPU clusters, occlusion, the software rasterizer, streaming
and the prepass. `--off Software`, `--off Streaming`, `--off Prepass` do it from the command line.

## Texture compression (SATS)

With OpenGL 4.3, model textures use a quarter of the video memory. A texture shows at once, is compressed in the
background and then swapped. Results are cached (up to 2 GB) and Save ships them. UI images, LUTs, decal images
and very small textures stay uncompressed.

## Speed tests

`--meshes N`, `--dense N` and `--lights N` start test scenes. `--novsync` removes the frame rate cap.
