using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using SolciteEngine.Core;
using SolciteEngine.Gui;

namespace SolciteEngine.Editor;

// Materials (.material files, see MaterialLibrary): creating them, linking objects to them, and keeping the two in
// step. Whatever edits a linked object's material (the Inspector, Undo, an agent, a collaborator) is editing the file:
// TickMaterials sees it, saves it and copies it into every other object that uses it.
public sealed partial class MapEditor
{
    /// <summary>What each linked object's material was when it last agreed with its file.</summary>
    private readonly ConditionalWeakTable<Material, Synced> _synced = new();

    private sealed record Synced(string Asset, string State);

    private DateTime _lastMaterialSync;

    // the material file shown in the Inspector, and what was selected when it was clicked
    private string? _inspectedMaterial;
    private Material? _inspected;
    private string _inspectedState = "";
    private object? _selectionThen;

    private void TickMaterials()
    {
        if ((DateTime.UtcNow - _lastMaterialSync).TotalMilliseconds < 100) return;
        _lastMaterialSync = DateTime.UtcNow;

        var linked = Scenes.SelectMany(s => s.Traverse()).Where(o => o.Material.Asset.Length > 0).ToList();
        foreach (var obj in linked)
        {
            var material = obj.Material;
            if (MaterialLibrary.State(material.Asset) is not { Length: > 0 } file) continue;
            _synced.TryGetValue(material, out var synced);
            if (Playing)
            {
                // What scripts change while playing stays on the object; only a change of the file reaches it
                if (synced != null && synced.State != file)
                {
                    MaterialLibrary.Link(material, material.Asset);
                    Remember(material, file);
                }
                continue;
            }
            if (synced != null && synced.Asset == material.Asset)
            {
                string now = MaterialLibrary.Capture(material);
                if (now != synced.State)   // edited on this object: the file follows (the others do on their turn)
                {
                    if (now != file) SaveMaterial(material.Asset, now);
                    Remember(material, now);
                    continue;
                }
                if (synced.State == file) continue;
            }
            // New to us, or the file changed
            MaterialLibrary.Link(material, material.Asset);
            Remember(material, MaterialLibrary.Capture(material));
        }
    }

    /// <summary>After Play: the files win over what scripts did to the linked objects.</summary>
    private void ForgetMaterialEdits() => _synced.Clear();

    /// <summary>Before a Save: the prefabs' copies of their materials, which the game reads, are brought up to date.</summary>
    private void RefreshPrefabMaterials()
    {
        if (Paths == null) return;
        var files = new[] { Paths.Assets, Paths.Prefabs }.Where(Directory.Exists)
            .SelectMany(f => Directory.EnumerateFiles(f, "*" + Prefab.Extension, SearchOption.AllDirectories))
            .Select(Path.GetFullPath).Distinct().ToList();
        Prefabs.RefreshMaterials(files);
    }

    private void Remember(Material material, string state) => _synced.AddOrUpdate(material, new Synced(material.Asset, state));

    private bool SaveMaterial(string name, string state)
    {
        if (MaterialLibrary.FindFile(name) is not { } file) return false;
        try
        {
            MaterialLibrary.Save(file, state);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say($"Could not save the material {name}: {e.Message}", error: true);
            return false;
        }
    }

    /// <summary>Writes a new material file with <paramref name="like"/>'s values. Throws an <see cref="IOException"/> if it cannot.</summary>
    private void CreateMaterial(string folder, string name, Material like)
    {
        if (ProjectFiles.WhyBadName(name) is { } why) throw new IOException(why);
        MaterialLibrary.Refresh();
        if (MaterialLibrary.FindFile(name) != null) throw new IOException($"There is already a material called {name}.");
        MaterialLibrary.Save(Path.Combine(Files!.DirectoryOf(folder), name + MaterialLibrary.Extension), MaterialLibrary.Capture(like));
        MaterialLibrary.Refresh();
    }

    private void UseMaterial(GameObject obj, string name)
    {
        MaterialLibrary.Link(obj.Material, name);
        Remember(obj.Material, MaterialLibrary.Capture(obj.Material));
        Selected = obj;
        _inspectedMaterial = null;
        MarkEdited();
        Say($"'{obj.Name}' now uses the material {name}.");
    }

    /// <summary>Above an object's material settings: which material file it uses.</summary>
    public void DrawMaterialLink(GameObject obj)
    {
        var g = G;
        if (Paths == null) return;
        var material = obj.Material;
        var names = new List<string> { "(its own)" };
        names.AddRange(MaterialLibrary.Names);
        int index = Math.Max(0, names.FindIndex(n => string.Equals(n, material.Asset, StringComparison.OrdinalIgnoreCase)));
        if (g.Combo("Material", ref index, names))
        {
            if (index == 0) material.Asset = "";   // keeps the values it has
            else UseMaterial(obj, names[index]);
            MarkEdited();
        }

        if (material.Asset.Length == 0)
        {
            if (g.IconTextButton(IconKind.Plus, "New material from this"))
            {
                string name = FreeMaterialName(obj.Name);
                try
                {
                    CreateMaterial("Materials", name, material);
                    UseMaterial(obj, name);
                    Rescan();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Say(e.Message, error: true);
                }
            }
        }
        else if (MaterialLibrary.FindFile(material.Asset) == null)
            g.TextStatus($"No material called '{material.Asset}': these values are the last ones it gave.", error: true);
        else g.TextWrapped("Shared: a change here changes every object using this material.", dim: true);
    }

    private static string FreeMaterialName(string wanted)
    {
        string stem = PrefabLibrary.CleanName(wanted) is { Length: > 0 } clean ? clean : "Material";
        MaterialLibrary.Refresh();
        string name = stem;
        for (int i = 2; MaterialLibrary.FindFile(name) != null; i++) name = $"{stem} {i}";
        return name;
    }

    /// <summary>The texture of a material, among the project's images.</summary>
    public void DrawTexturePicker(Material material)
    {
        var g = G;
        var textures = _entries.Where(e => AssetDatabase.TypeOf(e.Path) == "Texture").ToList();
        var names = new List<string> { "(model default)" };
        names.AddRange(textures.Select(e => e.Folder.Length == 0 ? e.Name : $"{e.Folder}/{e.Name}"));
        string? current = material.DiffuseMap?.Path is { } p ? Path.GetFullPath(AssetMoves.Follow(p)) : null;
        int index = current == null ? 0 : textures.FindIndex(e => string.Equals(Path.GetFullPath(e.Path), current, StringComparison.OrdinalIgnoreCase)) + 1;
        if (current != null && index == 0)   // an image from elsewhere (made in code, or shipped by a Save)
        {
            index = names.Count;
            names.Add(Path.GetFileName(current));
        }
        if (!g.Combo("Texture", ref index, names) || index > textures.Count) return;
        try
        {
            material.DiffuseMap = index == 0 ? null : ModelCache.GetTexture(textures[index - 1].Path);
            material.MissingTexture = null;
            MarkEdited();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            Say($"Could not load the texture: {e.Message}", error: true);
        }
    }

    // ---- the material file in the Inspector ------------------------------------------------------

    private (object?, object?, object?, object?, object?, bool, bool, bool, EditorTool) SelectionNow =>
        (Selected, SelectedLight, SelectedWater, SelectedFluid, SelectedSound, VolumeSelected, EnvironmentSelected, GrassSelected, Tool);

    private void InspectMaterial(string name)
    {
        _inspectedMaterial = name;
        _inspected = null;
        _selectionThen = SelectionNow;
        _rightTab = RightInspector;
    }

    /// <summary>Shows the clicked material file, until something else is selected.</summary>
    private bool DrawMaterialAssetInspector()
    {
        if (_inspectedMaterial is not { } name) return false;
        if (!SelectionNow.Equals(_selectionThen) || MaterialLibrary.State(name) is not { Length: > 0 } state)
        {
            _inspectedMaterial = null;
            return false;
        }

        var g = G;
        if (_inspected == null || (state != _inspectedState && MaterialLibrary.Capture(_inspected) == _inspectedState))
        {
            _inspected = new Material();
            MaterialLibrary.Apply(_inspected, (JsonObject)JsonNode.Parse(state)!, name);
            _inspectedState = MaterialLibrary.Capture(_inspected);
        }
        g.Heading(name);
        g.TextDim("Material");
        g.TextWrapped("Drag it from the Project panel onto an object. A change here changes every object using it.", dim: true);
        _window.DebugUI.DrawMaterialFields(_inspected);

        string now = MaterialLibrary.Capture(_inspected);
        if (now != _inspectedState && SaveMaterial(name, now)) _inspectedState = now;
        return true;
    }

    private string? RenameMaterial(ProjectFiles.Entry entry, string name)
    {
        string old = entry.Stem;
        if (ProjectFiles.WhyBadName(name) is { } why) return why;
        if (NameTaken(new[] { MaterialLibrary.Extension }, entry, name)) return $"There is already a material called {name}.";

        string? problem = FileAction(() => { Files!.Rename(entry, name); return $"Renamed the material {old} to {name}."; });
        if (problem != null) return problem;
        MaterialLibrary.Refresh();
        foreach (var scene in Scenes)
            foreach (var obj in scene.Traverse())
                if (string.Equals(obj.Material.Asset, old, StringComparison.OrdinalIgnoreCase)) obj.Material.Asset = name;
        RewritePrefabs(prefab => ReplaceString(prefab, "MaterialAsset", old, name));
        if (_inspectedMaterial == old) _inspectedMaterial = name;
        SaveRenamed();
        return null;
    }
}
