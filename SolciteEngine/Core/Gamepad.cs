using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using SolciteEngine.Utils;

namespace SolciteEngine.Core;

/// <summary>
/// The buttons of a controller, named after where they sit on an Xbox pad. PlayStation players know them by other names:
/// <see cref="A"/> is Cross, <see cref="B"/> Circle, <see cref="X"/> Square and <see cref="Y"/> Triangle. On a Nintendo pad
/// the same position applies too (<see cref="A"/> is the bottom button).
/// </summary>
public enum GamepadButton
{
    /// <summary>Bottom face button (PlayStation: Cross).</summary>
    A,
    /// <summary>Right face button (PlayStation: Circle).</summary>
    B,
    /// <summary>Left face button (PlayStation: Square).</summary>
    X,
    /// <summary>Top face button (PlayStation: Triangle).</summary>
    Y,
    /// <summary>LB / L1.</summary>
    LeftBumper,
    /// <summary>RB / R1.</summary>
    RightBumper,
    /// <summary>View / Share / Create / Minus.</summary>
    Back,
    /// <summary>Menu / Options / Plus.</summary>
    Start,
    /// <summary>The Xbox / PS / Home button (the system may keep it for itself).</summary>
    Guide,
    /// <summary>Pushing the left stick in (L3).</summary>
    LeftStick,
    /// <summary>Pushing the right stick in (R3).</summary>
    RightStick,
    DPadUp,
    DPadRight,
    DPadDown,
    DPadLeft,
    /// <summary>LT / L2 pulled more than half way (<see cref="Gamepad.LeftTrigger"/> gives how far).</summary>
    LeftTrigger,
    /// <summary>RT / R2 pulled more than half way (<see cref="Gamepad.RightTrigger"/> gives how far).</summary>
    RightTrigger,
}

/// <summary>The family of a controller, to show the right button names on screen.</summary>
public enum GamepadKind
{
    Generic,
    Xbox,
    PlayStation,
    Nintendo,
}

/// <summary>
/// One player's controller. It always exists: with nothing plugged in, <see cref="Connected"/> is false, the sticks rest and
/// no button is down, so scripts need no checks. Sticks have X to the right and Y up.
/// </summary>
public sealed class Gamepad
{
    /// <summary>How far a stick has to be pushed before it counts (worn sticks do not rest exactly in the middle).</summary>
    public const float DeadZone = 0.15f;

    private const float TriggerDeadZone = 0.05f, TriggerPress = 0.5f;

    private uint _down, _before;

    internal Gamepad(int player) => Player = player;

    /// <summary>0 for the first player, 1 for the second... A controller keeps its number until it is unplugged.</summary>
    public int Player { get; }

    public bool Connected { get; private set; }

    /// <summary>The name of the controller ("Xbox Controller", "PS5 Controller"...), empty when none is connected.</summary>
    public string Name { get; private set; } = "";

    public GamepadKind Kind { get; private set; }

    public Vector2 LeftStick { get; private set; }
    public Vector2 RightStick { get; private set; }

    /// <summary>0 at rest, 1 fully pulled.</summary>
    public float LeftTrigger { get; private set; }

    /// <summary>0 at rest, 1 fully pulled.</summary>
    public float RightTrigger { get; private set; }

    public bool IsDown(GamepadButton button) => (_down & Bit(button)) != 0;

    /// <summary>True only on the frame the button went down.</summary>
    public bool WasPressed(GamepadButton button) => (_down & ~_before & Bit(button)) != 0;

    /// <summary>True only on the frame the button was released.</summary>
    public bool WasReleased(GamepadButton button) => (~_down & _before & Bit(button)) != 0;

    private static uint Bit(GamepadButton button) => 1u << (int)button;

    /// <summary>True if anything is being held or pushed (to know which controller is in use).</summary>
    internal bool Active => _down != 0 || LeftStick != Vector2.Zero || RightStick != Vector2.Zero ||
                            LeftTrigger > 0f || RightTrigger > 0f;

    /// <summary>The menus used this press: scripts do not see it as a new one (it would also make the player jump).</summary>
    internal void Consume(GamepadButton button) => _before |= _down & Bit(button);

    /// <summary>
    /// Takes this frame's state, in GLFW's layout: 15 buttons in <see cref="GamepadButton"/> order, then the axes left X/Y,
    /// right X/Y (Y down) and the two triggers (-1 at rest).
    /// </summary>
    internal void Read(string name, ReadOnlySpan<byte> buttons, ReadOnlySpan<float> axes)
    {
        if (!Connected || Name != name)
        {
            Connected = true;
            Name = name;
            Kind = KindOf(name);
        }
        LeftStick = Stick(axes[0], axes[1]);
        RightStick = Stick(axes[2], axes[3]);
        LeftTrigger = Trigger(axes[4]);
        RightTrigger = Trigger(axes[5]);

        uint down = 0;
        for (int i = 0; i < buttons.Length; i++)
            if (buttons[i] != 0) down |= 1u << i;
        if (LeftTrigger > TriggerPress) down |= Bit(GamepadButton.LeftTrigger);
        if (RightTrigger > TriggerPress) down |= Bit(GamepadButton.RightTrigger);
        _before = _down;
        _down = down;
    }

    /// <summary>Everything at rest (the window is not focused). Held buttons count as released.</summary>
    internal void Rest()
    {
        _before = _down;
        _down = 0;
        LeftStick = RightStick = Vector2.Zero;
        LeftTrigger = RightTrigger = 0f;
    }

    internal void Disconnect()
    {
        Rest();
        Connected = false;
        Name = "";
        Kind = GamepadKind.Generic;
    }

    /// <summary>A round dead zone, rescaled so the push still starts at 0 and reaches 1.</summary>
    private static Vector2 Stick(float x, float y)
    {
        var v = new Vector2(x, -y);
        float length = v.Length;
        if (!(length > DeadZone)) return Vector2.Zero;
        return v / length * MathF.Min((length - DeadZone) / (1f - DeadZone), 1f);
    }

    private static float Trigger(float axis)
    {
        float v = Math.Clamp((axis + 1f) * 0.5f, 0f, 1f);
        return v > TriggerDeadZone ? v : 0f;
    }

    internal static GamepadKind KindOf(string name)
    {
        bool Has(string part) => name.Contains(part, StringComparison.OrdinalIgnoreCase);
        if (Has("xbox") || Has("xinput") || Has("x-box")) return GamepadKind.Xbox;
        if (Has("playstation") || Has("dualsense") || Has("dualshock") || Has("PS3") || Has("PS4") || Has("PS5")) return GamepadKind.PlayStation;
        if (Has("nintendo") || Has("switch") || Has("joy-con")) return GamepadKind.Nintendo;
        return GamepadKind.Generic;
    }
}

/// <summary>
/// Reads the controllers once a frame through GLFW, which knows Xbox, PlayStation, Switch and many other pads. For one it
/// does not know, put a <c>gamecontrollerdb.txt</c> (the SDL mapping list) in the game's Assets folder.
/// </summary>
internal sealed class Gamepads
{
    public const int MaxPlayers = 4;
    private const int Joysticks = 16; // what GLFW can tell apart

    private readonly Gamepad[] _players = Enumerable.Range(0, MaxPlayers).Select(i => new Gamepad(i)).ToArray();
    private readonly int[] _joystick = Enumerable.Repeat(-1, MaxPlayers).ToArray(); // the GLFW joystick of each player
    private readonly HashSet<int> _unknown = new();
    private bool _mappingsLoaded;
    private int _current;

    public Gamepad this[int player] => _players[Math.Clamp(player, 0, MaxPlayers - 1)];

    /// <summary>The controller used last (the first player's until one is touched).</summary>
    public Gamepad Current => _players[_current].Connected ? _players[_current] : _players.FirstOrDefault(p => p.Connected) ?? _players[0];

    public unsafe void Poll(bool focused)
    {
        if (!_mappingsLoaded) LoadMappings();

        for (int joystick = 0; joystick < Joysticks; joystick++)
        {
            int player = Array.IndexOf(_joystick, joystick);
            if (!GLFW.JoystickPresent(joystick))
            {
                _unknown.Remove(joystick);
                if (player >= 0) Unplug(player);
                continue;
            }
            if (!GLFW.JoystickIsGamepad(joystick))
            {
                if (player >= 0) Unplug(player);
                else if (_unknown.Add(joystick))
                    Log.Info($"Joystick \"{GLFW.GetJoystickName(joystick)}\" ({GLFW.GetJoystickGUID(joystick)}) has no " +
                             "button mapping: add it to Assets/gamecontrollerdb.txt to use it.");
                continue;
            }
            if (player < 0)
            {
                player = Array.IndexOf(_joystick, -1);
                if (player < 0) continue; // more controllers than players
                _joystick[player] = joystick;
                Log.Info($"Controller {player + 1} connected: {GLFW.GetGamepadName(joystick)}");
            }

            var pad = _players[player];
            if (!GLFW.GetGamepadState(joystick, out GamepadState state)) continue;
            pad.Read(GLFW.GetGamepadName(joystick), new ReadOnlySpan<byte>(state.Buttons, 15), new ReadOnlySpan<float>(state.Axes, 6));
            if (!focused) pad.Rest(); // another window has the player's attention
            else if (pad.Active) _current = player;
        }
    }

    private void Unplug(int player)
    {
        Log.Info($"Controller {player + 1} disconnected.");
        _joystick[player] = -1;
        _players[player].Disconnect();
    }

    private void LoadMappings()
    {
        _mappingsLoaded = true;
        string file = ModelCache.ResolvePath("Assets/gamecontrollerdb.txt");
        if (!File.Exists(file)) return;
        try
        {
            if (!GLFW.UpdateGamepadMappings(File.ReadAllText(file))) Log.Info($"Could not read the controller mappings in {file}.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Info($"Could not read {file}: {e.Message}");
        }
    }
}
