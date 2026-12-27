using SolciteEngine.Utils;
using Xunit;

namespace SolciteEngine.Tests;

/// <summary>Solcite Crash Report's files: the log of a run, the report of a crash, a run that ended without closing.</summary>
public sealed class CrashReportTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "solcite-crash-" + Guid.NewGuid().ToString("N"));

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void TheReportHasTheErrorTheSceneAndTheLastLinesOfTheLog()
    {
        var session = new CrashSession(_folder, "My Game") { Describe = () => "Scene: Level2" };
        var console = new StringWriter();
        using (var tee = session.Tee(console))
            for (int i = 0; i < 300; i++) tee.WriteLine($"line {i};");
        string report = File.ReadAllText(session.WriteReport(new InvalidOperationException("boom")));
        session.Dispose();

        Assert.Contains("Game: My Game", report);
        Assert.Contains("Scene: Level2", report);
        Assert.Contains("line 299;", report);
        Assert.DoesNotContain("line 99;", report);
        Assert.Contains("line 0;", console.ToString());
        Assert.Contains("line 0;", File.ReadAllText(session.LogFile));
        Assert.Equal("System.InvalidOperationException: boom", CrashReportWindow.ErrorLine(report));
    }

    [Fact]
    public void ARunThatDidNotCloseIsReportedByTheNextOne()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "log-old.log"), "loading Level3");
        File.WriteAllText(Path.Combine(_folder, $"running-{int.MaxValue}.marker"), "log-old.log");   // no such process

        var session = new CrashSession(_folder, "My Game");
        string report = File.ReadAllText(Assert.Single(session.Recovered));
        session.Dispose();

        Assert.Contains("ended without closing", report);
        Assert.Contains("loading Level3", report);
        Assert.Empty(Directory.GetFiles(_folder, "running-*"));
        var next = new CrashSession(_folder, "My Game");
        Assert.Empty(next.Recovered);
        next.Dispose();
    }
}
