using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SolciteEngine.Core;
using SolciteEngine.Player.Data;
using SolciteEngine.UI;
using SolciteEngine.Utils;

namespace SolciteEngine.Scripting;

/// <summary>
/// The game's <see cref="InputAction"/>s: made in the editor's Input window or with <see cref="Add(string, InputBinding[])"/>, and
/// rebound by the player, whose choices are kept beside the saves.
/// </summary>
/// <example>
/// <code>
/// Game.Inputs.Add("Fire", MouseButton.Left, GamepadButton.RightTrigger);
/// Game.Inputs.ShowMenu();   // lets the player choose the keys
/// </code>
/// </example>
public sealed class InputActions
{
    private const int FormatVersion = 1;

    /// <summary>Seconds without an answer after which listening gives up (a player with only a controller has no Escape key).</summary>
    private const float ListenSeconds = 6f;

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private sealed record Listening(InputAction Action, InputPart Part, InputDevice Device, Action<bool>? Done)
    {
        public float SecondsLeft = ListenSeconds;
    }

    private readonly Game? _game;
    private readonly HashSet<string> _unknown = new();
    private readonly List<InputAction> _actions = new();
    private JsonObject _project;
    private JsonObject _player = new();   // action name -> its bindings, also of actions that are not there (yet)
    private Listening? _listening;
    private InputBinding _captured;
    private RebindMenu? _menu;
    private (bool ShowCursor, bool Locked) _cursorBefore;

    internal InputActions(IInputReader reader, Game? game = null)
    {
        Reader = reader;
        _game = game;
        _project = Defaults();
        Build();
    }

    internal IInputReader Reader { get; }

    /// <summary>Every action, in the order of the Input window.</summary>
    public IReadOnlyList<InputAction> All => _actions;

    /// <summary>The bindings changed: time to write the keys on screen again.</summary>
    public event Action? Changed;

    /// <summary>The player is choosing a key, or has not let go of it yet: it must not also make them jump.</summary>
    internal bool Resting => IsListening || _captured.IsSet;

    /// <summary>True while it waits for the player to press something (see <see cref="Listen"/>).</summary>
    public bool IsListening => _listening != null;

    /// <summary>The action called <paramref name="name"/>, or null.</summary>
    public InputAction? Find(string name)
    {
        foreach (var action in _actions)
            if (action.Name == name) return action;
        return null;
    }

    /// <summary>The action, or one that always rests: a wrong name is a warning, not a crash.</summary>
    internal InputAction Get(string name)
    {
        if (Find(name) is { } action) return action;
        if (_unknown.Add(name)) Log.Warn($"There is no input action '{name}': add it in the editor's Input window.");
        return new InputAction(this, name, InputActionKind.Button, Array.Empty<InputSlot>());
    }

    // ---- from code -------------------------------------------------------------------------------

    /// <summary>
    /// Adds a button action: <c>Game.Inputs.Add("Fire", MouseButton.Left, GamepadButton.RightTrigger)</c>. If there is already
    /// one with that name it stays as it is, so this can be in an OnStart.
    /// </summary>
    public InputAction Add(string name, params InputBinding[] bindings) =>
        Add(name, InputActionKind.Button, bindings.Select(b => new InputSlot(InputPart.Main, b)).ToArray());

    /// <summary>Adds an action of any kind, with the part each binding works. One with that name stays as it is.</summary>
    /// <example>
    /// <code>
    /// Game.Inputs.Add("Steer", InputActionKind.Axis,
    ///     new InputSlot(InputPart.Negative, Keys.Left), new InputSlot(InputPart.Positive, Keys.Right), new InputSlot(InputPart.Main, InputStick.LeftX));
    /// </code>
    /// </example>
    public InputAction Add(string name, InputActionKind kind, params InputSlot[] bindings)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("An input action needs a name.", nameof(name));
        if (Find(name) is { } known) return known;
        var action = new InputAction(this, name, kind, bindings);
        ApplyPlayer(action);
        _actions.Add(action);
        Changed?.Invoke();
        return action;
    }

    // ---- the player's choices --------------------------------------------------------------------

    /// <summary>
    /// Gives one part of an action another key or button, in place of those it had on the same device, and keeps it for the
    /// next time the game runs. False if it cannot be used there (a stick for a button).
    /// </summary>
    public bool Rebind(string action, InputBinding binding, InputPart part = InputPart.Main)
    {
        if (Find(action) is not { } found || !binding.Fits(found.Kind, part)) return false;
        var slots = found.Bindings.ToList();
        int at = slots.FindIndex(s => s.Part == part && s.Binding.Device == binding.Device);
        slots.RemoveAll(s => s.Part == part && s.Binding.Device == binding.Device);
        slots.Insert(at < 0 ? slots.Count : at, new InputSlot(part, binding));
        found.Use(slots);
        if (found.IsRebound) _player[found.Name] = Write(found.Bindings);
        else _player.Remove(found.Name);
        SavePlayer();
        Changed?.Invoke();
        return true;
    }

    /// <summary>Gives every action the project's bindings again.</summary>
    public void ResetBindings()
    {
        _player = new JsonObject();
        foreach (var action in _actions) action.Use(action.Project);
        SavePlayer();
        Changed?.Invoke();
    }

    /// <summary>True if the player changed any binding.</summary>
    public bool HasPlayerBindings => _player.Count > 0;

    /// <summary>
    /// Waits for the player to press something, and binds it. Until then every action rests. Escape, or six seconds without an
    /// answer, gives up. <paramref name="done"/> is told if something was bound. <see cref="ShowMenu"/> does all this for you.
    /// </summary>
    public void Listen(string action, InputDevice device, InputPart part = InputPart.Main, Action<bool>? done = null)
    {
        if (Find(action) is not { } found || !CanListen(found.Kind, device, part)) { done?.Invoke(false); return; }
        var before = _listening;
        _listening = new Listening(found, part, device, done);
        before?.Done?.Invoke(false);
        Changed?.Invoke();
    }

    /// <summary>Keys cannot be the stick of an action.</summary>
    internal static bool CanListen(InputActionKind kind, InputDevice device, InputPart part) =>
        InputAction.PartsOf(kind).Contains(part) && (device == InputDevice.Gamepad || kind == InputActionKind.Button || part != InputPart.Main);

    /// <summary>Once per frame, before anything reads the actions.</summary>
    internal void Update(float seconds)
    {
        if (_captured.IsSet && !_captured.IsDown(Reader) && !_captured.WasReleased(Reader))
        {
            _captured = default;
            Changed?.Invoke();
        }
        if (_listening is not { } wait) return;
        var pressed = InputBinding.Pressed(Reader, wait.Device, wait.Action.Kind, wait.Part);
        wait.SecondsLeft -= seconds;
        bool cancelled = Reader.WasKeyPressed(Keys.Escape);
        if (!pressed.IsSet && !cancelled && wait.SecondsLeft > 0f) return;

        _listening = null;
        _captured = cancelled ? Keys.Escape : pressed;
        bool bound = !cancelled && pressed.IsSet && Rebind(wait.Action.Name, pressed, wait.Part);
        wait.Done?.Invoke(bound);
        Changed?.Invoke();
    }

    // ---- the menu --------------------------------------------------------------------------------

    /// <summary>
    /// Opens a ready-made menu where the player chooses the keys and buttons of every action, and frees the mouse for it. The
    /// action <c>rebind</c> of a UI button does the same. The game goes on behind it: set <c>Game.Paused</c> if it should not.
    /// </summary>
    public void ShowMenu()
    {
        if (_menu != null || _game == null) return;
        _cursorBefore = (_game.Ui.ShowCursor, _game.CursorLocked);
        _game.Ui.ShowCursor = true;
        _menu = new RebindMenu(this, _game.Ui, _game.ViewHeight);
    }

    /// <summary>Closes the menu of <see cref="ShowMenu"/> and gives the mouse back as it was.</summary>
    public void HideMenu()
    {
        if (_menu == null || _game == null) return;
        _menu.Close();
        _menu = null;
        StopListening();
        _game.Ui.ShowCursor = _cursorBefore.ShowCursor;
        if (_cursorBefore.Locked) _game.CursorLocked = true;
    }

    public bool IsMenuOpen => _menu != null;

    private void StopListening()
    {
        var wait = _listening;
        _listening = null;
        wait?.Done?.Invoke(false);
    }

    // ---- the project -----------------------------------------------------------------------------

    /// <summary>The actions a project starts with: what the player script uses.</summary>
    private static JsonObject Defaults()
    {
        static JsonObject Action(string name, InputActionKind kind, params string[] bindings) => new()
        {
            ["name"] = name, ["kind"] = kind.ToString(), ["bindings"] = new JsonArray(bindings.Select(b => (JsonNode)b).ToArray()),
        };
        return new JsonObject
        {
            ["format"] = FormatVersion,
            ["actions"] = new JsonArray(
                Action("Move", InputActionKind.Vector, "Up Key:W", "Up Key:Up", "Down Key:S", "Down Key:Down",
                    "Left Key:A", "Left Key:Left", "Right Key:D", "Right Key:Right", "Main Stick:Left"),
                Action("Jump", InputActionKind.Button, "Main Key:Space", "Main Pad:A"),
                Action("Run", InputActionKind.Button, "Main Key:LeftShift", "Main Key:RightShift", "Main Pad:LeftStick", "Main Pad:LeftTrigger")),
        };
    }

    /// <summary>Takes the actions of the project's file (the usual ones if there is none), then the player's bindings.</summary>
    internal void LoadProject(string? file) => Load(file != null && File.Exists(file) ? ReadFile(file) : null);

    private void Load(JsonObject? project)
    {
        _project = project ?? Defaults();
        _player = (File.Exists(PlayerFile) ? ReadFile(PlayerFile) : null) ?? new JsonObject();
        Build();
    }

    /// <summary>Replaces the project's actions (the Input window saved).</summary>
    internal void SetProject(IEnumerable<(string Name, InputActionKind Kind, IReadOnlyList<InputSlot> Slots)> actions)
    {
        _project = new JsonObject
        {
            ["format"] = FormatVersion,
            ["actions"] = new JsonArray(actions.Select(a => (JsonNode)new JsonObject
            {
                ["name"] = a.Name, ["kind"] = a.Kind.ToString(), ["bindings"] = Write(a.Slots),
            }).ToArray()),
        };
        Build();
    }

    /// <summary>For the compiled game, whose code calls it before its first scene: takes the actions that Save wrote there.</summary>
    public void LoadGame(string actions) => Load(Parse(actions, "The game's input actions"));

    internal static string DefaultText => Defaults().ToJsonString(Indented);

    internal string ProjectText => _project.ToJsonString(Indented);

    /// <summary>Forgets what scripts added, and closes the menu (the editor stops playing).</summary>
    internal void Reset()
    {
        HideMenu();
        StopListening();
        _captured = default;
        Changed = null;
        Build();
    }

    private void Build()
    {
        _actions.Clear();
        _unknown.Clear();
        if (_project["actions"] is JsonArray actions)
            foreach (var entry in actions)
            {
                if (entry is not JsonObject data || Text(data["name"]) is not { Length: > 0 } name || Find(name) != null) continue;
                if (!Enum.TryParse(Text(data["kind"]), out InputActionKind kind)) kind = InputActionKind.Button;
                var action = new InputAction(this, name, kind, Read(data["bindings"]));
                ApplyPlayer(action);
                _actions.Add(action);
            }
        Changed?.Invoke();
    }

    private void ApplyPlayer(InputAction action)
    {
        if (_player[action.Name] is JsonArray saved) action.Use(Read(saved));
    }

    // ---- files -----------------------------------------------------------------------------------

    /// <summary>The player's bindings: with the saves, but not one of them (<c>DataList</c> does not show it).</summary>
    private static string PlayerFile => Path.Combine(SaveData.Folder, "bindings.json");

    private void SavePlayer()
    {
        string file = PlayerFile, temp = file + ".tmp";
        try
        {
            if (_player.Count == 0)
            {
                File.Delete(file);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(temp, _player.ToJsonString(Indented), new UTF8Encoding(false));
            File.Move(temp, file, overwrite: true);
        }
        catch (DirectoryNotFoundException) when (_player.Count == 0) { /* nothing was ever saved */ }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"The player's controls could not be saved: {e.Message}");
        }
    }

    private static JsonObject? ReadFile(string file)
    {
        try { return Parse(File.ReadAllText(file), file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Could not read {file}: {e.Message}. It is not used.");
            return null;
        }
    }

    private static JsonObject? Parse(string text, string what)
    {
        try
        {
            if (JsonNode.Parse(text) is JsonObject data) return data;
            Log.Warn($"{what}: not input actions. The usual ones are used.");
        }
        catch (JsonException e)
        {
            Log.Warn($"{what}: {e.Message} The usual ones are used.");
        }
        return null;
    }

    private static JsonArray Write(IEnumerable<InputSlot> slots) =>
        new(slots.Select(s => (JsonNode)$"{s.Part} {s.Binding}").ToArray());

    /// <summary>The bindings it knows; one written by a newer version is left out.</summary>
    private static List<InputSlot> Read(JsonNode? list)
    {
        var slots = new List<InputSlot>();
        if (list is not JsonArray entries) return slots;
        foreach (var entry in entries)
            if (Text(entry)?.Split(' ') is { Length: 2 } words && Enum.TryParse(words[0], out InputPart part) && InputBinding.TryParse(words[1], out var binding))
                slots.Add(new InputSlot(part, binding));
        return slots;
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
}
