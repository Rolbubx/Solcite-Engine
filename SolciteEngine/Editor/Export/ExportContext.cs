using SolciteEngine.Core;
using SolciteEngine.UI;

namespace SolciteEngine.Editor.Export;

/// <summary>What <see cref="SceneWriter"/> needs: the scene being written, the places to write to and counters for the final report.</summary>
public sealed class ExportContext
{
    public ExportContext(Scene scene, ProjectPaths paths, UiCanvas ui, AssetShipper assets, List<string> warnings)
    {
        Scene = scene;
        Paths = paths;
        Ui = ui;
        Assets = assets;
        Warnings = warnings;
    }

    public Scene Scene { get; }
    public ProjectPaths Paths { get; }
    public UiCanvas Ui { get; }
    public AssetShipper Assets { get; }
    public List<string> Warnings { get; }

    /// <summary>The numbers of the objects that lights and sounds are attached to.</summary>
    internal Dictionary<GameObject, int> Numbers { get; } = new();

    public int Objects { get; set; }
    public int Terrains { get; set; }
    public int Waters { get; set; }
    public int UiElements { get; set; }
    public int Sounds { get; set; }
}
