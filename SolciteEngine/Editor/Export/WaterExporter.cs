using SolciteEngine.Core;
using static SolciteEngine.Editor.Export.CodeWriter;

namespace SolciteEngine.Editor.Export;

/// <summary>Writes WaterGenerator.cs: lakes, seas and water that flows, with all their settings.</summary>
public static class WaterExporter
{
    public const string FileName = "WaterGenerator.cs";

    public static string Write(ExportContext context)
    {
        var w = new CodeWriter("The bodies of water of the game.", context.Namespace);

        w.Line("/// <summary>Lakes, ponds, seas and water that flows.</summary>");
        w.Open("public static class WaterGenerator");
        w.Open("public static void Build(Scene scene)");
        foreach (var water in context.Scene.Waters)
        {
            context.Waters++;
            w.Line($"scene.Add(new Water({F(water.Position.X)}, {F(water.Position.Y)}, {F(water.Position.Z)}, " +
                   $"{F(water.Width)}, {F(water.Depth)})");
            w.Initializer(water, null, exclude: new[] { "Position", "Level", "Width", "Depth" }, extra: new[] { $"Name = {Str(water.Name)}" }, closing: ");");
        }
        foreach (var fluid in context.Scene.Fluids)
        {
            context.Waters++;
            w.Line("{");
            w.Indent++;
            w.Line($"var water = new SolciteEngine.Core.Fluid.FluidVolume({F(fluid.Position.X)}, {F(fluid.Position.Y)}, {F(fluid.Position.Z)}, " +
                   $"{F(fluid.Width)}, {F(fluid.Depth)}, {F(fluid.CellSize)})");
            w.Initializer(fluid, null, exclude: new[] { "Position", "Width", "Depth", "CellSize" }, extra: new[] { $"Name = {Str(fluid.Name)}" });
            foreach (var source in fluid.Sources)
            {
                w.Line("water.Sources.Add(new SolciteEngine.Core.Fluid.FluidSource");
                w.Initializer(source, null, closing: ");");
            }
            // Where the water is when the game starts
            if (fluid.TotalVolume > 0 && context.Assets.WriteData("Water", Identifier(fluid.Name) + ".fluid", fluid.SaveWaterFile) is { } data)
                w.Line($"water.LoadWaterFile({Str(data)});");
            w.Line("scene.Add(water);");
            w.Indent--;
            w.Line("}");
        }
        w.Close();
        w.Close();
        return w.ToString();
    }
}
