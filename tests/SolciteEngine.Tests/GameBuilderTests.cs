using System.Diagnostics;
using SolciteEngine.Editor;
using Xunit;

namespace SolciteEngine.Tests;

public class GameBuilderTests
{
    private static void WaitWhileRunning(GameBuilder builder)
    {
        for (int i = 0; i < 400 && builder.IsRunning; i++) Thread.Sleep(25);
        Assert.False(builder.IsRunning, "the process did not end");
    }

    private static ProcessStartInfo Dotnet(params string[] args)
    {
        var info = new ProcessStartInfo(GameBuilder.DotnetHost());
        foreach (var a in args) info.ArgumentList.Add(a);
        return info;
    }

    [Fact]
    public void ASuccessfulBuildKeepsItsOutput()
    {
        var builder = new GameBuilder();
        Assert.True(builder.Start(Dotnet("--version"), "out"));
        WaitWhileRunning(builder);

        Assert.Equal(BuildState.Succeeded, builder.State);
        Assert.Equal(0, builder.ExitCode);
        Assert.Matches(@"^\d+\.\d+", builder.LastLines(5).Last());
    }

    [Fact]
    public void AFailedBuildIsReportedWithItsExitCode()
    {
        var builder = new GameBuilder();
        builder.Start(Dotnet("publish", Path.Combine(Path.GetTempPath(), "no-such-project-" + Guid.NewGuid().ToString("N") + ".csproj")), "out");
        WaitWhileRunning(builder);

        Assert.Equal(BuildState.Failed, builder.State);
        Assert.NotEqual(0, builder.ExitCode);
        Assert.NotEmpty(builder.LastLines(10));
    }

    [Fact]
    public void ACommandThatDoesNotExistFailsWithAHint()
    {
        var builder = new GameBuilder();
        Assert.False(builder.Start(new ProcessStartInfo("solcite-no-such-program-" + Guid.NewGuid().ToString("N")), "out"));
        Assert.Equal(BuildState.Failed, builder.State);
        Assert.Contains(".NET 8 SDK", builder.Hint);
    }

    [Fact]
    public void ARunningBuildCanBeCancelledAndOnlyOneRunsAtATime()
    {
        var wait = OperatingSystem.IsWindows() ? new ProcessStartInfo("ping", "-n 60 127.0.0.1") : new ProcessStartInfo("sleep", "60");
        var builder = new GameBuilder();
        Assert.True(builder.Start(wait, "out"));
        Assert.True(builder.IsRunning);
        Assert.False(builder.Start(Dotnet("--version"), "out"));   // busy

        builder.Cancel();
        WaitWhileRunning(builder);
        Assert.Equal(BuildState.Cancelled, builder.State);
    }

    [Fact]
    public void AnExportWithoutDotnetIsReportedLikeABuild()
    {
        var builder = new GameBuilder();
        Assert.True(builder.Start((print, _) => print("copied"), "out"));
        WaitWhileRunning(builder);
        Assert.Equal(BuildState.Succeeded, builder.State);
        Assert.Equal("copied", builder.LastLines(1).Single());

        builder.Start((_, _) => throw new Editor.Export.ExportException("a.cs(1,1): error\nb.cs(2,2): error", "Fix it."), "out");
        WaitWhileRunning(builder);
        Assert.Equal(BuildState.Failed, builder.State);
        Assert.Equal(1, builder.ExitCode);
        Assert.Equal("Fix it.", builder.Hint);
        Assert.Equal(2, builder.LastLines(10).Length);

        builder.Start((_, cancel) => { cancel.WaitHandle.WaitOne(); cancel.ThrowIfCancellationRequested(); }, "out");
        Assert.True(builder.IsRunning);
        builder.Cancel();
        WaitWhileRunning(builder);
        Assert.Equal(BuildState.Cancelled, builder.State);
    }

    [Fact]
    public void ThePublishCommandTargetsThePlatformAndTheOutputFolder()
    {
        var command = GameBuilder.PublishCommand(Path.Combine("proj", "generated-game", "GeneratedGame.csproj"), "win-x64", "builds/Game-win-x64");
        var args = command.ArgumentList.ToList();
        Assert.Equal("publish", args[0]);
        Assert.Equal("win-x64", args[args.IndexOf("-r") + 1]);
        Assert.Equal("Release", args[args.IndexOf("-c") + 1]);
        Assert.Equal("builds/Game-win-x64", args[args.IndexOf("-o") + 1]);
    }

    [Fact]
    public void AnUnknownPlatformFallsBackToThisMachine()
    {
        Assert.Equal(GameBuilder.HostPlatform(), new BuildSettings { Platform = "amiga-m68k" }.TargetPlatform());
        Assert.Equal("osx-arm64", new BuildSettings { Platform = "osx-arm64" }.TargetPlatform());
        Assert.Contains(GameBuilder.HostPlatform(), GameBuilder.Platforms.Select(p => p.Rid));
    }
}
