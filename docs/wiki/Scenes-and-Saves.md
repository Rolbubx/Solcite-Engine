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
dotnet run --project Project-MyGame/S_Engine/BuildSource -- --scene "Level 2"
```

### Scene files

**Save** writes each scene into a folder of `S_Scene/`, with one file per object:

```
S_Scene/scenes.json                       the order of the scenes, and the game UI
S_Scene/S_Main/S_Main.solcite             sun, sky, Volume
S_Scene/S_Main/S_Actor/S_A_Cube.solcite   one object, with its guid and its parent's
S_Scene/S_Main/S_Objects/                 one file per light, sound, water or terrain, and their data
S_Scene/S_Main/S_Scripts/S_Source/        the scripts of this scene
```

Assets are named by their GUID, so you can move or rename them (with their `.reference` file). An asset taken from
outside the project is copied into `S_Assets/Imported/`. A file only changes when what it holds changes, so two people
working on different objects do not get in each other's way in git.

These files are **encrypted** (AES-256), and so are the levels of the game you ship. Git shows which object changed, not
what changed inside it, and cannot merge two edits of the same object: you keep one of them. Scripts, shaders and assets
are not encrypted.

### The project key

The key is made with the project and kept on your computer, in the engine's data folder
(`%LocalAppData%/SolciteEngine/keys` on Windows, `~/.local/share/SolciteEngine/keys` on Linux). It is never in the
project or in git.

**Keep a copy somewhere safe:** scene menu > **Copy the project key**. On another computer, or for someone else on the
project, the launcher asks for it when the project is opened. **Without the key the scenes cannot be read, by anyone.**

A shipped game holds a key of its own (not the project's) to read its levels. This stops curious players; someone
determined can dig it out of the program.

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
without models and textures, and git ignores them. To go back, close the editor, delete `S_Scene/*/S_Actor` and
`S_Scene/*/S_Objects`, and copy the backup's `S_Scene/` over yours.

### Projects from older versions

When you open a project with the older folders (`assets/`, `generated-game/`), the launcher offers to convert it. The
whole project is copied to `backups/before-conversion-<date>/` first (not encrypted: delete it once you are happy), and
older versions of the editor cannot open the result. What is already in the git history stays readable there.

The oldest versions saved the levels as C# code in `Game.cs`. Open such a project, press **Save** once, then open it
again to convert it.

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
