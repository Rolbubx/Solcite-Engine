using System.Diagnostics;
using SolciteHub.Core;

namespace SolciteHub.Tests;

/// <summary>Runs where SOLCITE_SOURCE_ZIP names the source code as GitHub gives it (the CI job "Build from the source archive").</summary>
public sealed class SourceArchiveFactAttribute : FactAttribute
{
    public const string Variable = "SOLCITE_SOURCE_ZIP";

    public SourceArchiveFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Variable))) Skip = $"Needs {Variable}.";
    }
}

public sealed class SourceArchiveTests
{
    // What the Hub does with a release's source code: unpack what it keeps of it, and publish the editor from that alone
    [SourceArchiveFact]
    public void TheEditorBuildsFromWhatTheHubUnpacks()
    {
        string work = Path.Combine(Path.GetTempPath(), "solcite-source-" + Guid.NewGuid().ToString("N"));
        try
        {
            string source = Path.Combine(work, "source");
            SourceBuilder.UnpackSource(Environment.GetEnvironmentVariable(SourceArchiveFactAttribute.Variable)!, source);
            string root = Environment.GetEnvironmentVariable("DOTNET_ROOT")
                ?? throw new InvalidOperationException("DOTNET_ROOT must name the folder of dotnet");
            var command = SourceBuilder.Command(source, "0.0.0", root, Path.Combine(work, "editor"));

            using var process = Process.Start(command)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, output.Result + error.Result);
            Assert.True(File.Exists(Path.Combine(work, "editor", "SolciteEngine.dll")));
        }
        finally
        {
            if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
        }
    }
}
