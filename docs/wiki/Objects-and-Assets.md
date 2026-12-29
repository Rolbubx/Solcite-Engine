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

A package shares scripts, shaders and assets between projects. The **Packages** button of the toolbar (the down arrow)
lists those you can install and those the project has, and removes them.

Every package goes into its own folder, `Third-party/<name>` in the Project panel. **Remove** moves it to
`backups/Trash`. Installing it again updates it, and the version before goes to the Trash too, with what you changed in it.

### Make one

Right-click a folder in the Project panel and choose **Export as package...**. The file is written to
`exports/SolcitePackage_<name>.zip` in the project, with every script, shader and asset of the folder. The Console says
when the folder uses something that is outside it: move it in and export again. Exporting again raises the version.

### Install a package file

Drop a `SolcitePackage_<name>.zip` (or `.solcitepackage`) on the editor window. The editor asks first.

```
SolcitePackage_Fx.zip
  package.json     optional: { "version": "1.0", "description": "...", "author": "..." }
  any folders and files
```

- A package cannot bring a script, shader, prefab or material with the name of one the project already has.
- Paths such as `"Assets/Weapons/shot.wav"` that name a file of the package are changed to where it is installed.
- Programs (`.dll`, `.exe`) are refused.
- **Package scripts run in your game: only install packages you trust.**

### Packages from GitHub

In the Packages window, write `owner/name` or the repository's address in the box at the bottom and press **Add**. It goes
to *My packages* (a `solcite://add?repo=owner/name` link opened with Solcite Hub does the same). **Install** downloads the
repository's default branch and asks before anything is written. **Update** appears when its version is newer.

To publish one, export a folder, unzip the file into a **public** repository so that `package.json` is at its root, add a
`LICENSE` file and push. Raise `version` in `package.json` for each update.

- Code must be under MIT, Apache-2.0, BSD or zlib; art may also be CC0 or CC-BY (`"artLicense"` in `package.json` when it
  differs from the code's).
- An exported game gets a `CREDITS.txt` with the authors and licences.
- Private repositories cannot be read.

## The Particles package

`packages-src/SolcitePackage_Particles.zip` (drop it on the editor) adds the `ParticleEmitter` script and two shaders. Add the script to an
object and pick a preset (Fire, Smoke, Sparks, Explosion, Magic), or tune it in the Inspector. From code,
`emitter.Burst(30)` throws particles and `ParticleEmitter.Explode(scene, position)` plays one explosion.
