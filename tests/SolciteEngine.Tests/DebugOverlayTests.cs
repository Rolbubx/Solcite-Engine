using SolciteEngine.UI;
using SolciteEngine.Utils;
using Xunit;

namespace SolciteEngine.Tests;

public class DebugOverlayTests
{
    [Fact]
    public void ActorsAreNamedLikeTheirFilesAndGrouped()
    {
        Assert.Equal("S_A_Cube, S_A_Big_Tree ×2, +1 more", DebugOverlay.ActorList(new[] { "Cube", "Big Tree", "Big Tree", "Plane" }, 2));
        Assert.Equal("none", DebugOverlay.ActorList(Array.Empty<string>(), 5));
    }

    [Fact]
    public void TheSlowestScriptsComeFirst()
    {
        var times = new Dictionary<string, double> { ["Slow"] = 2.5, ["Fast"] = 0.01 };
        Assert.Equal("Slow.cs ×1 2.50 ms, Fast.cs ×2 0.01 ms, +1 more",
            DebugOverlay.ScriptList(new[] { "Fast", "Idle", "Fast", "Slow" }, times, 2));
    }

    [Fact]
    public void TheCopiedReportHoldsEveryLine()
    {
        string report = DebugOverlay.Report(DebugOverlay.Summary(new[] { 0f, 10f, 30f }),
            new[] { ("Scene loaded", "Main") }, new[] { new LogEntry(1, new DateTime(2026, 1, 1, 12, 0, 0), "ERROR", "boom") });
        Assert.Equal("[Solcite debug]\n50 FPS · 20.0 ms average · 30.0 ms worst of 2 frames\nScene loaded : Main\nERROR 12:00:00 boom\n", report);
    }
}
