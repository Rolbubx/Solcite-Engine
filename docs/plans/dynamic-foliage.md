# Plan: dynamic foliage (bone-driven wind sway)

Status: phases 1 and 2 are implemented (see `docs/REFERENCE.md`, "Dynamic foliage"). Phases 3 and 4 are not.

Difference from the plan: the sway is a separate layer inside `SkeletonPose`, so it works with `Animator` in any order.

## Goal

Import a model with bones, mark it as foliage, and its bones sway like a real tree or plant:
the trunk barely moves, branches lag and bend more, twigs and leaves flutter. No animation clip needed.

## What the engine already has

- `Skeleton` (shared per model) and `SkeletonPose` (per object) produce the bone matrices.
- `lit.vert` and `depth.vert` both skin with `uBones[128]`, so a posed tree moves in the main pass,
  shadows and reflections with **no shader change**.
- `GrassLayer` has its own wind (direction, strength, speed) and a travelling gust wave.
- `Shaders/Custom/Sway.shader` bends by height only. It ignores bones, and `depth.vert` has no custom
  vertex hook, so its shadows stay still.

## Approach

Pose the bones procedurally on the CPU, then let the existing GPU skinning do the rest.

The alternative is computing the sway in the vertex shader from pivot data. It scales to large forests,
but touches every shader path and needs extra per-vertex data. Revisit it in phase 4.

## Design

### `Core/Wind.cs` (`scene.Wind`)
Direction, strength, speed, gustiness. One wind for all foliage. Grass keeps its own settings for now.

### `Core/FoliageRig.cs` (built once per model, shared)
For every bone:
- **depth** from the first bone that branches (trunk = 0, branch = 1, twig = 2...)
- **length** to its children, and **size of its subtree**
- **stiffness**, derived from those: thick, low, many children = stiff; thin tips = loose
- **phase**, hashed from the bone, so branches do not move in step

The root and any non-bone nodes (armature object, meshes) are never rotated.

### `Core/FoliageSway.cs` (per object, `obj.Foliage`, null when off)
Settings: stiffness multiplier, flutter amount, phase offset (seeded from position).

Each frame, per bone:
1. `gust` = the same kind of travelling wave the grass uses, sampled at the object's position.
2. `bend` = downwind lean * gust / stiffness, plus a slow oscillation, delayed with depth.
3. `flutter` = small fast rotation, tips only.
4. Turn the world wind axis into the parent bone's space and apply the rotation around the bone's own pivot,
   on top of the rest rotation. Children inherit it, which gives the natural whip.

Angles are clamped, and rotation only (no translation or scale), so branches never stretch.

This is a system ticked by the scene, not a `Script`, so it also previews in the editor.

### Order with `Animator`
`Animator.Evaluate` resets the pose. Wind must be applied after it, as a layer on top, and `Pose.Update()`
must run once per frame before the shadow, reflection and main passes.

## Editor and project integration

- On importing a model with bones: offer **Import as foliage**. Also a checkbox in the object inspector.
- When foliage is on: collision defaults to the current rest-pose mesh (leaves do not move physically);
  offer "no collision" for bushes and plants.
- Persist everywhere the object's state goes: scene save / undo (`SceneCapture`), export
  (`ObjectsExporter`), collaboration (`CollabSync`), MCP tools, `docs/REFERENCE.md`.

## Phases

1. **Core sway**: `Wind`, `FoliageRig`, `FoliageSway`, scene tick, unit tests on the maths (headless).
2. **Editor**: import option, inspector, wind settings, save / export / undo / collab.
3. **Interaction**: player pushes bushes aside (like grass `PlayerBendRadius`), with damped springs
   so they swing back.
4. **Forests**: share a few phase-shifted poses between copies of a model, stop updating far trees,
   instanced painting with a brush.

## Risks to check first

- **128 bones per mesh** (`MeshSkin.MaxBones`). Detailed tree rigs often exceed it, and the extra bones are
  dropped with a warning. Likely fix: split the mesh by bone set at import.
- **Bounds of skeletal models** come from raw mesh vertices and ignore node transforms. Height and pivots for
  the rig must come from posed bone positions. Test with FBX files (scaled or rotated armatures).
- **Culling**: `AnimatedBounds` adds 50% margin, which should cover sway. Confirm for tall thin trees.
- **TAA / motion blur**: there is no velocity buffer, so fine leaf flutter may ghost slightly.
- **CPU cost**: bone maths plus a matrix upload per part, per object, every frame. Measure with about
  200 trees before deciding on phase 4.

## Tests

- Zero wind leaves the bind pose exactly.
- The root never moves; bone lengths are unchanged under strong wind.
- Tips move more than the trunk.
- Same time and position give the same pose.

## Open questions

1. Are your trees rigged with a real bone hierarchy (trunk, branches, twigs)? A sample model would settle
   the stiffness rules.
2. Should grass switch to `scene.Wind` too?
3. Is hand-placed foliage enough at first, or is brush-painting forests needed early?
