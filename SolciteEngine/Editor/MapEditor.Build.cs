using SolciteEngine.Gui;
using SolciteEngine.Utils;

namespace SolciteEngine.Editor;

/// <summary>The Build button: saves, closes the editor and hands over to the build window (<see cref="BuildHelper"/>).</summary>
public sealed partial class MapEditor
{
    private readonly GameBuilder _builder = new();
    private bool _buildAsked, _buildAndExitStarted;

    /// <summary>--build-game: build once the editor is up, wait for the build and close with its result as the exit code.</summary>
    private void DriveBuildAndExit()
    {
        if (!_window.BuildGameAndExit) return;
        if (!_buildAndExitStarted)
        {
            _buildAndExitStarted = true;
            BuildGame();
            if (!_builder.IsRunning) { Environment.ExitCode = 1; _window.Close(); }   // it could not even start
            return;
        }
        if (_builder.IsRunning) return;
        foreach (var line in _builder.LastLines(_builder.State == BuildState.Succeeded ? 1 : 30)) Log.Info(line);
        Environment.ExitCode = _builder.State == BuildState.Succeeded ? 0 : 1;
        _window.Close();
    }

    /// <summary>Save, then build the game for the chosen platform into <c>builds/</c> in the project.</summary>
    private void BuildGame()
    {
        if (Paths == null) { Say("Open a project first.", error: true); return; }
        if (!TryCompileGame()) return;
        var settings = BuildSettings.Load(Paths);
        Say($"Building {settings.ExecutableName()} for {settings.TargetPlatform()}...");
        if (_builder.Build(Paths, settings) is { } error) Say(error, error: true);
    }

    private UiRect Centered(float width, float height)
    {
        var view = _window.Viewport;
        return new UiRect(view.X + (view.Width - width) * 0.5f, view.Y + (view.Height - height) * 0.4f, width, height);
    }

    private const WindowFlags QuestionFlags = WindowFlags.Title | WindowFlags.Movable | WindowFlags.AutoFit;

    /// <summary>What the Build button asks before it closes the editor.</summary>
    private void DrawBuildQuestion()
    {
        if (!_buildAsked) return;
        var g = G;
        if (g.Begin("Build the game?", Centered(420f, 170f), QuestionFlags))
        {
            g.TextWrapped("The project is saved, then the editor closes and the build window opens. The editor opens again when the build is finished.");
            g.TextWrapped("What runs in the editor stops: a terminal in the Agents tab, the MCP server, a collaboration session.", dim: true);
            g.Spacing(4f);
            if (g.Button("Continue", 120f, ButtonStyle.Primary)) OpenBuildHelper();
            g.SameLine();
            if (g.Button("Cancel", 120f)) _buildAsked = false;
        }
        g.End();
    }

    private void OpenBuildHelper()
    {
        _buildAsked = false;
        if (Paths == null) { Say("Open a project first.", error: true); return; }
        if (!TryCompileGame()) return;   // it said why: the editor stays open
        if (EditorProcess.Start(EditorProcess.Open(Paths).Append("--build-helper").ToArray()) is { } error)
            Say($"Could not open the build window: {error}", error: true);
        else _window.Close();
    }

    /// <summary>The editor is back after a build: where the game is.</summary>
    private void DrawBuiltGame()
    {
        if (_window.BuiltGame is not { } folder) return;
        var g = G;
        if (g.Begin("Game built", Centered(420f, 150f), QuestionFlags))
        {
            g.TextWrapped("The game is ready:");
            g.TextWrapped(Paths != null ? Path.GetRelativePath(Paths.Root, folder) : folder, dim: true);
            g.Spacing(4f);
            if (g.Button("Open folder", 120f, ButtonStyle.Primary)) { GameBuilder.OpenFolder(folder); _window.BuiltGame = null; }
            g.SameLine();
            if (g.Button("Close", 120f)) _window.BuiltGame = null;
        }
        g.End();
    }
}
