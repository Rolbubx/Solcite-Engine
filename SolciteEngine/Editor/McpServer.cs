using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SolciteEngine.Utils;

namespace SolciteEngine.Editor;

/// <summary>What a tool answers: text, and optionally a PNG image (sent as an MCP image content block).</summary>
public sealed record McpReply(string Text, byte[]? Png = null);

/// <summary>
/// One tool of the MCP server: its name, description, JSON schema and the code that runs it (on the editor's thread).
/// A tool that can only answer later (a screenshot waits for the next frame to be drawn) sets <see cref="RunLater"/>
/// instead of <see cref="Run"/>: it is started on the editor's thread and answers when its task completes.
/// </summary>
public sealed record McpTool(string Name, string Description, JsonObject Schema, Func<JsonElement, string>? Run)
{
    public Func<JsonElement, Task<McpReply>>? RunLater { get; init; }
}

/// <summary>
/// A small MCP (Model Context Protocol) server inside the editor: JSON-RPC over HTTP (<c>POST http://127.0.0.1:port/mcp</c>,
/// the "Streamable HTTP" transport without streaming). Requests are read on a background thread; every tool call is
/// queued and run by <see cref="Pump"/> from the editor's update loop, because the scene and OpenGL belong to that thread.
/// Only listens on localhost. Start it with <c>--mcp [port]</c> (default 8765).
/// Listening on localhost is not enough (web pages in a browser and other users of the computer can reach it too), so a
/// request is only served if it carries the token (see <see cref="McpToken"/>), has no <c>Origin</c>, names this server
/// in <c>Host</c> and is <c>application/json</c>.
/// </summary>
public sealed class McpServer : IDisposable
{
    public const int DefaultPort = 8765;
    public const int MaxBodyBytes = 4 * 1024 * 1024;
    private const string ProtocolVersion = "2025-03-26";

    private readonly byte[] _authorization;   // the Authorization header a request must have

    private readonly HttpListener _listener = new();
    private readonly IReadOnlyDictionary<string, McpTool> _tools;
    private readonly ConcurrentQueue<(McpTool tool, JsonElement args, TaskCompletionSource<(McpReply reply, bool error)> done)> _queue = new();
    private readonly CancellationTokenSource _stop = new();

    public McpServer(IEnumerable<McpTool> tools, int port, string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        _authorization = Encoding.UTF8.GetBytes("Bearer " + token);
        _tools = tools.ToDictionary(t => t.Name);
        Port = port;
        _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        _listener.Prefixes.Add($"http://localhost:{port}/");
    }

    public int Port { get; }

    public void Start()
    {
        _listener.Start();
        Log.Info($"MCP server listening on http://127.0.0.1:{Port}/mcp ({_tools.Count} tools)");
        _ = Task.Run(AcceptLoop);
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener.Close(); } catch (ObjectDisposedException) { }
    }

    /// <summary>A tool call is waiting for <see cref="Pump"/>.</summary>
    public bool HasWork => !_queue.IsEmpty;

    /// <summary>Runs the queued tool calls. Called every frame by the editor (main thread).</summary>
    public void Pump()
    {
        while (_queue.TryDequeue(out var job))
        {
            var done = job.done;
            try
            {
                if (job.tool.RunLater is { } later)
                {
                    // Started here (on the editor's thread); it answers once its task completes, a frame or more later
                    later(job.args).ContinueWith(t => done.TrySetResult(t.IsCompletedSuccessfully
                        ? (t.Result, false)
                        : (new McpReply(t.Exception?.InnerException?.Message ?? "The call was cancelled."), true)), TaskScheduler.Default);
                }
                else done.TrySetResult((new McpReply(job.tool.Run!(job.args)), false));
            }
            catch (Exception e) { done.TrySetResult((new McpReply(e.Message), true)); }
        }
    }

    // ---- transport -------------------------------------------------------------------------------

    private async Task AcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
            _ = Task.Run(() => Handle(context));
        }
    }

    private async Task Handle(HttpListenerContext context)
    {
        var response = context.Response;
        try
        {
            // Checked before anything of the request is read
            int refused = Refusal(context.Request);
            if (refused != 0)
            {
                response.StatusCode = refused;
                if (refused == 401) response.AddHeader("WWW-Authenticate", "Bearer");
                return;
            }
            if (context.Request.HttpMethod != "POST")
            {
                response.StatusCode = 405;   // no server-initiated stream: POST only
                return;
            }

            string? body = await ReadBody(context.Request.InputStream);
            if (body == null)
            {
                response.StatusCode = 413;
                return;
            }

            JsonNode? reply;
            try
            {
                var request = JsonNode.Parse(body);
                reply = await DispatchOne(request);
            }
            catch (JsonException)
            {
                reply = Error(null, -32700, "Parse error");
            }

            if (reply == null)
            {
                response.StatusCode = 202;   // a notification: nothing to answer
                return;
            }
            byte[] bytes = Encoding.UTF8.GetBytes(reply.ToJsonString());
            response.ContentType = "application/json";
            response.OutputStream.Write(bytes, 0, bytes.Length);
        }
        catch (Exception e)
        {
            Log.Warn($"MCP request failed: {e.Message}");
            try { response.StatusCode = 500; } catch { /* already sent */ }
        }
        finally
        {
            response.Close();
        }
    }

    /// <summary>The HTTP status that refuses this request, or 0 to serve it.</summary>
    private int Refusal(HttpListenerRequest request)
    {
        // Browsers send Origin with every cross-site POST; MCP clients send none. No web page is allowed.
        if (request.Headers["Origin"] != null) return 403;
        // A web page whose domain was re-pointed to 127.0.0.1 (DNS rebinding) still names its own domain here
        string? host = request.Headers["Host"];
        if (host != $"127.0.0.1:{Port}" && host != $"localhost:{Port}") return 403;

        byte[] given = Encoding.UTF8.GetBytes(request.Headers["Authorization"] ?? "");
        if (!CryptographicOperations.FixedTimeEquals(given, _authorization)) return 401;

        // A page cannot send this type to another site without a preflight, which is never granted
        if (request.HttpMethod == "POST" && request.ContentType?.Split(';')[0].Trim().ToLowerInvariant() != "application/json") return 415;
        return 0;
    }

    /// <summary>The request body, or null if it is larger than <see cref="MaxBodyBytes"/>.</summary>
    private static async Task<string?> ReadBody(Stream input)
    {
        using var body = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await input.ReadAsync(buffer)) > 0)
        {
            if (body.Length + read > MaxBodyBytes) return null;
            body.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(body.ToArray());
    }

    private async Task<JsonNode?> DispatchOne(JsonNode? request)
    {
        if (request is not JsonObject message) return Error(null, -32600, "Invalid request");
        var id = message["id"]?.DeepClone();
        string? method = message["method"]?.GetValue<string>();
        if (id == null) return null;   // notification (e.g. notifications/initialized)

        switch (method)
        {
            case "initialize":
                return Result(id, new JsonObject
                {
                    ["protocolVersion"] = ProtocolVersion,
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = "solcite-engine", ["version"] = "0.1.0" },
                });
            case "ping":
                return Result(id, new JsonObject());
            case "tools/list":
                return Result(id, new JsonObject
                {
                    ["tools"] = new JsonArray(_tools.Values.Select(t => (JsonNode)new JsonObject
                    {
                        ["name"] = t.Name,
                        ["description"] = t.Description,
                        ["inputSchema"] = t.Schema.DeepClone(),
                    }).ToArray()),
                });
            case "tools/call":
                var parameters = message["params"] as JsonObject;
                string? name = parameters?["name"]?.GetValue<string>();
                if (name == null || !_tools.TryGetValue(name, out var tool))
                    return Error(id, -32602, $"Unknown tool '{name}'");

                var args = JsonSerializer.SerializeToElement(parameters!["arguments"] ?? new JsonObject());
                var done = new TaskCompletionSource<(McpReply, bool)>(TaskCreationOptions.RunContinuationsAsynchronously);
                _queue.Enqueue((tool, args, done));
                var finished = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(60)));
                var (reply, isError) = finished == done.Task
                    ? done.Task.Result
                    : (new McpReply("Timed out: the editor did not run the call (is the window minimised or busy?)."), true);
                var content = new JsonArray();
                if (reply.Png != null)
                    content.Add(new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(reply.Png), ["mimeType"] = "image/png" });
                content.Add(new JsonObject { ["type"] = "text", ["text"] = reply.Text });
                return Result(id, new JsonObject
                {
                    ["content"] = content,
                    ["isError"] = isError,
                });
            default:
                return Error(id, -32601, $"Method not found: {method}");
        }
    }

    private static JsonObject Result(JsonNode id, JsonNode result) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

    private static JsonObject Error(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
    };
}
