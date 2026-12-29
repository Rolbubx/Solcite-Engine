# Objects and assets

## Importing models

Drop an `.fbx`, `.gltf`, `.glb`, `.obj` or `.dae` file onto the editor. A file from outside the project is copied,
with its textures, into `Assets/Models/<name>/`.

- Textures are found next to the model, in sub-folders, under the artist's original path, or inside the file.
- Colour, normal and specular maps are used; for glTF also metallic-roughness, occlusion and emissive.
- A model that looks like it is in centimetres (larger than 40 units) is scaled by 0.01.
- Textures load on all CPU cores, and meshes with the same material are merged.

## Make objects from code

```csharp
using SolciteEngine.Utils;

public class BuildScene : Script
{
    public override void OnStart()
    {
        var crate = new GameObject(Primitives.Cube(), 2f, 0.5f, -3f) { Name = "Crate", Color = Color4.Orange };
        Scene.Add(crate);

        crate.SetTexture("Assets/Textures/crate.png");
        crate.OnUpdate = (self, dt) => self.RotateY(40f * dt);
        crate.AddChild(new GameObject(Primitives.Sphere(0.2f), 0f, 1.1f, 0f));

        crate.LookAt(Self);
        float distance = crate.DistanceTo(Self);
        bool touching = crate.Intersects(Self);   // boxes around them
        var clone = crate.Clone();                // shares the model
        Scene.Add(clone);
    }
}
```

`Game.SpawnModel("Assets/Models/tree.obj", position)` loads a model from a script.

## Object properties

`Name`, `Id`, `Tag`, `Enabled`, `Visible`, `Parent`, `Children`, `Position`, `X Y Z`, `Rotation`, `EulerAngles`,
`Scale`, `Color`, `Opacity`, `Material`, `CastShadow`, `ReceiveShadow`, `Wireframe`, `CullFace`, `Bounds`.

One mesh belongs to one object. To reuse a model, use `Clone()`.

## Materials

`obj.Material` is a PBR (metallic-roughness) material.

| Property | Meaning |
|---|---|
| `Metallic` | 0 plastic, wood, stone; 1 bare metal. -1 (default) uses the model's value |
| `Roughness` | 0 mirror, 1 matt. -1 (default) uses the model's value |
| `Emissive`, `EmissiveIntensity` | the surface glows; above 1 it blooms |
| `SpecularStrength` | reflection of non-metals (0.5 is normal) |
| `MetallicRoughnessMap` | green = roughness, blue = metallic |
| `OcclusionMap` | red = ambient occlusion |
| `EmissiveMap` | colour of the glow |

```csharp
Self.Material.Metallic = 1f;
Self.Material.Roughness = 0.25f;   // polished metal
```

Separate roughness-only or metalness-only images (FBX/OBJ) are not read yet.

### Material files

A material file (`.material`) holds these settings, a texture and a shader, and many objects can use it: change it once, they all change.

- **Make one**: right-click in the **Project** panel, **Material**. Or select an object and press **New material from this** in its **Material** section.
- **Use it**: drag it onto an object (in the view or the Hierarchy), or pick it in the object's **Material** list.
- **Edit it**: click it in the **Project** panel. Editing the material of an object that uses it edits the file too.
- **Detach**: pick **(its own)** in the list. The object keeps the values it had.
- Changes a script makes while playing stay on that object and are dropped on **Stop**.

## Prefabs

A prefab is a saved object with its children, material, shader, tag, collision and scripts.

- **Make one**: select an object, type a name in the Inspector's **Prefab** section, press **Save as prefab**.
- **Place copies**: in the **Project** panel, click one or drag it into the view.
- **Edit all copies**: change one, then **Apply**. Each keeps its name, place and rotation.
- **Revert** drops a copy's changes. **Unlink** detaches it.

```csharp
Game.SpawnPrefab("Enemy", new Vector3(0f, 1f, 0f));   // a prefab you saved as "Enemy"
```

## Packages

A package shares scripts, shaders and assets between projects: a zip named `SolcitePackage_<name>.zip`
(or `.solcitepackage`). Drop it on the editor window.

```
SolcitePackage_Fx.zip
  package.json     optional: { "version": "1.0", "description": "..." }
  Scripts/  Shaders/  Models/  Textures/  Sounds/  Prefabs/  Skybox/
```

- Each install is listed in `packages/<name>.json`. Installing again updates the package's own files.
- An existing file of yours is never overwritten.
- Programs (`.dll`, `.exe`) are refused.
- **Package scripts run in your game: only import packages you trust.**

## The Particles package

`packages-src/SolcitePackage_Particles.zip` adds the `ParticleEmitter` script and two shaders. Add the script to an
object and pick a preset (Fire, Smoke, Sparks, Explosion, Magic), or tune it in the Inspector. From code,
`emitter.Burst(30)` throws particles and `ParticleEmitter.Explode(scene, position)` plays one explosion.
