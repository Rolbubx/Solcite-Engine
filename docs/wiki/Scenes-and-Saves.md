# Scenes and saves

## Scenes

A game has one or more scenes (levels). Each has its own objects, sounds, environment and **Volume**.
The scene button at the top of the Hierarchy switches, adds, renames and deletes them, and picks the first one.

```csharp
if (Game.WasKeyPressed(Keys.N)) Game.LoadScene("Level 2");
if (Game.WasKeyPressed(Keys.R)) Game.ReloadScene();
Game.Log(Game.SceneName);    // Game.SceneNames lists them all
```

The new scene starts fresh at the end of the frame. To test one scene in the built game:

```bash
dotnet run --project Project-MyGame/generated-game -- --scene "Level 2"
```

### Scene files

**Save** writes each scene to a JSON file of its own, in `generated-game/Assets/Scenes/`:

```
Main.scene, Level2.scene    one per scene
game.json                   the order of the scenes, and the game UI
```

Each setting has its own line, so git shows what changed. Big data (terrain, grass, water, baked meshes) is in binary
files in the folders next to `Scenes/`.

Scenes open even when your scripts do not compile, and nothing is lost when a script changes:

- **You renamed a field.** The Console tells you, and the old value is kept. To give it to the new field, write its old
  name on it:

  ```csharp
  public class Door : Script
  {
      [FormerName("Speed")] public float OpeningSpeed = 1f;
  }
  ```

- **You renamed or deleted a script.** The object keeps a **MissingScript** with the settings. Type the new class name in
  its `TypeName`, then recompile.
- **A file is damaged or missing.** The editor tells you what is wrong and turns **Save** off, so your levels are not
  overwritten. Repair the file (or take it from a backup) and open the project again.

### Backups

Before each Save, the levels of the Save before go to `backups/<date>/` in your project. The last 10 that differ are kept,
without models and textures, and git ignores them. To go back, close the editor and copy the backup's `Assets/` over
`generated-game/Assets/`.

### Projects from older versions

Older versions saved the levels as C# code in `Game.cs`. Open the project and press **Save** once to turn them into scene
files. The old code goes to `backups/` as `Game.cs.bak`.
If the project does not open because a script field was renamed, give the field its old name back, open, Save, then rename it.

## Saving the player's progress

This is not the editor's **Save** button. These calls save data while the game runs.

| Call | What it does |
|---|---|
| `DataSave(data, name)` | saves, replacing a save with that name |
| `DataUpdate(name, data)` | replaces an existing save; error if there is none |
| `DataLoad<T>(name)` | reads it back; error if there is none |
| `DataLoad(name, defaultValue)` | returns the default if there is none |
| `DataExists(name)`, `DataList()` | is there one / all names, newest first |
| `DataDelete(name)` | deletes; `false` if there was none |

Inside a script, call them directly. Elsewhere use `SaveData.DataSave(...)`.

```csharp
public class Progress
{
    public int Level = 1;
    public Vector3 Position;
    public List<string> Items = new();
    public Dictionary<string, int> Coins = new();
    [SaveIgnore] public float Timer;   // not saved
}

public class SaveSystem : Script
{
    public override void OnStart() => Self.Position = DataLoad("slot1", new Progress()).Position;

    public override void OnKeyDown(Keys key, Vector3 mouseWorld, Vector3 cameraPosition)
    {
        if (key == Keys.F6) DataSave(new Progress { Level = 2, Position = Self.Position }, "slot1");
        if (key == Keys.F9 && DataExists("slot1")) Self.Position = DataLoad<Progress>("slot1").Position;
        if (key == Keys.Delete) DataDelete("slot1");
    }
}
```

## What can be saved

Your classes and structs (public fields and properties), numbers, `string`, `bool`, `char`, enums, `DateTime`,
`TimeSpan`, `Guid`, nullable values, vectors, `Quaternion`, `Color4`, arrays, `List<T>` and `Dictionary<K, V>`.

Engine objects (`GameObject`, `Script`, `Sound`...) cannot: save their name or position instead.
Old saves still load when you add a field (it keeps its default).

In a Native AOT build, give collections a starting value (`= new()`) and avoid collections inside collections.

## Where saves live

One JSON file per save, `<name>.save.json`:

- Windows: `%LocalAppData%/SolciteEngine/Saves/<game>/`
- Linux: `~/.local/share/SolciteEngine/Saves/<game>/`

The editor and the built game share them. Set `SaveData.Folder` to use another folder.
A problem (full disk, damaged file) throws a `SaveDataException`; catch it if you want to handle it.
