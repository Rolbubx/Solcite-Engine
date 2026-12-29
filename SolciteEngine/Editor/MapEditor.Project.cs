using SolciteEngine.Core;
using SolciteEngine.Gui;
using OpenTK.Mathematics;

namespace SolciteEngine.Editor;

// The bottom panel, like Unity: the Project browser (every file of the project, see MapEditor.Files.cs), the Console
// (messages and errors) and the API reference for scripts.
public sealed partial class MapEditor
{
    private static readonly string[] BottomTabs = { "Project", "Console", "API" };
    private static readonly IconKind[] BottomIcons = { IconKind.Folder, IconKind.Text, IconKind.Code };
    private const int BottomProject = 0, BottomConsole = 1;
    private const float BottomHeader = 26f, FolderColumn = 170f;

    /// <summary>Something in the Project panel: dragged into the viewport (or onto an object, for scripts) it is added to the scene.</summary>
    private sealed record PaletteItem(string Name, string Kind, Func<Mesh>? Make, string? Path, ProjectFiles.Entry? File = null);

    private static readonly PaletteItem[] Primitives =
    {
        new("Cube", "primitive", () => Utils.Primitives.Cube(1f), null),
        new("Sphere", "primitive", () => Utils.Primitives.Sphere(0.5f, 32), null),
        new("Plane", "primitive", () => Utils.Primitives.Plane(4f, 4f, 1), null),
        new("Cylinder", "primitive", () => Utils.Primitives.Cylinder(0.5f, 1f, 32), null),
        new("Cone", "primitive", () => Utils.Primitives.Cone(0.5f, 1f, 32), null),
        new("Capsule", "primitive", () => Utils.Primitives.Capsule(0.35f, 1.5f, 24), null),
        new("Torus", "primitive", () => Utils.Primitives.Torus(0.6f, 0.2f, 40, 20), null),
        new("Puddle", "puddle", () => Utils.Primitives.Cylinder(1f, 0.1f, 32), null),
        new("Decal", "decal", () => Utils.Primitives.Cube(1f), null),
        new("SoundZone", "soundzone", () => Utils.Primitives.Cube(1f), null),
        new("Fire", "particles", () => Utils.Primitives.Cube(0.25f), null),
        new("Smoke", "particles", () => Utils.Primitives.Cube(0.25f), null),
        new("Sparks", "particles", () => Utils.Primitives.Cube(0.25f), null),
        new("Fountain", "particles", () => Utils.Primitives.Cube(0.25f), null),
        new("Snow", "particles", () => Utils.Primitives.Cube(0.25f), null),
    };

    private int _bottomTab;
    private string? _projectSelection;
    private string _projectFilter = "";

    private string _apiFilter = "";
    private ApiReference? _api;
    private string _apiScripts = "";

    private void DrawBottomPanel(UiRect area, WindowFlags dock)
    {
        var g = G;
        var header = new UiRect(area.X, area.Y, area.Width, BottomHeader);
        var body = new UiRect(area.X, header.Bottom, area.Width, area.Height - BottomHeader);

        if (g.Begin("BottomTabs", header, dock | WindowFlags.NoScroll))
        {
            int errors = _output.Count(o => o.error);
            var labels = new[] { BottomTabs[0], errors > 0 ? $"Console ({errors})" : BottomTabs[1], BottomTabs[2] };
            _bottomTab = g.TabBar("bottomtabs", labels, _bottomTab, BottomIcons, flush: true);
        }
        g.End();

        if (_bottomTab == BottomProject)
        {
            DrawProjectBrowser(body, dock);
        }
        else if (_bottomTab == BottomConsole)
        {
            if (g.Begin("Console", body, dock | WindowFlags.NoScroll)) DrawConsole();
            g.End();
        }
        else
        {
            if (g.Begin("Api", body, dock)) DrawApi();
            g.End();
        }
    }

    // ---- dropping project items into the scene ---------------------------------------------------

    /// <summary>A project item released over the viewport (not over a panel): added where the mouse points, or attached to the object under it (scripts).</summary>
    private void HandlePaletteDrop()
    {
        if (!G.TryGetDrop(out var payload, out bool overUi) || payload is not PaletteItem item) return;
        if (overUi || !_window.Viewport.Contains(_window.MousePosition)) return;
        if (item.Kind is "file" or "texture" or "code") return;

        switch (item.Kind)
        {
            case "script":
                var ray = _window.GetMouseRay();
                var target = Scene.Raycast(ray.Origin, ray.Direction);
                if (target is { EditorOnly: false }) AttachScript(target, item);
                else Say($"Drop {item.Name} onto an object to attach it.", error: true);
                break;
            case "material":
                var pointer = _window.GetMouseRay();
                var hit = Scene.Raycast(pointer.Origin, pointer.Direction);
                if (hit is { EditorOnly: false }) UseMaterial(hit, item.Name);
                else Say($"Drop {item.Name} onto an object to use it.", error: true);
                break;
            case "shader":
                Say("Pick a shader in the Material section of an object or of a material.", error: true);
                break;
            case "skyshader":
                Scene.Skybox ??= new Skybox(new PhysicalSky { Clouds = new CloudLayer() });
                Scene.Skybox.CustomShader = new ScreenShaderUse(item.Name);
                SelectEnvironment();
                Say($"The sky of '{Scene.Name}' now uses the sky shader {item.Name} (Environment > Sky).");
                break;
            case "screenshader":
                Scene.Volume.AddScreenShader(item.Name);
                SelectVolume();
                Say($"Added the screen shader {item.Name} to the Volume of '{Scene.Name}'.");
                break;
            case "sound":
                ImportSound(item.Path!, _window.GetMouseWorldPosition());
                break;
            default:
                Spawn(item, _window.GetMouseWorldPosition());
                break;
        }
    }

    /// <summary>Attaches the script class of a Scripts/*.cs file to an object (like dropping a script on an object in Unity).</summary>
    private void AttachScript(GameObject obj, PaletteItem script)
    {
        if (Playing)
        {
            Say("Stop playing to attach scripts.", error: true);
            return;
        }
        var type = Scripts.Types.FirstOrDefault(t => t.Name == script.Name);
        if (type == null)
        {
            Say($"No compiled script class called {script.Name} (check {script.Name}.cs and the Console).", error: true);
            return;
        }
        obj.AddScript(type);
        Selected = obj;
        Say($"Attached {type.Name} to '{obj.Name}'.");
    }

    // ---- console ---------------------------------------------------------------------------------

    private void DrawConsole()
    {
        var g = G;
        if (g.IconTextButton(IconKind.Trash, "Clear", 100f)) _output.Clear();
        g.SameLine();
        g.TextDim($"{_output.Count} message(s), {_output.Count(o => o.error)} error(s)");

        g.BeginChild("outputlist", g.AvailableHeight - 4f, border: true);
        foreach (var (text, error) in _output)
        {
            if (error) g.TextStatus(text, true);
            else g.TextWrapped(text);
        }
        if (_scrollOutput)
        {
            g.ScrollToEnd();
            _scrollOutput = false;
        }
        g.EndChild();
    }

    // ---- API reference ---------------------------------------------------------------------------

    /// <summary>The scripting API as a searchable list, with the descriptions from the source comments.</summary>
    private void DrawApi()
    {
        var g = G;
        // Rebuilt when the project changes: the members are ranked by the uses in this project's scripts.
        string scripts = Paths?.Scripts ?? "";
        if (_api == null || _apiScripts != scripts) { _api = new ApiReference(scripts); _apiScripts = scripts; }
        g.InputTextBare("##apifilter", ref _apiFilter, "Search the API: rain, sound, push, controller, LoadScene...", 420f);
        g.Spacing(2f);

        bool filtering = !string.IsNullOrWhiteSpace(_apiFilter);
        string? topic = null;
        foreach (var type in _api.Search(_apiFilter))
        {
            if (type.Topic != topic)
            {
                topic = type.Topic;
                g.SeparatorText(topic);
            }
            if (!g.CollapsingHeader($"{type.Name}##api{type.Name}", defaultOpen: filtering)) continue;
            if (type.Summary.Length > 0) g.TextWrapped(type.Summary, dim: true);
            if (type.Example.Length > 0)
                foreach (var line in type.Example.Split('\n').Take(12)) g.TextWrapped("   " + line, dim: true);
            foreach (var member in type.Members.Take(filtering ? 60 : 200))
            {
                g.TextWrapped(member.Signature);
                if (member.Summary.Length > 0) g.TextWrapped("   " + member.Summary, dim: true);
                if (member.Example.Length > 0)
                    foreach (var line in member.Example.Split('\n').Take(6)) g.TextWrapped("   " + line, dim: true);
            }
        }
    }

    // ---- the external code editor ----------------------------------------------------------------

    private string DescribeEditor() => Settings.ExternalEditor.Trim().ToLowerInvariant() switch
    {
        "" or "default" => "your default editor",
        "code" => "Visual Studio Code",
        "code-insiders" => "Visual Studio Code Insiders",
        "rider" => "Rider",
        _ => Settings.ExternalEditor,
    };

    private void OpenInEditor(string path)
    {
        if (Paths == null) return;
        if (Settings.BuiltInCodeEditor && IsCodeFile(path) && File.Exists(path)) OpenDocument(path);
        else OpenExternally(path);
    }

    private void OpenExternally(string path)
    {
        if (Paths == null) return;
        if (!ExternalEditor.Open(Settings.ExternalEditor, Paths.Root, path, out var message)) Say(message, error: true);
        else Say(message);
    }
}
