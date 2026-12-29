using SolciteEngine.Core;
using SolciteEngine.Gui;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace SolciteEngine.Editor;

// The Project tab: one tree of folders for every kind of file (models, textures, sounds, prefabs, scripts, shaders),
// like Unity's Project window. A right-click creates, renames and deletes; dragging onto a folder moves. The files
// themselves are handled by ProjectFiles.
public sealed partial class MapEditor
{
    /// <summary>A folder of the tree being dragged.</summary>
    private sealed record FolderPayload(string Folder);

    private enum NewThing { Folder, Script, CScript, Material, ObjectShader, ScreenShader, SkyShader }

    private const string ShapesFolder = "\0shapes";   // the engine's own shapes: not files

    private ProjectFiles? _files;
    private List<string> _folders = new();
    private List<ProjectFiles.Entry> _entries = new();
    private string _folder = "";
    private bool _filesShown;
    private DateTime _lastFileScan = DateTime.MinValue;
    private UiRect _projectArea;

    // what the right-click menu and the name box are about
    private Vector2? _menuAt;
    private PaletteItem? _menuItem;
    private string? _menuFolder;
    private Vector2? _nameAt, _deleteAt;
    private string _nameTitle = "", _nameText = "";
    private Func<string, string?>? _nameDone;   // returns what is wrong, or null when done
    private string? _nameProblem;

    private ProjectFiles? Files => Paths == null ? null : _files ??= new ProjectFiles(Paths);

    private void RefreshFileLists()
    {
        if ((DateTime.Now - _lastFileScan).TotalSeconds < 2) return;
        _lastFileScan = DateTime.Now;
        if (Paths == null) return;

        AssetDatabase.Sync(Paths);
        (_folders, _entries) = Files!.Scan();
        if (_folder != ShapesFolder && _folder.Length > 0 && !_folders.Contains(_folder, StringComparer.OrdinalIgnoreCase)) _folder = "";
        _window.Renderer.Custom.AddDirectory(Paths.CustomShaders, first: true);
    }

    private void Rescan()
    {
        _lastFileScan = DateTime.MinValue;
        RefreshFileLists();
    }

    private PaletteItem ItemOf(ProjectFiles.Entry entry)
    {
        string kind = entry.Extension switch
        {
            ".cs" or ".c" => "script",
            ".h" => "code",
            ".prefab" => "prefab",
            MaterialLibrary.Extension => "material",
            ShaderLibrary.Extension => _window.Renderer.Custom.Shaders.FirstOrDefault(s => string.Equals(Path.GetFullPath(s.File), entry.Path, StringComparison.OrdinalIgnoreCase)) is { } shader
                ? shader.IsSky ? "skyshader" : shader.IsScreen ? "screenshader" : "shader"
                : "shader",
            _ => AssetDatabase.TypeOf(entry.Path) switch { "Model" => "model", "Sound" => "sound", "Texture" => "texture", _ => "file" },
        };
        // A prefab and a shader are known by their name, the rest by their file
        string name = kind == "file" || kind == "code" || kind == "texture" ? entry.Name : entry.Stem;
        return new PaletteItem(name, kind, null, kind is "prefab" or "material" ? entry.Stem : entry.Path, entry);
    }

    private static IconKind TileIcon(PaletteItem item) => item.Kind switch
    {
        "primitive" => item.Name == "Sphere" ? IconKind.Sphere : IconKind.Cube,
        "model" => IconKind.Cube,
        "puddle" => IconKind.Water,
        "decal" or "texture" or "shader" => IconKind.Image,
        "prefab" => IconKind.Copy,
        "material" => IconKind.Sphere,
        "script" => IconKind.Script,
        "code" => IconKind.Code,
        "screenshader" => IconKind.Camera,
        "skyshader" => IconKind.Cloud,
        "sound" => IconKind.Sound,
        _ => IconKind.File,
    };

    private static string TileTooltip(PaletteItem item) => item.Kind switch
    {
        "script" => $"{Path.GetFileName(item.Path)}\nDouble-click to edit. Drag onto an object (in the scene or the Hierarchy) to attach it.",
        "shader" => $"{item.Name}.shader\nDouble-click to edit. Pick it in the Material section of an object or of a material.",
        "screenshader" => $"{item.Name}.shader (screen shader)\nDrag it into the view to add it to this scene's Volume. Double-click to edit.",
        "skyshader" => $"{item.Name}.shader (sky shader)\nDrag it into the view to use it for this scene's sky. Double-click to edit.",
        "sound" => $"{Path.GetFileName(item.Path)}\nDrag into the scene to place it. Double-click to add it in front of the camera.",
        "prefab" => $"Prefab '{item.Name}'\nDrag into the scene, or double-click to add it in front of the camera.\nScripts spawn it with Game.SpawnPrefab(\"{item.Name}\", position).",
        "material" => $"Material '{item.Name}'\nClick to edit it in the Inspector. Drag onto an object (in the scene or the Hierarchy) to use it.",
        "texture" or "file" or "code" => $"{item.Name}\nDouble-click to open.",
        _ => $"{item.Name}\nDrag into the scene, or double-click to add it in front of the camera.",
    };

    /// <summary>Double-click on a tile: code opens in the editor, what can be placed is added in front of the camera.</summary>
    private void OpenProjectItem(PaletteItem item)
    {
        var front = _window.Camera.Position + _window.Camera.Front * 6f;
        switch (item.Kind)
        {
            case "script":
            case "code":
            case "shader":
            case "screenshader":
            case "skyshader":
                OpenInEditor(item.File!.Path);
                break;
            case "texture":
            case "file":
                OpenExternally(item.Path!);
                break;
            case "material":
                InspectMaterial(item.Name);
                break;
            case "sound":
                ImportSound(item.Path!, front);
                break;
            default:
                Spawn(item, front);
                break;
        }
    }

    // ---- drawing ---------------------------------------------------------------------------------

    private void DrawProjectBrowser(UiRect body, WindowFlags dock)
    {
        var g = G;
        RefreshFileLists();
        _filesShown = true;
        _projectArea = body;
        if (g.Begin("ProjectFolders", new UiRect(body.X, body.Y, FolderColumn, body.Height), dock)) DrawProjectFolders();
        g.End();
        if (g.Begin("ProjectFiles", new UiRect(body.X + FolderColumn, body.Y, body.Width - FolderColumn, body.Height), dock)) DrawProjectFiles();
        g.End();
        DrawProjectMenu();
        DrawNameBox();
        DrawDeleteBox();
    }

    private void DrawProjectFolders()
    {
        var g = G;
        if (Paths != null) DrawFolderRow("");
        if (g.Selectable("Shapes##shapes", _folder == ShapesFolder, IconKind.Cube)) OpenFolder(ShapesFolder);
        g.Tooltip("The engine's shapes, water, decals and particles.");
    }

    private void DrawFolderRow(string folder)
    {
        var g = G;
        var subfolders = _folders.Where(f => string.Equals(ProjectFiles.ParentOf(f), folder, StringComparison.OrdinalIgnoreCase)).ToList();
        string label = folder.Length == 0 ? "Assets" : Path.GetFileName(folder);
        bool open = g.TreeNode($"{label}##dir{folder}", folder == _folder, out bool clicked, leaf: subfolders.Count == 0, IconKind.Folder, defaultOpen: folder.Length == 0);
        if (clicked) OpenFolder(folder);
        FolderTarget(folder);
        if (folder.Length > 0) g.DragSource(label, new FolderPayload(folder));
        if (!open) return;
        foreach (var sub in subfolders) DrawFolderRow(sub);
        g.TreePop();
    }

    private void OpenFolder(string folder)
    {
        _folder = folder;
        _projectSelection = null;
        _projectFilter = "";
    }

    /// <summary>Right after a folder's row or tile: its menu, and what is let go on it moves into it.</summary>
    private void FolderTarget(string folder)
    {
        var g = G;
        if (g.LastItemRightClicked) AskMenu(null, folder);
        if (!g.IsLastItemHovered || !g.TryGetDrop(out var payload, out _)) return;
        if (payload is PaletteItem { File: { } entry }) FileAction(() => { Files!.Move(entry, folder); return null; });
        else if (payload is FolderPayload dragged && !string.Equals(ProjectFiles.ParentOf(dragged.Folder), folder, StringComparison.OrdinalIgnoreCase)
                 && !string.Equals(dragged.Folder, folder, StringComparison.OrdinalIgnoreCase))
            FileAction(() => { Files!.MoveFolder(dragged.Folder, JoinFolder(folder, Path.GetFileName(dragged.Folder))); return null; });
    }

    private static string JoinFolder(string folder, string name) => folder.Length == 0 ? name : folder + "/" + name;

    private void DrawProjectFiles()
    {
        var g = G;
        DrawPathBar();

        bool shapes = _folder == ShapesFolder;
        string filter = _projectFilter.Trim();
        bool Found(string name) => filter.Length == 0 || name.Contains(filter, StringComparison.OrdinalIgnoreCase);

        // In the folder shown; a search looks in the whole tree
        var folders = shapes || filter.Length > 0 ? new List<string>()
            : _folders.Where(f => string.Equals(ProjectFiles.ParentOf(f), _folder, StringComparison.OrdinalIgnoreCase)).ToList();
        var items = shapes ? Primitives.Where(p => Found(p.Name)).ToList()
            : _entries.Where(e => filter.Length > 0 ? Found(e.Name) : string.Equals(e.Folder, _folder, StringComparison.OrdinalIgnoreCase)).Select(ItemOf).ToList();
        if (folders.Count == 0 && items.Count == 0)
            g.TextDim(Paths == null ? "No project is open." : filter.Length > 0 ? "Nothing by that name." : "Empty: right-click to create something, or drop files here.");

        // Tiles flow left to right and wrap at the edge of the panel, folders first.
        const float tile = 84f;
        bool first = true;
        void Flow()
        {
            if (!first)
            {
                if (g.RemainingWidth >= tile + 6f) g.SameLine();
                else g.NewLine();
            }
            first = false;
        }

        bool onTile = false;
        foreach (var folder in folders)
        {
            Flow();
            string name = Path.GetFileName(folder);
            g.Tile($"{name}##folder{folder}", IconKind.Folder, _projectSelection == folder, tile);
            if (g.IsLastItemHovered) onTile = true;
            if (g.LastItemDoubleClicked) OpenFolder(folder);
            FolderTarget(folder);
            g.DragSource(name, new FolderPayload(folder));
        }
        foreach (var item in items)
        {
            Flow();
            string id = item.File?.Path ?? item.Name;
            if (g.Tile($"{item.Name}##tile{id}", TileIcon(item), _projectSelection == id, tile))
            {
                _projectSelection = id;
                if (item.Kind == "material") InspectMaterial(item.Name);
            }
            if (g.IsLastItemHovered) onTile = true;
            g.Tooltip(TileTooltip(item));
            g.DragSource(item.Name, item);
            if (g.LastItemDoubleClicked) OpenProjectItem(item);
            if (g.LastItemRightClicked && item.File != null)
            {
                _projectSelection = id;
                AskMenu(item, null);
            }
        }
        if (!onTile && !shapes && g.WindowRightClicked) AskMenu(null, null);

        if (Scripts.LastResult is { Success: false } failed)
        {
            g.SeparatorText("Script errors");
            foreach (var error in failed.Errors.Take(8)) g.TextStatus(error, true);
        }
        var broken = _window.Renderer.Custom.Shaders.Where(s => s.Error != null).ToList();
        if (broken.Count > 0) g.SeparatorText("Shader errors");
        foreach (var shader in broken) g.TextStatus($"{shader.Name}: {shader.Error}", true);
    }

    /// <summary>The row above the tiles: where we are, "+" (the right-click menu), search, and the scripts' tools.</summary>
    private void DrawPathBar()
    {
        var g = G;
        if (_folder == ShapesFolder) g.TextDim("Shapes");
        else if (Paths != null)
        {
            if (g.IconButton(IconKind.Plus, "projectadd") || WantsMenu("files"))
            {
                AskMenu(null, null);
                _menuAt = new Vector2(g.LastItemRect.X, g.LastItemRect.Bottom);
            }
            g.Tooltip("Create a folder, a script or a shader (or right-click below). Drop files onto this panel to add them.");
            string path = "";
            var parts = _folder.Split('/', StringSplitOptions.RemoveEmptyEntries);
            g.SameLine();
            if (g.Button("Assets##crumb")) OpenFolder("");
            FolderTarget("");
            foreach (var part in parts)
            {
                path = JoinFolder(path, part);
                g.SameLine();
                g.TextDim("›");
                g.SameLine();
                if (g.Button($"{part}##crumb{path}")) OpenFolder(path);
                FolderTarget(path);
            }
        }
        g.SameLine();
        g.InputTextBare("##projectfilter", ref _projectFilter, "Search", 160f);

        if (Paths != null && _folder != ShapesFolder)
        {
            if (g.RemainingWidth >= 300f) g.SameLine();
            if (g.IconTextButton(IconKind.Refresh, "Recompile"))
            {
                SaveScenesBeforeC();
                CompileScripts(announceSuccess: true);
            }
            g.SameLine();
            if (g.IconButton(IconKind.Code, "openproject")) OpenInEditor(Paths.Scripts);
            g.Tooltip($"Open project in editor ({DescribeEditor()})");
            g.SameLine();
            bool auto = Settings.AutoCompile;
            if (g.Checkbox("Auto-compile", ref auto, g.Theme.ButtonHeight)) Settings.AutoCompile = auto;
        }
        g.Spacing(4f);
    }

    // ---- the right-click menu --------------------------------------------------------------------

    private void AskMenu(PaletteItem? item, string? folder)
    {
        if (Paths == null) return;
        _menuAt = _window.MousePosition;
        _menuItem = item;
        _menuFolder = folder;
    }

    private void DrawProjectMenu()
    {
        var g = G;
        if (_menuAt is { } at)
        {
            _menuAt = null;
            g.OpenPopupAt("##projectmenu", at);
        }
        if (!g.BeginPopup("##projectmenu", 230f, 460f)) return;

        var item = _menuItem;
        string? clicked = _menuFolder;
        string here = clicked ?? _folder;   // where new things go
        var anchor = _window.MousePosition;

        if (item?.File is { } entry)
        {
            if (g.MenuItem("Open", icon: TileIcon(item))) OpenProjectItem(item);
            if (g.MenuItem("Rename...", icon: IconKind.Text))
                AskName(anchor, "Rename", entry.Stem, name => RenameEntry(entry, item.Kind, name));
            if (entry.Folder.Length > 0 && g.MenuItem("Move up", icon: IconKind.ArrowUp))
                FileAction(() => { Files!.Move(entry, ProjectFiles.ParentOf(entry.Folder)); return null; });
            if (g.MenuItem("Delete...", icon: IconKind.Trash)) AskDelete(anchor, item, null);
        }
        else
        {
            g.SeparatorText("Create");
            if (g.MenuItem("Folder", icon: IconKind.Folder)) AskNew(anchor, NewThing.Folder, here);
            if (g.MenuItem("C# script", icon: IconKind.Script)) AskNew(anchor, NewThing.Script, here);
            if (g.MenuItem("C script", icon: IconKind.Script)) AskNew(anchor, NewThing.CScript, here);
            if (g.MenuItem("Material", icon: IconKind.Sphere)) AskNew(anchor, NewThing.Material, here);
            if (g.MenuItem("Shader (objects)", icon: IconKind.Image)) AskNew(anchor, NewThing.ObjectShader, here);
            if (g.MenuItem("Screen shader", icon: IconKind.Camera)) AskNew(anchor, NewThing.ScreenShader, here);
            if (g.MenuItem("Sky shader", icon: IconKind.Cloud)) AskNew(anchor, NewThing.SkyShader, here);
            if (clicked is { Length: > 0 })
            {
                g.SeparatorText(Path.GetFileName(clicked));
                if (g.MenuItem("Rename folder...", icon: IconKind.Text))
                    AskName(anchor, "Rename folder", Path.GetFileName(clicked), name => ProjectFiles.WhyBadName(name) ?? FileAction(() =>
                    {
                        Files!.MoveFolder(clicked, JoinFolder(ProjectFiles.ParentOf(clicked), name));
                        return null;
                    }));
                if (g.MenuItem("Export as package...", icon: IconKind.ArrowUp))
                    AskName(anchor, "Export as package", PackageExporter.CleanName(Path.GetFileName(clicked)), name => ExportPackage(clicked, name));
                if (g.MenuItem("Delete folder...", icon: IconKind.Trash)) AskDelete(anchor, null, clicked);
            }
            g.Separator();
            if (g.MenuItem("Show in file manager", icon: IconKind.Folder)) OpenExternally(Files!.DirectoryOf(here));
        }
        g.EndPopup();
    }

    private void AskName(Vector2 at, string title, string start, Func<string, string?> done)
    {
        _nameAt = at;
        _nameTitle = title;
        _nameText = start;
        _nameDone = done;
        _nameProblem = null;
    }

    private void AskNew(Vector2 at, NewThing thing, string folder)
    {
        (string title, string start) = thing switch
        {
            NewThing.Folder => ("New folder", "New folder"),
            NewThing.Script => ("New C# script", "MyScript"),
            NewThing.CScript => ("New C script", "MyScript"),
            NewThing.Material => ("New material", "MyMaterial"),
            NewThing.ScreenShader => ("New screen shader", "MyShader"),
            NewThing.SkyShader => ("New sky shader", "MyShader"),
            _ => ("New shader", "MyShader"),
        };
        AskName(at, title, start, name => Create(thing, folder, name));
    }

    private void DrawNameBox()
    {
        var g = G;
        bool opened = false;
        if (_nameAt is { } at)
        {
            _nameAt = null;
            g.OpenPopupAt("##projectname", at);
            opened = true;
        }
        if (!g.BeginPopup("##projectname", 260f)) return;
        g.Heading(_nameTitle);
        if (opened) g.FocusTextInput("##projectnametext");
        g.InputTextBare("##projectnametext", ref _nameText, "Name");
        bool enter = _window.KeyboardState.IsKeyPressed(Keys.Enter) || _window.KeyboardState.IsKeyPressed(Keys.KeyPadEnter);
        if (g.Button("OK", 0f, ButtonStyle.Primary) || enter)
        {
            _nameProblem = _nameDone?.Invoke(_nameText.Trim());
            if (_nameProblem == null) g.CloseCurrentPopup();
        }
        if (_nameProblem != null) g.TextStatus(_nameProblem, true);
        g.EndPopup();
    }

    private void AskDelete(Vector2 at, PaletteItem? item, string? folder)
    {
        _deleteAt = at;
        _menuItem = item;
        _menuFolder = folder;
    }

    private void DrawDeleteBox()
    {
        var g = G;
        if (_deleteAt is { } at)
        {
            _deleteAt = null;
            g.OpenPopupAt("##projectdelete", at);
        }
        if (!g.BeginPopup("##projectdelete", 280f)) return;
        var entry = _menuItem?.File;
        string name = entry?.Name ?? Path.GetFileName(_menuFolder ?? "");
        g.Heading($"Delete {name}?");
        g.TextWrapped(entry == null ? "The folder and everything in it go to backups/Trash in the project." : "It goes to backups/Trash in the project.", dim: true);
        g.TextWrapped("What uses it in your scenes will not find it any more.", dim: true);
        if (g.Button("Delete", 0f, ButtonStyle.Danger))
        {
            string? folder = entry == null ? _menuFolder : null;
            FileAction(() =>
            {
                Files!.Delete(entry, folder);
                if (entry != null) CloseDocumentsUnder(entry.Path);
                return $"Moved {name} to backups/Trash.";
            });
            g.CloseCurrentPopup();
        }
        g.SameLine();
        if (g.Button("Cancel")) g.CloseCurrentPopup();
        g.EndPopup();
    }

    // ---- doing it --------------------------------------------------------------------------------

    /// <summary>
    /// Runs one change to the files: open tabs are saved first and follow, the scripts compile again. Returns what went
    /// wrong (also said in the Console), or null.
    /// </summary>
    private string? FileAction(Func<string?> change)
    {
        string? problem = null;
        if (Playing) problem = "Stop playing to change the project's files.";
        else if (!SaveDocuments()) problem = "A file with unsaved edits could not be saved.";
        else
        {
            try
            {
                if (change() is { } said) Say(said);
                FollowDocuments();
                MaterialLibrary.FollowMoves();
                if (Settings.AutoCompile) CompileScripts(announceSuccess: false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                problem = e.Message;
            }
        }
        if (problem != null) Say(problem, error: true);
        _projectSelection = null;
        Rescan();
        return problem;
    }

    private void FollowDocuments()
    {
        foreach (var document in _documents)
        {
            string now = AssetMoves.Follow(document.Path);
            if (now != document.Path && File.Exists(now)) document.Path = now;
        }
    }

    private void CloseDocumentsUnder(string path)
    {
        foreach (var document in _documents.Where(d => string.Equals(d.Path, path, StringComparison.OrdinalIgnoreCase)).ToList())
            CloseDocument(document);
    }

    private string? Create(NewThing thing, string folder, string name)
    {
        if (ProjectFiles.WhyBadName(name) is { } why) return why;
        string? created = null;
        string? problem = FileAction(() =>
        {
            if (thing == NewThing.Folder)
            {
                Files!.CreateFolder(folder, name);
                return null;
            }
            if (thing is NewThing.Script or NewThing.CScript)
            {
                created = Scripts.CreateScript(thing == NewThing.CScript && !ScriptWorkspace.IsC(name) ? name + ".c" : name, out var error, folder);
                if (created == null) throw new IOException(error);
                return $"Created {Path.GetFileName(created)}.";
            }
            if (thing == NewThing.Material)
            {
                CreateMaterial(folder, name, new Material());
                return $"Created {name}{MaterialLibrary.Extension}.";
            }
            if (!IsIdentifier(name)) throw new IOException("Use letters, digits and _ (not starting with a digit).");
            if (_window.Renderer.Custom.Get(name) != null) throw new IOException($"There is already a shader called {name}.");
            created = Path.Combine(Files!.DirectoryOf(folder, Paths!.CustomShaders), name + ShaderLibrary.Extension);
            if (File.Exists(created)) throw new IOException($"{name}{ShaderLibrary.Extension} already exists.");
            File.WriteAllText(created, thing switch
            {
                NewThing.ScreenShader => ShaderLibrary.ScreenTemplate(name),
                NewThing.SkyShader => ShaderLibrary.SkyTemplate(name),
                _ => ShaderLibrary.Template(name),
            });
            return $"Created {name}{ShaderLibrary.Extension}.";
        });
        if (created != null && problem == null)
        {
            if (thing is NewThing.Script or NewThing.CScript) CompileScripts(announceSuccess: true);
            OpenInEditor(created);
        }
        if (thing == NewThing.Material && problem == null) InspectMaterial(name);
        return problem;
    }

    /// <summary>Writes the folder into a package file (open tabs are saved first) and shows where it is.</summary>
    private string? ExportPackage(string folder, string name)
    {
        if (!SaveDocuments()) return "A file with unsaved edits could not be saved.";
        var result = PackageExporter.Export(Paths!, folder, name);
        if (!result.Success) return result.Message;
        Say(result.Message);
        foreach (var warning in result.Warnings ?? Array.Empty<string>()) Say(warning, error: true);
        OpenExternally(Path.GetDirectoryName(result.File)!);
        return null;
    }

    private static bool IsIdentifier(string name) =>
        name.Length > 0 && !char.IsDigit(name[0]) && name.All(c => char.IsLetterOrDigit(c) || c == '_');

    // ---- renaming --------------------------------------------------------------------------------

    /// <summary>
    /// Renames a file. A script, a shader and a prefab are known to the scenes by their name: the scenes are changed
    /// with it and saved.
    /// </summary>
    private string? RenameEntry(ProjectFiles.Entry entry, string kind, string name)
    {
        if (name == entry.Stem) return null;
        return kind switch
        {
            "script" => RenameScript(entry, name),
            "shader" or "screenshader" or "skyshader" => RenameShader(entry, name),
            "prefab" => RenamePrefab(entry, name),
            "material" => RenameMaterial(entry, name),
            _ => FileAction(() => { Files!.Rename(entry, name); return null; }),
        };
    }

    private bool NameTaken(IEnumerable<string> extensions, ProjectFiles.Entry entry, string name) =>
        _entries.Any(e => e.Path != entry.Path && extensions.Contains(e.Extension) && string.Equals(e.Stem, name, StringComparison.OrdinalIgnoreCase));

    private string? RenameScript(ProjectFiles.Entry entry, string name)
    {
        string old = entry.Stem;
        if (!IsIdentifier(name)) return "Use letters, digits and _ (not starting with a digit).";
        if (NameTaken(new[] { ".cs", ".c" }, entry, name)) return $"There is already a script called {name}.";
        bool c = ScriptWorkspace.IsC(entry.Path);
        var word = new System.Text.RegularExpressions.Regex($@"\b{System.Text.RegularExpressions.Regex.Escape(old)}\b");

        // What the scripts hold now must compile, or the objects could not be given the renamed class
        if (!SaveDocuments()) return "A file with unsaved edits could not be saved.";
        if (Playing) return "Stop playing to change the project's files.";
        CompileScripts(announceSuccess: false);
        if (Scripts.LastResult is not { Success: true }) return "Fix the script errors first (see the Console).";
        var users = Scripts.Files.Where(f => !string.Equals(Path.GetFullPath(f), entry.Path, StringComparison.OrdinalIgnoreCase) && word.IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileName).ToList();
        if (users.Count > 0) return $"{old} is used by {string.Join(", ", users)}: change that first.";

        string? problem = FileAction(() =>
        {
            string path = Files!.Rename(entry, name);
            // The class bears the file's name (a C script's class is its file's name already)
            if (!c) File.WriteAllText(path, word.Replace(File.ReadAllText(path), name));
            return $"Renamed {old} to {name}.";
        });
        if (problem != null) return problem;

        CompileScripts(announceSuccess: false);
        if (Scripts.Types.FirstOrDefault(t => t.Name == name) is { } type)
        {
            foreach (var scene in Scenes)
                foreach (var obj in scene.Traverse().ToList())
                    foreach (var script in obj.Scripts.ToList())
                        if ((script is Scripting.MissingScript missing ? missing.TypeName : script.GetType().Name) == old || script.GetType().Name == old)
                            ScriptWorkspace.ReplaceScript(obj, script, type);
            RewritePrefabs(prefab => ReplaceString(prefab, "Type", old, name));
        }
        SaveRenamed();
        return null;
    }

    private string? RenameShader(ProjectFiles.Entry entry, string name)
    {
        string old = entry.Stem;
        if (!IsIdentifier(name)) return "Use letters, digits and _ (not starting with a digit).";
        if (NameTaken(new[] { ShaderLibrary.Extension }, entry, name)) return $"There is already a shader called {name}.";
        bool Is(string? other) => string.Equals(other, old, StringComparison.OrdinalIgnoreCase);

        string? problem = FileAction(() => { Files!.Rename(entry, name); return $"Renamed the shader {old} to {name}."; });
        if (problem != null) return problem;
        foreach (var scene in Scenes)
        {
            foreach (var obj in scene.Traverse())
                if (Is(obj.Material.CustomShader)) obj.Material.CustomShader = name;
            foreach (var use in scene.Volume.ScreenShaders)
                if (Is(use.Name)) use.Name = name;
            if (scene.Skybox?.CustomShader is { } sky && Is(sky.Name)) sky.Name = name;
        }
        RewritePrefabs(prefab => ReplaceString(prefab, "Shader", old, name));
        SaveRenamed();
        return null;
    }

    private string? RenamePrefab(ProjectFiles.Entry entry, string name)
    {
        string old = entry.Stem;
        if (PrefabLibrary.CleanName(name) != name || name.Length == 0) return "Use letters, digits, spaces, _ and -.";
        if (NameTaken(new[] { Prefab.Extension }, entry, name)) return $"There is already a prefab called {name}.";

        string? problem = FileAction(() =>
        {
            string path = Files!.Rename(entry, name);
            if (System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path)) is System.Text.Json.Nodes.JsonObject data)
            {
                data[data.ContainsKey("Name") ? "Name" : "name"] = name;
                File.WriteAllText(path, data.ToJsonString(Prefab.Json));
            }
            // The copy that an earlier "Save as prefab" left beside the editor would keep the old name alive
            string copy = Path.Combine(AppContext.BaseDirectory, "Prefabs", old + Prefab.Extension);
            if (File.Exists(copy)) File.Move(copy, Path.Combine(Path.GetDirectoryName(copy)!, name + Prefab.Extension), overwrite: true);
            return $"Renamed the prefab {old} to {name}. Scripts that spawn \"{old}\" need the new name.";
        });
        if (problem != null) return problem;
        foreach (var scene in Scenes)
            foreach (var obj in scene.Traverse())
                if (string.Equals(obj.PrefabName, old, StringComparison.OrdinalIgnoreCase)) obj.PrefabName = name;
        SaveRenamed();
        return null;
    }

    /// <summary>The scenes on disk say the new name too, and Undo cannot bring the old one back.</summary>
    private void SaveRenamed()
    {
        _sceneHistory.Clear();
        _historyDirty = false;
        Compile();
    }

    private void RewritePrefabs(Func<System.Text.Json.Nodes.JsonNode, bool> change)
    {
        foreach (var entry in _entries.Where(e => e.Extension == Prefab.Extension))
        {
            if (!File.Exists(entry.Path)) continue;
            try
            {
                if (System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(entry.Path)) is { } data && change(data))
                    File.WriteAllText(entry.Path, data.ToJsonString(Prefab.Json));
            }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException)
            {
                Say($"Could not update {entry.Name}: {e.Message}", error: true);
            }
        }
    }

    /// <summary>Replaces <paramref name="old"/> in every property called <paramref name="key"/>, whatever the capitals.</summary>
    internal static bool ReplaceString(System.Text.Json.Nodes.JsonNode node, string key, string old, string name)
    {
        bool changed = false;
        if (node is System.Text.Json.Nodes.JsonObject obj)
            foreach (var (property, value) in obj.ToList())
            {
                if (value == null) continue;
                if (string.Equals(property, key, StringComparison.OrdinalIgnoreCase) && value is System.Text.Json.Nodes.JsonValue v
                    && v.TryGetValue(out string? text) && string.Equals(text, old, StringComparison.OrdinalIgnoreCase))
                {
                    obj[property] = name;
                    changed = true;
                }
                else changed |= ReplaceString(value, key, old, name);
            }
        else if (node is System.Text.Json.Nodes.JsonArray list)
            foreach (var value in list)
                if (value != null) changed |= ReplaceString(value, key, old, name);
        return changed;
    }

    // ---- files dropped from the file manager -----------------------------------------------------

    private bool DropIntoProject(string[] files)
    {
        if (!_filesShown || _bottomTab != BottomProject || Paths == null || _folder == ShapesFolder
            || !_projectArea.Contains(_window.MousePosition) || files.Any(PackageImporter.IsPackageFile)) return false;
        FileAction(() =>
        {
            foreach (var file in files)
            {
                if (Directory.Exists(file)) throw new IOException("Drop files, not folders.");
                if (ModelImporter.IsModelFile(file)) ImportModelFile(file, _folder);
                else Files!.Import(file, _folder);
            }
            return $"Added {files.Length} file(s) to {(_folder.Length == 0 ? "Assets" : _folder)}.";
        });
        return true;
    }

    /// <summary>A model comes with its textures and side files, in a folder of its own.</summary>
    private void ImportModelFile(string file, string folder)
    {
        using var model = Model.Load(file);
        string from = Path.GetDirectoryName(Path.GetFullPath(file))!;
        string into = Files!.DirectoryOf(JoinFolder(folder, Path.GetFileNameWithoutExtension(file)));
        foreach (var source in model.SourceFiles.Append(Path.GetFullPath(file)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(source)) continue;
            string inside = Path.GetRelativePath(from, source);
            if (inside.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(inside)) inside = Path.GetFileName(source);
            string target = Path.Combine(into, inside);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target, overwrite: true);
        }
    }
}
