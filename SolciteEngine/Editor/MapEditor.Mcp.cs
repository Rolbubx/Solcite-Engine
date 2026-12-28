using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SolciteEngine.Core;
using SolciteEngine.Gui;
using SolciteEngine.Scripting;
using SolciteEngine.Utils;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace SolciteEngine.Editor;

// The MCP tools: execute_script, create_script, compile_game, create_object, delete_object, get_tree, attach_component,
// set_properties, set_camera, focus_object, screenshot, get_logs, play, stop, send_input, wait_and_capture and
// describe_type. They run on the editor's thread (McpServer.Pump,
// called from Update), so they can touch the scene freely; screenshot answers a few frames later, once the view is drawn.
public sealed partial class MapEditor
{
    private McpServer? _mcp;
    private string _mcpToken = "";
    private readonly ScriptCompiler _mcpCompiler = new();   // its own compiler: the project's scripts keep theirs

    private List<string>? _capture;   // while set, Say() also lands here (what a tool reports back)

    private static readonly string[] ShapeNames = { "Cube", "Sphere", "Plane", "Cylinder", "Cone", "Capsule", "Torus", "Puddle", "Decal", "SoundZone", "Fire", "Smoke", "Sparks", "Fountain", "Snow" };

    /// <summary>Runs the MCP calls that are waiting. Each one is a step of its own, apart from what was done by hand before it.</summary>
    public void PumpMcp()
    {
        if (_mcp is not { HasWork: true }) return;
        CommitHistory();
        _mcp.Pump();
        MarkEdited();
    }

    /// <summary>Starts the MCP server on <paramref name="port"/> (see <c>--mcp</c>).</summary>
    public void StartMcp(int port)
    {
        try
        {
            _mcpToken = McpToken.LoadOrCreate(McpToken.DefaultPath);
            _mcp = new McpServer(McpTools(), port, _mcpToken);
            _mcp.Start();
            Say($"MCP server on http://127.0.0.1:{port}/mcp (clients need the token in {McpToken.DefaultPath})");
        }
        catch (Exception e)
        {
            _mcp?.Dispose();
            _mcp = null;
            Say($"MCP server could not start on port {port}: {e.Message}", error: true);
        }
    }

    /// <summary>Stops the MCP server (the toolbar's MCP button).</summary>
    public void StopMcp()
    {
        if (_mcp == null) return;
        int port = _mcp.Port;
        _mcp.Dispose();
        _mcp = null;
        Say($"MCP server stopped (was on port {port}).");
    }

    private string _mcpPortText = McpServer.DefaultPort.ToString();

    private void DrawMcpPopup()
    {
        var g = G;
        if (!g.BeginPopup("##mcp", 400f)) return;
        g.Heading("MCP server");
        g.TextWrapped("Lets an AI client (Claude Code...) drive this editor: create and delete objects, run C# on the open scene, " +
                      "write scripts and compile. It only listens on this computer, and a client needs your secret token " +
                      "(the copied command has it: don't share it).", dim: true);
        g.Spacing(4f);

        if (_mcp == null)
        {
            g.InputText("Port", ref _mcpPortText, McpServer.DefaultPort.ToString());
            _mcpPortText = new string(_mcpPortText.Where(char.IsDigit).Take(5).ToArray());
            bool valid = int.TryParse(_mcpPortText, out int port) && port is >= 1024 and <= 65535;
            if (g.Button("Start MCP server", 0f, ButtonStyle.Primary) && valid) StartMcp(port);
            if (!valid) g.TextWrapped("Enter a port between 1024 and 65535.", dim: true);
        }
        else
        {
            string url = $"http://127.0.0.1:{_mcp.Port}/mcp";
            g.TextWrapped("Running on " + url);
            g.Spacing(4f);
            string command = $"claude mcp add --transport http solcite {url}";
            g.TextWrapped("Connect Claude Code with:", dim: true);
            g.TextWrapped($"{command} --header \"Authorization: Bearer <token>\"");
            if (g.Button("Copy command"))
            {
                _window.ClipboardString = $"{command} --header \"Authorization: Bearer {_mcpToken}\"";
                Say("MCP command copied.");
            }
            g.Spacing(4f);
            if (g.Button("Stop MCP server", 0f, ButtonStyle.Danger)) StopMcp();
        }
        g.EndPopup();
    }

    private IEnumerable<McpTool> McpTools()
    {
        static JsonObject Schema(JsonObject properties, params string[] required) => new()
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray()),
        };
        static JsonObject Str(string description) => new() { ["type"] = "string", ["description"] = description };

        yield return new McpTool("execute_script",
            "Compiles and runs a C# snippet in the editor, on the open scene. The snippet is the body of a method: `scene` (Scene) and " +
            "`print(object)` are in scope, SolciteEngine.Core/Scripting/Utils and OpenTK.Mathematics are imported. " +
            "Returns what was printed plus the returned value, or the compiler errors.",
            Schema(new JsonObject { ["content"] = Str("C# statements, e.g. `scene.Find(\"Cube\").Y = 2; return scene.Roots.Count;`") }, "content"),
            ExecuteScript);

        yield return new McpTool("create_script",
            "Writes Scripts/<name>.cs in the project and compiles the scripts. content is a C# class deriving from Script " +
            "(overwrites an existing file of that name). The class can then be used with attach_component. Returns compiler errors if any.",
            Schema(new JsonObject
            {
                ["name"] = Str("File / script name, a C# identifier such as \"Spin\""),
                ["content"] = Str("C# source, e.g. `public class Spin : Script { public override void OnUpdate(float dt) => Self.RotateY(45f * dt); }`"),
            }, "content", "name"),
            CreateScript);

        yield return new McpTool("compile_game",
            "Does what the Save button does: compiles the scripts, then writes the whole game (every scene) into the project's generated-game folder. Returns the editor's report.",
            Schema(new JsonObject()),
            _ => CompileGame());

        yield return new McpTool("create_object",
            $"Adds an object to the open scene. type: {string.Join(", ", ShapeNames)}, PointLight or SpotLight.",
            Schema(new JsonObject
            {
                ["type"] = Str("Cube, Sphere, Plane, Cylinder, Cone, Capsule, Torus, Puddle, Decal (an image projected onto the surfaces in its box; properties may also set its Texture, NormalMap, Color, Opacity...), SoundZone (an unseen box that echoes or muffles sounds while the camera is in it; its SoundZone component has Place, Amount and Fade), Fire, Smoke, Sparks, Fountain, Snow (particle emitters; change them with set_properties on their ParticleSystem), PointLight or SpotLight"),
                ["name"] = Str("Name of the object (made unique if taken)"),
                ["properties"] = new JsonObject
                {
                    ["type"] = "object",
                    ["description"] = "Optional. Any public property of the object by name: position/rotation(Euler degrees, as [x,y,z]), " +
                        "scale ([x,y,z] or a number), color ([r,g,b(,a)] 0-1 or \"#rrggbb\"), Tag, Enabled, Visible, CastShadow, CastReflection, Opacity, Intensity, Range...",
                },
            }, "type", "name"),
            CreateObject);

        yield return new McpTool("delete_object",
            "Deletes an object (and its children), light or sound from the open scene. name is its name, or a path such as \"Parent/Child\".",
            Schema(new JsonObject { ["name"] = Str("Name or path of the object") }, "name"),
            DeleteObject);

        yield return new McpTool("get_tree",
            "Returns the open scene as JSON: every object (transform, scripts, children), light and sound, and the script types that can be attached.",
            Schema(new JsonObject()),
            _ => GetTree());

        yield return new McpTool("attach_component",
            "Attaches a component to an object: a script class from the project's Scripts folder, a built-in physics component (Rigidbody, HingeJoint, BallJoint, FixedJoint, SpringJoint), a navigation component (NavMeshSurface, NavMeshAgent), an Animator (plays a skinned model's animations; RootMotion makes them move the object; Shapes holds blend shapes, as \"Smile=0.8; Blink=1\"), TwoBoneIK (an arm or leg reaches for the object named Target, or a foot stays on the ground), LookAtIK (a head turns to the object named Target), Foliage (a model with bones sways in the scene's wind), or a PointLight / SpotLight that follows the object.",
            Schema(new JsonObject
            {
                ["type"] = Str("Script class name (see get_tree > scriptTypes), PointLight or SpotLight"),
                ["path"] = Str("Name or path (\"Parent/Child\") of the target object"),
                ["where"] = new JsonObject
                {
                    ["type"] = "string",
                    ["enum"] = new JsonArray("self", "children"),
                    ["description"] = "self (default): only the target object. children: the target and all its descendants.",
                },
            }, "type", "path"),
            AttachComponent);

        static JsonObject Vec(string description) => new()
        {
            ["type"] = "array", ["items"] = new JsonObject { ["type"] = "number" }, ["minItems"] = 3, ["maxItems"] = 3, ["description"] = description,
        };
        static JsonObject Num(string type, string description) => new() { ["type"] = type, ["description"] = description };

        yield return new McpTool("set_properties",
            "Changes the settings of something already in the open scene; nothing changes if any value is wrong. Returns the new values.",
            Schema(new JsonObject
            {
                ["path"] = Str("An object's name or path (\"Parent/Child\"), a point / spot light's name, or \"Volume\" (the scene's post-processing)"),
                ["component"] = Str("For the Volume, which part of it: Saail (real-time indirect light: Enabled, Mode Standard/Advanced, Intensity, Quality Low/Medium/High, Distance, Detail), " +
                    "ToneMapping, or an effect (Bloom, Ssao...). Otherwise optional: set a component of the object instead of the object itself: a script type " +
                    "(Decal, Puddle, Rigidbody, Animator, TwoBoneIK, LookAtIK, your own scripts...), Foliage (Flexibility, Flutter) or Material (Color, Metallic, Roughness, Emissive, Reflection, UvScale...)"),
                ["properties"] = new JsonObject
                {
                    ["type"] = "object",
                    ["description"] = "Settings by name, as in create_object: position / rotation (Euler degrees) / scale as [x,y,z], " +
                        "colours as [r,g,b(,a)] 0-1 or \"#rrggbb\", numbers, true/false, enum names, text...",
                },
            }, "path", "properties"),
            SetProperties);

        yield return new McpTool("set_camera",
            "Moves the editor's camera (the 3D view). Every argument is optional: a missing one keeps its value. Returns where the " +
            "camera ends up; use screenshot to see the view.",
            Schema(new JsonObject
            {
                ["position"] = Vec("Where the camera is, [x,y,z]"),
                ["target"] = Vec("A point to look at, [x,y,z]"),
                ["fov"] = Num("number", "Vertical field of view in degrees (10-120)"),
            }),
            SetCamera);

        yield return new McpTool("focus_object",
            "Points the editor's camera at an object or light so that it fills the view, like the F key.",
            Schema(new JsonObject
            {
                ["name"] = Str("Name or path of the object, or a light's name"),
                ["from"] = Vec("Optional. The direction to look from, e.g. [0,1,1] = from above and in front (+Z). Default: keeps the current viewing direction"),
                ["distance"] = Num("number", "Optional. Distance from the object's centre in metres. Default: from the object's size"),
            }, "name"),
            FocusObject);

        yield return new McpTool("screenshot",
            "Returns a PNG picture of the editor's 3D view: the scene as rendered, without the editor's panels, gizmo hints or the game's UI. " +
            "Optionally moves the camera first (position / target / focus, as set_camera and focus_object do); after a camera move the " +
            "picture is taken once the view has settled, a few frames later.",
            Schema(new JsonObject
            {
                ["ui"] = Num("boolean", "true: the whole editor window as it is shown, panels and game UI included. Default false"),
                ["width"] = Num("integer", "Largest width of the image in pixels (64-1920, default 1024); bigger views are scaled down"),
                ["position"] = Vec("Optional camera position, [x,y,z]"),
                ["target"] = Vec("Optional point to look at, [x,y,z]"),
                ["focus"] = Str("Optional. Name or path of an object to frame first, like focus_object"),
            }),
            null) { RunLater = Screenshot };

        yield return new McpTool("get_logs",
            "Returns the editor's recent log lines, oldest first: errors, warnings, script and shader compile results, what the editor " +
            "reported. Each line starts with its id; the answer ends with the last id, so `since` can ask only for what is new.",
            Schema(new JsonObject
            {
                ["level"] = new JsonObject
                {
                    ["type"] = "string",
                    ["enum"] = new JsonArray("debug", "info", "warn", "error"),
                    ["description"] = "The least severe level to include (default info)",
                },
                ["since"] = Num("integer", "Only the lines after this id"),
                ["contains"] = Str("Only the lines containing this text (any case)"),
                ["limit"] = Num("integer", "At most this many of the most recent matching lines (1-500, default 50)"),
            }),
            GetLogs);

        yield return new McpTool("play",
            "Starts the game in the editor, like the Play button: unsaved scripts are saved and compiled, then they run. " +
            "Use send_input and wait_and_capture to test it, then stop.",
            Schema(new JsonObject()),
            _ => PlayGame());

        yield return new McpTool("stop",
            "Stops the game: the scene goes back to what it was before play, and simulated input is released.",
            Schema(new JsonObject()),
            _ => StopGame());

        static JsonObject List(string description) => new()
        {
            ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = description,
        };
        static JsonObject Pair(string description) => new()
        {
            ["type"] = "array", ["items"] = new JsonObject { ["type"] = "number" }, ["minItems"] = 2, ["maxItems"] = 2, ["description"] = description,
        };

        yield return new McpTool("send_input",
            "While playing, holds keys, mouse buttons and / or controller input for `seconds`, then releases them; scripts see " +
            "it through Game (IsKeyDown, WasKeyPressed, Gamepad...) and key callbacks. Answers after the release. It does not " +
            "click the game UI with the mouse (menus work with the controller's D-pad and A).",
            Schema(new JsonObject
            {
                ["keys"] = List("Key names: \"W\", \"Space\", \"LeftShift\", \"Up\", \"Enter\", \"D1\"..."),
                ["mouse_buttons"] = List("\"Left\", \"Right\" or \"Middle\""),
                ["mouse_position"] = Pair("Where the cursor is, [x,y] in the game view from its top-left corner"),
                ["mouse_move"] = Pair("Mouse movement [dx,dy] (x right, y down), spread over the duration"),
                ["scroll"] = Num("number", "Mouse wheel notches, positive = away from the player"),
                ["gamepad"] = new JsonObject
                {
                    ["type"] = "object",
                    ["description"] = "Controller input of the first player",
                    ["properties"] = new JsonObject
                    {
                        ["buttons"] = List($"{string.Join(", ", Enum.GetNames<GamepadButton>())}"),
                        ["left_stick"] = Pair("[x,y] from -1 to 1, y up"),
                        ["right_stick"] = Pair("[x,y] from -1 to 1, y up"),
                        ["left_trigger"] = Num("number", "0 to 1"),
                        ["right_trigger"] = Num("number", "0 to 1"),
                    },
                },
                ["seconds"] = Num("number", "How long to hold, up to 30. Default 0.1 (a tap)"),
            }),
            null) { RunLater = SendInput };

        yield return new McpTool("wait_and_capture",
            "Waits (the game keeps running if it is playing), then returns where the named objects are, the warnings and errors " +
            "logged meanwhile, and a picture of the view.",
            Schema(new JsonObject
            {
                ["seconds"] = Num("number", "How long to wait, up to 30. Default 1"),
                ["objects"] = List("Names or paths of objects to report"),
                ["screenshot"] = Num("boolean", "Default true"),
                ["ui"] = Num("boolean", "true: the whole editor window, game UI included. Default false"),
                ["width"] = Num("integer", "Largest width of the image in pixels (64-1920, default 1024)"),
            }),
            null) { RunLater = WaitAndCapture };

        yield return new McpTool("describe_type",
            "Lists the settings of a type that set_properties / create_object accept, with their types and the allowed values " +
            "of enums. With path, also their current values on that object or light.",
            Schema(new JsonObject
            {
                ["type"] = Str("GameObject, Material, Foliage, PointLight, SpotLight, a script or component name (Rigidbody...), or a part of the Volume (Saail, Bloom...)"),
                ["path"] = Str("Optional. An object's name or path, or a light's name"),
            }, "type"),
            DescribeType);
    }

    // ---- play / stop / input ---------------------------------------------------------------------

    private const float MaxWaitSeconds = 30f;   // the server gives up on a call after 60 s

    private string PlayGame()
    {
        if (Playing) return "Already playing.";
        string report = Captured(Play);
        return Playing ? report : throw new InvalidOperationException("Play did not start. " + report);
    }

    private string StopGame() => Playing ? Captured(Stop) : "Not playing.";

    private Task<McpReply> SendInput(JsonElement args)
    {
        if (!Playing) throw new InvalidOperationException("Not playing: call play first.");
        float seconds = Math.Clamp(OptFloat(args, "seconds") ?? 0.1f, 0f, MaxWaitSeconds);

        var input = new InputFrame
        {
            Keys = Names<Keys>(args, "keys"),
            MouseButtons = Names<MouseButton>(args, "mouse_buttons"),
            MousePosition = OptVector2(args, "mouse_position"),
            MouseMove = OptVector2(args, "mouse_move") ?? Vector2.Zero,
            Scroll = OptFloat(args, "scroll") ?? 0f,
        };
        if (args.TryGetProperty("gamepad", out var pad) && pad.ValueKind == JsonValueKind.Object)
            input = input with
            {
                UsesGamepad = true,
                Buttons = Names<GamepadButton>(pad, "buttons"),
                LeftStick = OptVector2(pad, "left_stick") ?? Vector2.Zero,
                RightStick = OptVector2(pad, "right_stick") ?? Vector2.Zero,
                LeftTrigger = Math.Clamp(OptFloat(pad, "left_trigger") ?? 0f, 0f, 1f),
                RightTrigger = Math.Clamp(OptFloat(pad, "right_trigger") ?? 0f, 0f, 1f),
            };

        var done = new TaskCompletionSource<McpReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var simulated = _window.Game.Simulated;
        simulated.Hold(input, seconds);
        simulated.After(seconds, () => done.TrySetResult(new McpReply(
            Playing ? FormattableString.Invariant($"Input held for {seconds:0.##} s, then released.") : "The game stopped during the input.")));
        return done.Task;
    }

    private Task<McpReply> WaitAndCapture(JsonElement args)
    {
        float seconds = Math.Clamp(OptFloat(args, "seconds") ?? 1f, 0f, MaxWaitSeconds);
        bool screenshot = OptBool(args, "screenshot") ?? true, ui = OptBool(args, "ui") ?? false;
        int width = Math.Clamp(OptInt(args, "width") ?? 1024, 64, 1920);
        var names = Strings(args, "objects");
        long since = Log.LastId;
        // The window's picture should show the game, not the terminal in front of it: it comes back after the picture
        bool restoreAgents = screenshot && ui && _agentsFront;
        if (restoreAgents) Show(null);

        var done = new TaskCompletionSource<Task<McpReply>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _window.Game.Simulated.After(seconds, () =>
        {
            // On the editor's thread: the scene is read and the picture asked for here
            try
            {
                done.TrySetResult(Observe(names, since, screenshot, ui, width));
                if (restoreAgents) _window.Game.Simulated.After(0.1f, () => { if (!CodeMode) ShowAgents(); });
            }
            catch (Exception e) { done.TrySetException(e); }
        });
        return done.Task.Unwrap();
    }

    private Task<McpReply> Observe(IReadOnlyList<string> names, long since, bool screenshot, bool ui, int width)
    {
        var text = new StringBuilder().AppendLine(Playing ? "Playing." : "Not playing.");
        foreach (var name in names)
            text.AppendLine(FindObject(name) is { } obj
                ? $"{name}: at {Fmt(obj.WorldPosition)}{(obj.Enabled ? "" : ", disabled")}"
                : $"{name}: not in the scene");

        var problems = Log.Recent(20, since, Log.Severity("warn"), null);
        if (problems.Count == 0) text.AppendLine("No new warnings or errors.");
        foreach (var e in problems) text.Append(e.Level).Append(": ").AppendLine(e.Message);

        string report = text.ToString().TrimEnd();
        if (!screenshot) return Task.FromResult(new McpReply(report));
        return _window.CaptureAsync(ui, 1, width).ContinueWith(t => new McpReply(report, t.Result.Png), TaskScheduler.Default);
    }

    private static Vector2? OptVector2(JsonElement args, string key)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        return (Vector2)Convert(v, typeof(Vector2), key);
    }

    private static List<string> Strings(JsonElement args, string key)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null) return new();
        if (v.ValueKind != JsonValueKind.Array || v.EnumerateArray().Any(e => e.ValueKind != JsonValueKind.String))
            throw new ArgumentException($"'{key}' must be a list of names.");
        return v.EnumerateArray().Select(e => e.GetString()!).ToList();
    }

    private static List<T> Names<T>(JsonElement args, string key) where T : struct, Enum =>
        Strings(args, key).Select(name => Enum.GetNames<T>().Contains(name, StringComparer.OrdinalIgnoreCase)
            ? Enum.Parse<T>(name, ignoreCase: true)
            : throw new ArgumentException($"Unknown value '{name}' in '{key}'.")).ToList();

    // ---- describe_type ---------------------------------------------------------------------------

    private string DescribeType(JsonElement args)
    {
        string name = Arg(args, "type");
        string? path = OptString(args, "path");
        bool Is(string other) => name.Equals(other, StringComparison.OrdinalIgnoreCase);

        var post = _window.Renderer.Post;
        object? instance = post.Find(name);
        Type? type = instance?.GetType()
            ?? new[] { typeof(GameObject), typeof(Material), typeof(FoliageSway), typeof(PointLight), typeof(SpotLight) }.FirstOrDefault(t => Is(t.Name))
            ?? (Is("Foliage") ? typeof(FoliageSway) : null)
            ?? Scripts.AllTypes.Concat(ScriptWorkspace.BuiltInTypes).FirstOrDefault(t => Is(t.Name));
        if (type == null)
            throw new ArgumentException($"Unknown type '{name}'. Use GameObject, Material, Foliage, PointLight, SpotLight, " +
                $"{string.Join(", ", Scripts.AllTypes.Select(t => t.Name))}, or a part of the Volume: {string.Join(", ", post.KnownNames())}.");

        if (path != null && instance == null)
        {
            if (FindObject(path) is { } obj)
                instance = type == typeof(GameObject) ? obj
                    : type == typeof(Material) ? obj.Material
                    : type == typeof(FoliageSway) ? obj.Foliage
                    : obj.Scripts.FirstOrDefault(s => s.GetType() == type);
            else
                instance = (object?)Scene.PointLights.FirstOrDefault(l => l.Name == path) ?? Scene.SpotLights.FirstOrDefault(l => l.Name == path);
            if (instance == null || !type.IsInstanceOfType(instance)) throw new ArgumentException($"No {type.Name} at '{path}'.");
        }
        return SettingsOf(type, instance).ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>The settable properties and fields of <paramref name="type"/>, as set_properties accepts them.</summary>
    private static JsonObject SettingsOf(Type type, object? instance)
    {
        var flags = BindingFlags.Public | BindingFlags.Instance;
        var members = type.GetProperties(flags)
            .Where(p => p.SetMethod is { IsPublic: true } && p.GetIndexParameters().Length == 0)
            .Select(p => (p.Name, Type: p.PropertyType, Read: (Func<object, object?>)p.GetValue))
            .Concat(type.GetFields(flags).Where(f => !f.IsInitOnly).Select(f => (f.Name, Type: f.FieldType, Read: (Func<object, object?>)f.GetValue)));

        var list = new JsonArray();
        foreach (var member in members.OrderBy(m => m.Name, StringComparer.Ordinal))
        {
            var t = member.Type;
            if (!(t.IsEnum || t == typeof(bool) || t == typeof(int) || t == typeof(float) || t == typeof(string) ||
                  t == typeof(Vector2) || t == typeof(Vector3) || t == typeof(Vector4) || t == typeof(Color4))) continue;

            bool euler = type == typeof(GameObject) && member.Name == "EulerAngles";
            var entry = new JsonObject { ["name"] = euler ? "Rotation" : member.Name, ["type"] = t.Name };
            if (t.IsEnum) entry["values"] = new JsonArray(Enum.GetNames(t).Select(n => (JsonNode)n).ToArray());
            if (instance != null) entry["current"] = Describe(member.Read(instance));
            list.Add(entry);
        }
        return new JsonObject { ["type"] = type.Name, ["settings"] = list };
    }

    // ---- compile_game / create_script ------------------------------------------------------------

    /// <summary>Runs an editor action and returns what it said, failing if it reported an error.</summary>
    private string Captured(Action action)
    {
        var lines = _capture = new List<string>();
        try { action(); }
        finally { _capture = null; }
        string text = string.Join("\n", lines);
        if (lines.Any(l => l.StartsWith("ERROR: "))) throw new InvalidOperationException(text);
        return text.Length > 0 ? text : "OK";
    }

    private string CompileGame() => Captured(Compile);

    private string CreateScript(JsonElement args)
    {
        string name = Arg(args, "name");
        string content = Arg(args, "content");
        if (Paths == null) throw new InvalidOperationException("No project is open.");
        if (Playing) throw new InvalidOperationException("Stop playing before changing scripts.");
        if (name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) name = name[..^3];
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"^[A-Za-z_][A-Za-z0-9_]*$"))
            throw new ArgumentException("name must be a C# identifier (letters, digits, underscore), e.g. \"Spin\".");

        Directory.CreateDirectory(Paths.Scripts);
        // A script of that name stays where it is (a scene's folder, or the shared one)
        string file = Scripts.Files.FirstOrDefault(f => string.Equals(Path.GetFileName(f), name + ".cs", StringComparison.OrdinalIgnoreCase))
                      ?? Path.Combine(Paths.Scripts, name + ".cs");
        bool existed = File.Exists(file);
        File.WriteAllText(file, content);
        string report = Captured(() => CompileScripts(announceSuccess: true));
        return $"{(existed ? "Overwrote" : "Created")} {name}.cs. {report}";
    }

    // ---- execute_script --------------------------------------------------------------------------

    private string ExecuteScript(JsonElement args)
    {
        string content = Arg(args, "content");
        const string header =
            "using SolciteEngine.Core; using SolciteEngine.Scripting; using SolciteEngine.Utils; using OpenTK.Mathematics;\n" +
            "public static class __McpScript { public static object? Run(Scene scene, Action<object?> print) {\n#line 1 \"<script>\"\n";
        string source = header + content + "\n#line hidden\n return null; } }";

        var result = _mcpCompiler.Compile(new[] { ("<script>", source) });
        if (!result.Success) throw new InvalidOperationException("Compilation failed:\n" + string.Join("\n", result.Errors));

        var output = new StringBuilder();
        var run = result.Assembly!.GetType("__McpScript")!.GetMethod("Run")!;
        object? value;
        try
        {
            value = run.Invoke(null, new object[] { Scene, (Action<object?>)(o => output.AppendLine(o?.ToString())) });
        }
        catch (TargetInvocationException e) when (e.InnerException != null)
        {
            throw new InvalidOperationException($"{e.InnerException.GetType().Name}: {e.InnerException.Message}" +
                (output.Length > 0 ? "\nOutput before the error:\n" + output : ""));
        }
        if (value != null) output.AppendLine("=> " + value);
        return output.Length > 0 ? output.ToString().TrimEnd() : "OK";
    }

    // ---- create_object ---------------------------------------------------------------------------

    private string CreateObject(JsonElement args)
    {
        string type = Arg(args, "type");
        string name = Arg(args, "name");
        args.TryGetProperty("properties", out var properties);
        if (Playing) throw new InvalidOperationException("Stop playing before changing the scene.");

        if (type.Equals("PointLight", StringComparison.OrdinalIgnoreCase))
        {
            var light = new PointLight(Vector3.Zero, Color4.White, 3f, 12f) { Name = UniqueLightName(name) };
            ApplyProperties(light, properties);
            Scene.AddLight(light);
            return $"Created point light '{light.Name}'.";
        }
        if (type.Equals("SpotLight", StringComparison.OrdinalIgnoreCase))
        {
            var light = new SpotLight(new Vector3(0f, 3f, 0f), -Vector3.UnitY) { Name = UniqueLightName(name), Intensity = 4f, Range = 25f };
            ApplyProperties(light, properties);
            Scene.AddLight(light);
            return $"Created spot light '{light.Name}'.";
        }

        Mesh mesh = ShapeNames.FirstOrDefault(s => s.Equals(type, StringComparison.OrdinalIgnoreCase)) switch
        {
            "Cube" => Utils.Primitives.Cube(1f),
            "Sphere" => Utils.Primitives.Sphere(0.5f, 32),
            "Plane" => Utils.Primitives.Plane(4f, 4f, 1),
            "Cylinder" => Utils.Primitives.Cylinder(0.5f, 1f, 32),
            "Cone" => Utils.Primitives.Cone(0.5f, 1f, 32),
            "Capsule" => Utils.Primitives.Capsule(0.35f, 1.5f, 24),
            "Torus" => Utils.Primitives.Torus(0.6f, 0.2f, 40, 20),
            "Puddle" => Utils.Primitives.Cylinder(1f, 0.1f, 32),
            "Decal" or "SoundZone" => Utils.Primitives.Cube(1f),
            "Fire" or "Smoke" or "Sparks" or "Fountain" or "Snow" => Utils.Primitives.Cube(0.25f),
            _ => throw new ArgumentException($"Unknown type '{type}'. Use {string.Join(", ", ShapeNames)}, PointLight or SpotLight."),
        };
        var obj = new GameObject(mesh, Vector3.Zero) { Name = ModelImporter.UniqueName(Scene, name) };
        if (type.Equals("Puddle", StringComparison.OrdinalIgnoreCase)) MakePuddle(obj);
        if (type.Equals("Decal", StringComparison.OrdinalIgnoreCase)) MakeDecal(obj);
        if (type.Equals("SoundZone", StringComparison.OrdinalIgnoreCase)) MakeSoundZone(obj);
        if (Enum.TryParse<Scripting.ParticlePreset>(type, ignoreCase: true, out var preset) && !int.TryParse(type, out _)) Scripting.ParticleSystem.Setup(obj, preset);
        try
        {
            if (obj.GetScript<Scripting.Decal>() is { } decal && properties.ValueKind == JsonValueKind.Object)
            {
                // A decal's own settings (texture, color, opacity...) go to its component, the rest to the object
                var own = new JsonObject();
                var forDecal = new JsonObject();
                foreach (var entry in properties.EnumerateObject())
                {
                    bool decalField = typeof(Scripting.Decal).GetField(entry.Name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase) != null;
                    (decalField ? forDecal : own)[entry.Name] = JsonNode.Parse(entry.Value.GetRawText());
                }
                ApplyProperties(obj, JsonSerializer.SerializeToElement(own));
                ApplyProperties(decal, JsonSerializer.SerializeToElement(forDecal));
            }
            else ApplyProperties(obj, properties);
        }
        catch { obj.Destroy(); throw; }
        Scene.Add(obj);
        return $"Created {type} '{obj.Name}' at {Fmt(obj.Position)}.";
    }

    private string UniqueLightName(string name)
    {
        string unique = name;
        for (int i = 2; Scene.PointLights.Any(l => l.Name == unique) || Scene.SpotLights.Any(l => l.Name == unique); i++) unique = $"{name} {i}";
        return unique;
    }

    // ---- delete_object ---------------------------------------------------------------------------

    private string DeleteObject(JsonElement args)
    {
        string name = Arg(args, "name");
        if (Playing) throw new InvalidOperationException("Stop playing before changing the scene.");

        if (FindObject(name) is { } obj)
        {
            if (Scene.Terrains.Any(t => t.Object == obj)) throw new InvalidOperationException("Terrains cannot be deleted from here.");
            if (Selected == obj) Selected = null;
            DeleteFromScene(obj);
            return $"Deleted '{obj.Name}'.";
        }
        if (Scene.PointLights.FirstOrDefault(l => l.Name == name) is { } point) { Scene.PointLights.Remove(point); return $"Deleted point light '{name}'."; }
        if (Scene.SpotLights.FirstOrDefault(l => l.Name == name) is { } spot) { Scene.SpotLights.Remove(spot); return $"Deleted spot light '{name}'."; }
        if (Scene.FindSound(name) is { } sound) { Scene.Remove(sound); return $"Deleted sound '{name}'."; }
        throw new ArgumentException($"Nothing named '{name}' in the scene (see get_tree).");
    }

    // ---- get_tree --------------------------------------------------------------------------------

    private string GetTree()
    {
        static JsonArray Vec(Vector3 v) => new(Math.Round(v.X, 3), Math.Round(v.Y, 3), Math.Round(v.Z, 3));

        JsonObject Node(GameObject o)
        {
            var node = new JsonObject
            {
                ["name"] = o.Name,
                ["position"] = Vec(o.Position),
                ["rotation"] = Vec(o.EulerAngles),
                ["scale"] = Vec(o.Scale),
                ["enabled"] = o.Enabled,
            };
            if (o.Tag.Length > 0) node["tag"] = o.Tag;
            if (o.Foliage != null) node["foliage"] = true;
            if (o.Scripts.Count > 0) node["scripts"] = new JsonArray(o.Scripts.Select(s => (JsonNode)s.GetType().Name).ToArray());
            var children = o.Children.Where(c => !c.EditorOnly).Select(Node).ToArray();
            if (children.Length > 0) node["children"] = new JsonArray(children);
            return node;
        }

        var tree = new JsonObject
        {
            ["scene"] = Scene.Name,
            ["playing"] = Playing,
            ["objects"] = new JsonArray(Scene.Roots.Where(o => !o.EditorOnly).Select(o => (JsonNode)Node(o)).ToArray()),
            ["pointLights"] = new JsonArray(Scene.PointLights.Select(l => (JsonNode)new JsonObject { ["name"] = l.Name, ["position"] = Vec(l.Position) }).ToArray()),
            ["spotLights"] = new JsonArray(Scene.SpotLights.Select(l => (JsonNode)new JsonObject { ["name"] = l.Name, ["position"] = Vec(l.Position) }).ToArray()),
            ["scriptTypes"] = new JsonArray(Scripts.AllTypes.Select(t => (JsonNode)t.Name).ToArray()),
        };
        return tree.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    // ---- attach_component ------------------------------------------------------------------------

    private string AttachComponent(JsonElement args)
    {
        string type = Arg(args, "type");
        string path = Arg(args, "path");
        string where = args.TryGetProperty("where", out var w) && w.ValueKind == JsonValueKind.String ? w.GetString()! : "self";
        if (Playing) throw new InvalidOperationException("Stop playing before changing the scene.");

        var target = FindObject(path) ?? throw new ArgumentException($"No object '{path}' (see get_tree).");
        var targets = where switch
        {
            "self" => new List<GameObject> { target },
            "children" => new[] { target }.Concat(Descendants(target)).ToList(),
            _ => throw new ArgumentException("where must be 'self' or 'children'."),
        };

        if (type.Equals("Foliage", StringComparison.OrdinalIgnoreCase))
        {
            var swaying = targets.Where(t => t.Model.CanSway).ToList();
            if (swaying.Count == 0) throw new ArgumentException($"Foliage needs a model with bones; '{target.Name}' has none.");
            foreach (var t in swaying) t.Foliage ??= new FoliageSway();
            return $"Turned on Foliage (sway in the wind) for {swaying.Count} object(s).";
        }

        if (type.Equals("PointLight", StringComparison.OrdinalIgnoreCase) || type.Equals("SpotLight", StringComparison.OrdinalIgnoreCase))
        {
            bool point = type.StartsWith("Point", StringComparison.OrdinalIgnoreCase);
            foreach (var t in targets)
            {
                if (point)
                {
                    var light = new PointLight(t.WorldPosition, Color4.White, 3f, 12f) { Name = UniqueLightName($"{t.Name} Light") };
                    Scene.AddLight(light);
                    light.AttachTo(t);
                }
                else
                {
                    var light = new SpotLight(t.WorldPosition + Vector3.UnitY, -Vector3.UnitY) { Name = UniqueLightName($"{t.Name} Light"), Intensity = 4f, Range = 25f };
                    Scene.AddLight(light);
                    light.AttachTo(t);
                }
            }
            return $"Attached a {type} to {targets.Count} object(s).";
        }

        var scriptType = Scripts.Types.FirstOrDefault(s => s.Name.Equals(type, StringComparison.OrdinalIgnoreCase))
            ?? ScriptWorkspace.BuiltInTypes.FirstOrDefault(s => s.Name.Equals(type, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Unknown component '{type}'. Script types: {string.Join(", ", Scripts.AllTypes.Select(s => s.Name))}; or PointLight / SpotLight.");
        foreach (var t in targets) t.AddScript(scriptType);
        return $"Attached script {scriptType.Name} to {targets.Count} object(s).";
    }

    // ---- set_properties --------------------------------------------------------------------------

    private string SetProperties(JsonElement args)
    {
        string path = Arg(args, "path");
        string? component = OptString(args, "component");
        if (!args.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Missing argument 'properties' (an object of settings by name).");

        object target;
        string what;
        Action? commit = null;
        if (FindObject(path) is { } obj)
        {
            if (component == null)
            {
                target = obj;
                what = $"'{obj.Name}'";
            }
            else if (component.Equals("Material", StringComparison.OrdinalIgnoreCase))
            {
                target = obj.Material;
                what = $"the material of '{obj.Name}'";
            }
            else if (component.Equals("Foliage", StringComparison.OrdinalIgnoreCase))
            {
                if (!obj.Model.CanSway) throw new ArgumentException($"Foliage needs a model with bones; '{obj.Name}' has none.");
                var sway = obj.Foliage ?? new FoliageSway();
                target = sway;
                what = $"the foliage of '{obj.Name}'";
                commit = () => obj.Foliage = sway;
            }
            else
            {
                target = obj.Scripts.FirstOrDefault(s => s.GetType().Name.Equals(component, StringComparison.OrdinalIgnoreCase))
                    ?? throw new ArgumentException($"'{obj.Name}' has no {component} component. " +
                        (obj.Scripts.Count > 0 ? $"It has: {string.Join(", ", obj.Scripts.Select(s => s.GetType().Name))}, " : "It has no scripts; ") +
                        "and every object has a Material.");
                what = $"the {target.GetType().Name} of '{obj.Name}'";
            }
        }
        else if (component == null && (Scene.PointLights.FirstOrDefault(l => l.Name == path) ?? (object?)Scene.SpotLights.FirstOrDefault(l => l.Name == path)) is { } light)
        {
            target = light;
            what = $"{(light is PointLight ? "point" : "spot")} light '{path}'";
        }
        else if (path.Equals("Volume", StringComparison.OrdinalIgnoreCase))
        {
            var post = _window.Renderer.Post;
            target = (component == null ? null : post.Find(component)) ?? throw new ArgumentException(
                $"The Volume needs one of these as component: {string.Join(", ", post.KnownNames())}.");
            what = $"{component} of the Volume";
        }
        else throw new ArgumentException($"Nothing named '{path}' in the scene (see get_tree).");

        ApplyProperties(target, properties, apply: false);   // every value checked first: all or nothing
        ApplyProperties(target, properties);
        commit?.Invoke();
        var values = properties.EnumerateObject().Select(e => $"{e.Name} = {Describe(ReadMember(target, e.Name))}");
        return $"Set on {what}: {string.Join(", ", values)}." + (Playing ? " (Playing: changes made now are lost on Stop.)" : "");
    }

    // ---- set_camera / focus_object ---------------------------------------------------------------

    private string SetCamera(JsonElement args)
    {
        var camera = _window.Camera;
        var position = OptVector3(args, "position") ?? camera.Position;
        var target = OptVector3(args, "target");
        float? fov = OptFloat(args, "fov");
        if (target is { } t && (t - position).LengthSquared < 1e-8f) throw new ArgumentException("target must not be the camera's own position.");

        camera.Position = position;
        if (target is { } look) camera.LookAt(look);
        if (fov is { } f) camera.Fov = Math.Clamp(f, 10f, 120f);
        return CameraReport();
    }

    private string FocusObject(JsonElement args)
    {
        FocusOn(Arg(args, "name"), OptVector3(args, "from"), OptFloat(args, "distance"));
        return CameraReport();
    }

    /// <summary>Puts the camera <paramref name="distance"/> (default: from the size) away from the thing named, looking at its centre.</summary>
    private void FocusOn(string name, Vector3? from, float? distance)
    {
        Vector3 center;
        float radius;
        if (FindObject(name) is { } obj)
        {
            center = obj.Bounds.Center;
            radius = MathF.Max(obj.BoundingSphere.Radius, 0.5f);
        }
        else if (Scene.PointLights.FirstOrDefault(l => l.Name == name) is { } point)
        {
            center = point.Position;
            radius = 1f;
        }
        else if (Scene.SpotLights.FirstOrDefault(l => l.Name == name) is { } spot)
        {
            center = spot.Position;
            radius = 1f;
        }
        else throw new ArgumentException($"Nothing named '{name}' in the scene (see get_tree).");

        var camera = _window.Camera;
        var back = from is { } f && f.LengthSquared > 1e-8f ? Vector3.Normalize(f) : -camera.Front;   // from the object towards the camera
        float d = distance is > 0f ? distance.Value : MathF.Max(radius * 2.8f, 3f);
        camera.Position = center + back * d;
        camera.LookAt(center);
    }

    private string CameraReport()
    {
        var c = _window.Camera;
        return $"Camera at {Fmt(c.Position)}, looking along {Fmt(c.Front)}, field of view {c.Fov:0.#}°." +
               (Playing ? " (Playing: the game's camera script may move it.)" : "");
    }

    // ---- screenshot ------------------------------------------------------------------------------

    private async Task<McpReply> Screenshot(JsonElement args)
    {
        bool ui = OptBool(args, "ui") ?? false;
        int width = Math.Clamp(OptInt(args, "width") ?? 1024, 64, 1920);
        var camera = _window.Camera;
        var before = (camera.Position, camera.Front, camera.Fov);

        if (OptString(args, "focus") is { } focus) FocusOn(focus, null, null);
        if (args.TryGetProperty("position", out _) || args.TryGetProperty("target", out _)) SetCamera(args);
        bool moved = (camera.Position, camera.Front, camera.Fov) != before;
        string report = CameraReport();   // read here, on the editor's thread

        // After a move, let temporal effects (TAA, motion blur) catch up before the picture is taken
        var capture = await _window.CaptureAsync(ui, moved ? 8 : 1, width);
        return new McpReply($"{capture.Width}x{capture.Height} picture of the {(ui ? "editor window" : "3D view")}. {report}", capture.Png);
    }

    // ---- get_logs --------------------------------------------------------------------------------

    private static string GetLogs(JsonElement args)
    {
        string level = OptString(args, "level") ?? "info";
        int severity = Log.Severity(level);
        if (severity < 0) throw new ArgumentException("level must be debug, info, warn or error.");
        int limit = Math.Clamp(OptInt(args, "limit") ?? 50, 1, 500);
        long since = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("since", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : 0;

        var lines = Log.Recent(limit, since, severity, OptString(args, "contains"));
        var text = new StringBuilder();
        foreach (var e in lines) text.Append('#').Append(e.Id).Append(' ').Append(e.Time.ToString("HH:mm:ss.fff")).Append(' ').Append(e.Level).Append(": ").AppendLine(e.Message);
        if (lines.Count == 0) text.AppendLine("(no matching lines)");
        text.Append("last id: ").Append(Log.LastId);
        return text.ToString();
    }

    // ---- helpers ---------------------------------------------------------------------------------

    private static string? OptString(JsonElement args, string key) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    private static bool? OptBool(JsonElement args, string key) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    private static float? OptFloat(JsonElement args, string key)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        return v.ValueKind == JsonValueKind.Number ? v.GetSingle() : throw new ArgumentException($"'{key}' must be a number.");
    }

    private static int? OptInt(JsonElement args, string key) => OptFloat(args, key) is { } f ? (int)MathF.Round(f) : null;

    private static Vector3? OptVector3(JsonElement args, string key)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        return (Vector3)Convert(v, typeof(Vector3), key);
    }

    /// <summary>The current value of a property or field set by name (as <see cref="ApplyProperties"/> finds it).</summary>
    private static object? ReadMember(object target, string name)
    {
        var (property, field) = Member(target, name);
        return property != null ? property.GetValue(target) : field?.GetValue(target);
    }

    /// <summary>A value as the tools write it back: numbers with a dot whatever the PC's language, vectors and colours as [..].</summary>
    private static string Describe(object? value) => value switch
    {
        null => "null",
        float f => FormattableString.Invariant($"{f:0.###}"),
        Vector2 v => FormattableString.Invariant($"[{v.X:0.###}, {v.Y:0.###}]"),
        Vector3 v => FormattableString.Invariant($"[{v.X:0.###}, {v.Y:0.###}, {v.Z:0.###}]"),
        Vector4 v => FormattableString.Invariant($"[{v.X:0.###}, {v.Y:0.###}, {v.Z:0.###}, {v.W:0.###}]"),
        Color4 c => FormattableString.Invariant($"[{c.R:0.###}, {c.G:0.###}, {c.B:0.###}, {c.A:0.###}]"),
        string s => $"\"{s}\"",
        bool b => b ? "true" : "false",
        IFormattable x => x.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };

    private static string Arg(JsonElement args, string key) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s
            ? s
            : throw new ArgumentException($"Missing argument '{key}'.");

    private static string Fmt(Vector3 v) => FormattableString.Invariant($"({v.X:0.##}, {v.Y:0.##}, {v.Z:0.##})");

    private static IEnumerable<GameObject> Descendants(GameObject o) => o.Children.Where(c => !c.EditorOnly).SelectMany(c => new[] { c }.Concat(Descendants(c)));

    /// <summary>An object by name (anywhere in the scene) or by path ("Parent/Child").</summary>
    private GameObject? FindObject(string path)
    {
        if (!path.Contains('/')) return Scene.Traverse().FirstOrDefault(o => !o.EditorOnly && o.Name == path);

        GameObject? current = null;
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidates = current == null ? Scene.Roots : current.Children;
            current = candidates.FirstOrDefault(o => !o.EditorOnly && o.Name == part);
            if (current == null) return null;
        }
        return current;
    }

    /// <summary>
    /// Sets public properties/fields by name (case-insensitive) from a JSON object. With <paramref name="apply"/> false it
    /// only checks that every name exists and every value converts (throwing like a real run would), changing nothing.
    /// </summary>
    private static void ApplyProperties(object target, JsonElement properties, bool apply = true)
    {
        if (properties.ValueKind != JsonValueKind.Object) return;
        foreach (var entry in properties.EnumerateObject())
        {
            var (property, field) = Member(target, entry.Name);
            var type = property?.PropertyType ?? field?.FieldType;
            if (type == null || (property != null && !property.CanWrite) || field is { IsInitOnly: true })
                throw new ArgumentException($"'{entry.Name}' is not a settable property of {target.GetType().Name}.");

            object value = Convert(entry.Value, type, entry.Name);
            if (!apply) continue;
            if (property != null) property.SetValue(target, value); else field!.SetValue(target, value);
        }
    }

    /// <summary>The public property or field <paramref name="name"/> (any case) of the target; "rotation" of an object means its Euler angles in degrees.</summary>
    private static (PropertyInfo? property, FieldInfo? field) Member(object target, string name)
    {
        var flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase;
        string key = target is GameObject && name.Equals("rotation", StringComparison.OrdinalIgnoreCase) ? "EulerAngles" : name;
        var property = target.GetType().GetProperty(key, flags);
        return (property, property == null ? target.GetType().GetField(key, flags) : null);
    }

    private static object Convert(JsonElement v, Type type, string key)
    {
        try
        {
            if (type == typeof(bool)) return v.GetBoolean();
            if (type == typeof(int)) return v.GetInt32();
            if (type == typeof(float)) return v.GetSingle();
            if (type == typeof(string)) return v.GetString() ?? "";
            if (type.IsEnum) return Enum.Parse(type, v.GetString()!, ignoreCase: true);
            if (type == typeof(Vector3))
            {
                if (v.ValueKind == JsonValueKind.Number) return new Vector3(v.GetSingle());
                var a = v.EnumerateArray().Select(e => e.GetSingle()).ToArray();
                if (a.Length == 3) return new Vector3(a[0], a[1], a[2]);
            }
            else if (type == typeof(Vector2) || type == typeof(Vector4))
            {
                int size = type == typeof(Vector2) ? 2 : 4;
                var a = v.ValueKind == JsonValueKind.Number ? Enumerable.Repeat(v.GetSingle(), size).ToArray() : v.EnumerateArray().Select(e => e.GetSingle()).ToArray();
                if (a.Length == size) return size == 2 ? new Vector2(a[0], a[1]) : new Vector4(a[0], a[1], a[2], a[3]);
            }
            else if (type == typeof(Color4))
            {
                if (v.ValueKind == JsonValueKind.String)
                {
                    string hex = v.GetString()!.TrimStart('#');
                    if (hex.Length == 6) return new Color4(System.Convert.ToByte(hex[..2], 16), System.Convert.ToByte(hex[2..4], 16), System.Convert.ToByte(hex[4..], 16), 255);
                }
                else
                {
                    var a = v.EnumerateArray().Select(e => e.GetSingle()).ToArray();
                    if (a.Length is 3 or 4) return new Color4(a[0], a[1], a[2], a.Length == 4 ? a[3] : 1f);
                }
            }
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or ArgumentException)
        {
            // fall through to the message below
        }
        throw new ArgumentException($"Bad value for '{key}': expected {type.Name} (vectors as [x,y,z] or [x,y], colours as [r,g,b,a] or \"#rrggbb\").");
    }
}
