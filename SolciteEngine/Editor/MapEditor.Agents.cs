using System.Text.Json.Nodes;
using SolciteEngine.Gui;

namespace SolciteEngine.Editor;

// The Agents tab: a terminal in front of the 3D view, where Claude Code starts in the project's folder, already
// connected to this editor's MCP server.
public sealed partial class MapEditor
{
    private const string AgentTerminalId = "agentTerminal";

    private AgentTerminal? _agent;
    private bool _agentsFront;
    private string? _agentError;

    /// <summary>Brings the Agents tab forward, starting its terminal the first time.</summary>
    public void ShowAgents()
    {
        Show(null);
        _agentsFront = true;
        if (_agent == null && _agentError == null) StartAgent();
        G.FocusTerminal(AgentTerminalId);
    }

    private void StartAgent()
    {
        _agent?.Dispose();
        _agent = null;
        _agentError = null;
        try
        {
            if (_mcp == null) StartMcp(int.TryParse(_mcpPortText, out int port) ? port : McpServer.DefaultPort);
            _agent = AgentTerminal.Start(Paths?.Root ?? Environment.CurrentDirectory);
            // Typed into the shell: when claude ends (or is not installed) the shell is still there
            _agent.Write(_mcp == null ? "claude\r" : $"claude --mcp-config \"{WriteAgentMcpConfig(_mcp.Port)}\"\r");
        }
        catch (Exception e)
        {
            _agentError = e.Message;
            Say($"The agent terminal could not start: {e.Message}", error: true);
        }
    }

    /// <summary>How Claude Code finds this editor. It holds the token, so only this user may read it.</summary>
    private string WriteAgentMcpConfig(int port)
    {
        string file = Path.Combine(Path.GetDirectoryName(McpToken.DefaultPath)!, "agent-mcp.json");
        var config = new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                ["solcite"] = new JsonObject
                {
                    ["type"] = "http",
                    ["url"] = $"http://127.0.0.1:{port}/mcp",
                    ["headers"] = new JsonObject { ["Authorization"] = "Bearer " + _mcpToken },
                },
            },
        };
        File.Delete(file);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var writer = new StreamWriter(file, options)) writer.Write(config.ToJsonString());
        return file;
    }

    private void DrawAgents(UiRect area)
    {
        if (!_agentsFront) return;
        var g = G;
        if (g.Begin("AgentsView", area, WindowFlags.Fixed | WindowFlags.Panel | WindowFlags.NoScroll))
        {
            if (g.Button("Restart##agent", 80f)) { StartAgent(); g.FocusTerminal(AgentTerminalId); }
            g.Tooltip("End this terminal and start Claude Code again.");
            g.SameLine();
            g.TextDim(_agent is { Exited: true } ? "The shell has ended." :
                _mcp == null ? "MCP server stopped: the agent cannot reach the editor." : $"Connected to the editor on port {_mcp.Port}.");
            if (_agent != null) g.Terminal(AgentTerminalId, _agent, MathF.Max(80f, area.Height - 56f));
            else if (_agentError != null) g.TextWrapped(_agentError);
        }
        g.End();
    }
}
