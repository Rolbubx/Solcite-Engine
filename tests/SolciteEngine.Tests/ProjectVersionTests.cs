using SolciteEngine.Editor;

namespace SolciteEngine.Tests;

public sealed class ProjectVersionTests
{
    [Fact]
    public void StampsTheEngineVersionAndKeepsTheOtherFields()
    {
        string root = Directory.CreateTempSubdirectory("solcite-stamp-").FullName;
        try
        {
            var project = ProjectPaths.Create(root, "Stamp", out string error);
            Assert.True(project != null, error);
            string file = Path.Combine(project!.Root, ProjectPaths.ProjectFileName);

            project.StampEngineVersion("1.2.3");

            string json = File.ReadAllText(file);
            Assert.Contains("\"EngineVersion\": \"1.2.3\"", json);
            Assert.Contains("\"Name\": \"Stamp\"", json);
            Assert.NotNull(ProjectPaths.Open(project.Root, out _));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
