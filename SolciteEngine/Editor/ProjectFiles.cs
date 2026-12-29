using SolciteEngine.Core;

namespace SolciteEngine.Editor;

/// <summary>
/// The project's files as one tree, the way the Project panel shows them. On disk the assets, the scripts (the shared
/// ones and each scene's) and the shaders have a folder each; here a folder is the union of the folder of that name in
/// every one of them, so any kind of file can be put in any folder. A file moved or renamed stays under the same one on
/// disk, which is what the compiler, the shader library and the build read.
/// </summary>
internal sealed class ProjectFiles
{
    public enum RootKind { Assets, Scripts, Shaders }

    public sealed record Root(string Path, RootKind Kind);

    /// <summary>A file of the tree: where it is on disk, and the folder of the tree it shows in ("" at the top).</summary>
    public sealed record Entry(string Path, string Folder, Root Root)
    {
        public string Name => System.IO.Path.GetFileName(Path);
        public string Stem => System.IO.Path.GetFileNameWithoutExtension(Path);
        public string Extension => System.IO.Path.GetExtension(Path).ToLowerInvariant();
    }

    /// <summary>A folder the build reads as a whole, which stays where and as it is.</summary>
    private const string Skybox = "Skybox";

    private readonly ProjectPaths _project;

    public ProjectFiles(ProjectPaths project) => _project = project;

    public IReadOnlyList<Root> Roots
    {
        get
        {
            var roots = new List<Root> { new(Full(_project.Assets), RootKind.Assets) };
            roots.AddRange(_project.ScriptFolders.Select(f => new Root(Full(f), RootKind.Scripts)));
            roots.Add(new(Full(_project.CustomShaders), RootKind.Shaders));
            return roots;
        }
    }

    private static string Full(string path) => System.IO.Path.GetFullPath(path).TrimEnd(System.IO.Path.DirectorySeparatorChar);

    private static string Join(string root, string folder) => folder.Length == 0 ? root : Full(System.IO.Path.Combine(root, folder));

    private static string Child(string folder, string name) => folder.Length == 0 ? name : folder + "/" + name;

    public static string ParentOf(string folder) => folder.Contains('/') ? folder[..folder.LastIndexOf('/')] : "";

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // ---- listing ---------------------------------------------------------------------------------

    /// <summary>Every folder and file of the tree.</summary>
    public (List<string> Folders, List<Entry> Files) Scan()
    {
        var folders = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<Entry>();
        var roots = Roots;
        foreach (var root in roots) Walk(root, root.Path, "");
        return (folders.ToList(), files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList());

        void Walk(Root root, string directory, string folder)
        {
            if (!Directory.Exists(directory)) return;
            foreach (var file in Directory.EnumerateFiles(directory))
                if (Shows(root.Kind, System.IO.Path.GetFileName(file))) files.Add(new Entry(file, folder, root));
            foreach (var sub in Directory.EnumerateDirectories(directory))
            {
                string name = System.IO.Path.GetFileName(sub), full = Full(sub);
                if (name.StartsWith('.') || roots.Any(r => Same(r.Path, full))) continue;
                // A folder that is only there to hold another of the roots (assets/Shaders, in an older project)
                if (roots.Any(r => r.Path.StartsWith(full + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    && !Directory.EnumerateFiles(sub).Any()) continue;
                folders.Add(Child(folder, name));
                Walk(root, sub, Child(folder, name));
            }
        }
    }

    private static bool Shows(RootKind kind, string name)
    {
        if (name.StartsWith('.') || name.EndsWith(AssetDatabase.ReferenceExtension, StringComparison.OrdinalIgnoreCase)) return false;
        string extension = System.IO.Path.GetExtension(name).ToLowerInvariant();
        return kind switch
        {
            RootKind.Scripts => !name.StartsWith('_') && extension is ".cs" or ".c" or ".h",
            _ => extension is not (".bin" or ".mtl"),   // they go with their model
        };
    }

    // ---- creating --------------------------------------------------------------------------------

    /// <summary>Letters, digits, spaces and <c>_ - . ( )</c>: a name every system takes.</summary>
    public static string? WhyBadName(string name)
    {
        if (name.Length == 0) return "Give it a name.";
        if (name.StartsWith('.') || name.EndsWith('.') || name != name.Trim()) return "A name cannot start or end with a dot or a space.";
        return name.All(c => char.IsLetterOrDigit(c) || c is ' ' or '_' or '-' or '.' or '(' or ')') ? null : "Use letters, digits, spaces, _ - . ( )";
    }

    /// <summary>Creates a folder in <paramref name="parent"/> and returns its path in the tree.</summary>
    public string CreateFolder(string parent, string name)
    {
        if (WhyBadName(name) is { } why) throw new IOException(why);
        string folder = Child(parent, name);
        if (Roots.Any(r => Directory.Exists(Join(r.Path, folder)))) throw new IOException($"There is already a folder {name} here.");
        Directory.CreateDirectory(Join(Full(_project.Assets), folder));
        return folder;
    }

    /// <summary>The directory of <paramref name="folder"/> under the root of one kind (the assets', unless told), made if need be.</summary>
    public string DirectoryOf(string folder, string? root = null)
    {
        string directory = Join(Full(root ?? _project.Assets), folder);
        Directory.CreateDirectory(directory);
        return directory;
    }

    /// <summary>Copies a file from elsewhere into <paramref name="folder"/>, where its kind goes.</summary>
    public string Import(string file, string folder)
    {
        string extension = System.IO.Path.GetExtension(file).ToLowerInvariant();
        string? root = extension is ".cs" or ".c" or ".h" ? _project.Scripts
            : extension == ShaderLibrary.Extension ? _project.CustomShaders : null;
        string target = System.IO.Path.Combine(DirectoryOf(folder, root), System.IO.Path.GetFileName(file));
        if (Same(Full(file), Full(target))) return target;
        if (File.Exists(target)) throw new IOException($"{System.IO.Path.GetFileName(file)} is already in this folder.");
        File.Copy(file, target);
        return target;
    }

    // ---- moving and renaming ---------------------------------------------------------------------

    public void Move(Entry entry, string folder)
    {
        if (Same(entry.Folder, folder)) return;
        if (InSkybox(entry.Folder) && entry.Root.Kind == RootKind.Assets) throw new IOException("The Skybox folder's files stay in it: the build takes that folder as it is.");
        if (OwnFolder(entry))   // a model in a folder of its own goes with its textures and side files
        {
            MoveFolder(entry.Folder, Child(folder, System.IO.Path.GetFileName(entry.Folder)));
            return;
        }
        var moves = new List<(string From, string To)> { (entry.Path, System.IO.Path.Combine(Join(entry.Root.Path, folder), entry.Name)) };
        if (AssetDatabase.TypeOf(entry.Path) == "Model")
            foreach (string side in new[] { ".bin", ".mtl" })
            {
                string beside = System.IO.Path.ChangeExtension(entry.Path, side);
                if (File.Exists(beside)) moves.Add((beside, System.IO.Path.Combine(Join(entry.Root.Path, folder), System.IO.Path.GetFileName(beside))));
            }
        Apply(moves);
    }

    /// <summary>True for the only model of a folder that bears its name (what an import makes: Models/tree/tree.glb).</summary>
    private static bool OwnFolder(Entry entry) =>
        entry.Folder.Length > 0 && AssetDatabase.TypeOf(entry.Path) == "Model" && Same(System.IO.Path.GetFileName(entry.Folder), entry.Stem)
        && Directory.EnumerateFiles(System.IO.Path.GetDirectoryName(entry.Path)!).Count(f => AssetDatabase.TypeOf(f) == "Model") == 1;

    /// <summary>Moves or renames a folder of the tree, in every root that has it.</summary>
    public void MoveFolder(string folder, string to)
    {
        if (folder.Length == 0 || folder == to) return;
        if (InSkybox(folder)) throw new IOException("The Skybox folder stays where it is: the build takes it from there.");
        if (to.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase)) throw new IOException("A folder cannot go inside itself.");
        var roots = Roots;
        if (!Same(folder, to) && roots.Any(r => Directory.Exists(Join(r.Path, to)))) throw new IOException($"There is already a folder {to}.");

        var moves = new List<(string From, string To)>();
        var directories = new List<(string From, string To)>();
        foreach (var root in roots)
        {
            string from = Join(root.Path, folder), into = Join(root.Path, to);
            if (!Directory.Exists(from)) continue;
            directories.Add((from, into));
            foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
                if (!file.EndsWith(AssetDatabase.ReferenceExtension, StringComparison.OrdinalIgnoreCase))
                    moves.Add((file, System.IO.Path.Combine(into, System.IO.Path.GetRelativePath(from, file))));
        }
        foreach (var (from, into) in directories)
        {
            Directory.CreateDirectory(into);   // empty folders go too
            foreach (var sub in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(System.IO.Path.Combine(into, System.IO.Path.GetRelativePath(from, sub)));
        }
        Apply(moves);
        foreach (var (from, _) in directories)
            if (Directory.Exists(from) && !Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).Any()) Directory.Delete(from, recursive: true);
    }

    /// <summary>Gives a file another name (its extension stays). Returns the new path.</summary>
    public string Rename(Entry entry, string stem)
    {
        if (WhyBadName(stem) is { } why) throw new IOException(why);
        string target = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(entry.Path)!, stem + System.IO.Path.GetExtension(entry.Path));
        Apply(new() { (entry.Path, target) });
        return target;
    }

    private static bool InSkybox(string folder) => Same(folder, Skybox) || folder.StartsWith(Skybox + "/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Moves files, each with its <c>.reference</c> (its identity, which the scenes follow). All or none is taken.</summary>
    private void Apply(List<(string From, string To)> moves)
    {
        foreach (var (from, to) in moves)
            if (!Same(Full(from), Full(to)) && File.Exists(to)) throw new IOException($"{System.IO.Path.GetFileName(to)} is already there.");
        AssetDatabase.Sync(_project);   // a file just added has its identity before it moves
        foreach (var (from, to) in moves)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(to)!);
            string reference = AssetDatabase.ReferenceFileOf(from);
            MoveFile(from, to);
            if (File.Exists(reference)) MoveFile(reference, AssetDatabase.ReferenceFileOf(to));
            CBackups.Moved(_project, from, to);
            AssetMoves.Register(from, to);
        }
        AssetDatabase.Sync(_project);

        static void MoveFile(string from, string to)
        {
            if (from == to) return;
            if (Same(from, to))   // only the capitals change, which some systems do not see as a move
            {
                File.Move(from, from + ".moving");
                File.Move(from + ".moving", to);
            }
            else File.Move(from, to);
        }
    }

    // ---- deleting --------------------------------------------------------------------------------

    /// <summary>Takes a file, or a folder of the tree, out of the project, into <c>backups/Trash</c> where it can be had back.</summary>
    public string Delete(Entry? entry, string? folder)
    {
        if (folder != null && (folder.Length == 0 || InSkybox(folder))) throw new IOException("This folder stays.");
        AssetDatabase.Sync(_project);
        string trash = System.IO.Path.Combine(_project.Root, Export.SceneBackups.FolderName, "Trash", DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff"));
        Directory.CreateDirectory(trash);
        string ignore = System.IO.Path.Combine(_project.Root, Export.SceneBackups.FolderName, ".gitignore");
        if (!File.Exists(ignore)) File.WriteAllText(ignore, "*\n");

        if (entry != null)
        {
            Take(entry.Path);
            if (File.Exists(AssetDatabase.ReferenceFileOf(entry.Path))) Take(AssetDatabase.ReferenceFileOf(entry.Path));
        }
        else
            foreach (var root in Roots)
            {
                string from = Join(root.Path, folder!);
                if (!Directory.Exists(from)) continue;
                foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).ToList()) Take(file);
                Directory.Delete(from, recursive: true);
            }
        return trash;

        void Take(string file)
        {
            string target = System.IO.Path.Combine(trash, System.IO.Path.GetRelativePath(_project.Root, file));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            File.Move(file, target);
        }
    }
}
