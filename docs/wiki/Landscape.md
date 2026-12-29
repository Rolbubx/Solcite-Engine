# Landscape

## Terrain

Choose the **Terrain** tool (**T**) and hold the left mouse button on the ground. Brushes: Raise, Lower (or Shift),
Smooth, Flatten, Noise and Paint, with radius, strength and colours.

![Sculpting a hill](images/terrain.png)

```csharp
var terrain = new Terrain(width: 80f, depth: 80f, resolution: 160);
Scene.Add(terrain);
var point = new Vector3(0f, 0f, 0f);
terrain.Sculpt(TerrainBrush.Raise, point, radius: 6f, strength: 4f, deltaTime: 0.5f);   // Raise, Lower, Smooth, Flatten, Noise
terrain.Paint(point, 6f, Color4.Orange, strength: 3f, deltaTime: 0.5f);
terrain.Apply();        // update the mesh
terrain.FinishEdit();   // rebuild collision, at the end of a stroke
float height = terrain.GetHeight(3f, 4f);

// Textures
terrain.PaintTexture(point, 6f, layer: 2, strength: 3f, deltaTime: 0.5f);   // 2 = rock
terrain.SetLayer(3, new TerrainLayer("Moss", "Assets/Textures/moss.png", TileSize: 3f));
terrain.Apply();
int under = terrain.GetLayerAt(3f, 4f);   // -1 = no texture (for footstep sounds...)
```

Do not rotate or scale a terrain.

### Textures

The **Texture** brush paints grass, dirt, rock, sand or snow, which come with the engine. Hold Shift to remove them;
the **Paint** brush covers them with a plain colour. Each layer has a tile size (metres covered by one copy of the image).
To use your own image, choose a layer and drop a .png or .jpg onto the window: it is copied to `S_Assets/Textures`.
A terrain holds up to 8 layers.
A terrain with a custom shader does not show its textures.

## Grass

In the editor, use the **Grass** brush of the Terrain tool: drag to paint, Shift to remove. It grows on any ground,
never under water.

```csharp
Scene.Grass = new GrassLayer { Height = 0.45f, UseSceneWind = true };
Scene.Grass.Scatter(new Vector2(-20f, -20f), new Vector2(20f, 20f), density: 40f,
    (x, z) => 0f);   // the ground height; return null where no grass should grow
```

Grass bends around objects tagged `Player`, gets shadows and darkens when wet. Settings: `Height`, `Width`,
`BaseColor`, `TipColor`, `MaxDistance`, `PlayerBendRadius`, `Flowers`.

**Wind**: with `UseSceneWind` it follows `Scene.Wind`. Otherwise it uses `WindStrength`, `WindSpeed`,
`WindDirection`. Setting any of these three turns `UseSceneWind` off.

## Swaying trees

A plant rigged with bones can sway without any animation. Tick **Sway in the wind** in the Inspector, or:

```csharp
Self.Foliage = new FoliageSway { Flexibility = 1f, Flutter = 1f };
Scene.Wind.Strength = 0.5f;                      // 0 still, 1 a gale
Scene.Wind.Direction = new Vector2(1f, 0.3f);    // x, z
Scene.Wind.Speed = 1.6f;
```

It needs a real chain of bones (up to 128). Collision ignores the wind. Beyond `Wind.DetailDistance` (30 m) it
moves less often, and beyond `Wind.MaxDistance` (80 m) it stands still.

## Paths for characters (navmesh)

A navigation mesh says where characters can walk and finds the way around walls.

1. Add a **NavMeshSurface** to any object and set `AgentRadius`, `AgentHeight`, `StepHeight`, `MaxSlope` and
   `CellSize`. It bakes when the scene starts. `ShowMesh` draws it.
2. Add a **NavMeshAgent** to what should walk (`Speed`, `TurnSpeed`, `StoppingDistance`, `FootOffset`).

```csharp
public class Wanderer : Script
{
    public override void OnUpdate(float dt)
    {
        var agent = Self.GetScript<NavMeshAgent>();
        if (agent != null && !agent.HasPath && Game.NavMesh?.RandomPoint() is { } spot)
            agent.SetDestination(spot);
    }
}
```

`SetDestination` returns false when there is no mesh or the point is too far from it. Also: `Stop()`, `Warp()`,
`RemainingDistance`, `Velocity`, `Path`, `Arrived`. Do not put a Rigidbody on an agent.

## Path queries

| Call | Returns |
|---|---|
| `Game.FindPath(from, to)` | a path: `Status`, `Corners`, `Length` |
| `Game.NavMesh.TryGetNearestPoint(p, out point, maxDistance)` | closest walkable point |
| `Game.NavMesh.IsOnMesh(p, tolerance)` | can one stand here |
| `Game.NavMesh.RandomPoint()` | a random walkable point |

If the level changes, call `NavMeshSurface.Bake()` again. Anything thinner than `CellSize` (a fence) can slip
through: keep `CellSize` small.
