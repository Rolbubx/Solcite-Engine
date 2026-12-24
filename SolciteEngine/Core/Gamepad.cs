using OpenTK.Mathematics;
using SDL;
using SolciteEngine.Utils;
using static SDL.SDL3;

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
/// What a DualSense's adaptive trigger does under the finger. Positions go from 0 (trigger at rest) to 1 (fully pulled),
/// forces from 0 to 1. The controller knows ten positions and eight forces, so values are rounded to those.
/// </summary>
public readonly record struct TriggerEffect
{
    private enum Mode : byte { Off = 0x05, Resistance = 0x21, Weapon = 0x25, Vibration = 0x26 }

    private readonly Mode _mode;
    private readonly ushort _zones;
    private readonly uint _strengths;
    private readonly byte _frequency;

    private TriggerEffect(Mode mode, int zones, uint strengths, int frequency = 0) =>
        (_mode, _zones, _strengths, _frequency) = (mode, (ushort)zones, strengths, (byte)frequency);

    /// <summary>A free trigger (the default).</summary>
    public static TriggerEffect Off => default;

    /// <summary>The trigger pushes back from <paramref name="start"/> to the end of its travel (a brake, a bow).</summary>
    public static TriggerEffect Resistance(float start, float force) =>
        Zoned(Mode.Resistance, start, force, 0);

    /// <summary>Resists between <paramref name="start"/> and <paramref name="end"/>, then gives way with a click (a gun).</summary>
    public static TriggerEffect Weapon(float start, float end, float force)
    {
        int strength = Strength(force);
        if (strength == 0) return Off;
        int from = Math.Clamp(Zone(start), 2, 7); // the range the controller can do this in
        int to = Math.Clamp(Zone(end), from + 1, 8);
        return new TriggerEffect(Mode.Weapon, (1 << from) | (1 << to), (uint)(strength - 1));
    }

    /// <summary>The trigger shakes once pulled past <paramref name="start"/>, <paramref name="frequency"/> times a second (an automatic gun, an engine).</summary>
    public static TriggerEffect Vibration(float start, float force, int frequency) =>
        frequency <= 0 ? Off : Zoned(Mode.Vibration, start, force, Math.Min(frequency, 255));

    private static int Zone(float position) => (int)MathF.Round(Math.Clamp(position, 0f, 1f) * 9f);
    private static int Strength(float force) => (int)MathF.Round(Math.Clamp(force, 0f, 1f) * 8f);

    private static TriggerEffect Zoned(Mode mode, float start, float force, int frequency)
    {
        int strength = Strength(force);
        if (strength == 0) return Off;
        int zones = 0;
        uint strengths = 0;
        for (int i = Zone(start); i < 10; i++)
        {
            zones |= 1 << i;
            strengths |= (uint)(strength - 1) << (3 * i);
        }
        return new TriggerEffect(mode, zones, strengths, frequency);
    }

    /// <summary>The 11 bytes the DualSense expects for one trigger.</summary>
    internal void Write(Span<byte> to)
    {
        to.Clear();
        to[0] = (byte)(_mode == 0 ? Mode.Off : _mode);
        to[1] = (byte)_zones;
        to[2] = (byte)(_zones >> 8);
        for (int i = 0; i < 4; i++) to[3 + i] = (byte)(_strengths >> (8 * i));
        to[9] = _frequency;
    }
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

    // ---- DualSense -------------------------------------------------------------------------------

    /// <summary>True for a DualSense plugged in by USB: the only controller the trigger effects reach.</summary>
    public bool HasAdaptiveTriggers { get; internal set; }

    internal TriggerEffect LeftEffect { get; private set; }
    internal TriggerEffect RightEffect { get; private set; }
    internal (float Strong, float Weak, float Seconds)? PendingRumble { get; set; }

    /// <summary>Changes how L2 feels, until it is changed again (<c>TriggerEffect.Off</c> frees it). Other controllers ignore it.</summary>
    public void SetLeftTriggerEffect(TriggerEffect effect) => LeftEffect = effect;

    /// <summary>Changes how R2 feels, until it is changed again: <c>pad.SetRightTriggerEffect(TriggerEffect.Weapon(0.3f, 0.6f, 1f))</c>.</summary>
    public void SetRightTriggerEffect(TriggerEffect effect) => RightEffect = effect;

    /// <summary>Shakes the controller (Xbox, PlayStation and others with motors): the heavy motor and the light one (0 to 1), for <paramref name="seconds"/>.</summary>
    public void Rumble(float strong, float weak, float seconds) => PendingRumble = (strong, weak, seconds);

    /// <summary>Frees both triggers and stops the rumble.</summary>
    public void StopEffects()
    {
        LeftEffect = RightEffect = TriggerEffect.Off;
        PendingRumble = (0f, 0f, 0f);
    }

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
    /// Takes this frame's state: 15 buttons in <see cref="GamepadButton"/> order, then the axes left X/Y,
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
        PendingRumble = null;
        HasAdaptiveTriggers = false;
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
/// Reads the controllers once a frame through SDL3, which knows Xbox, PlayStation, Switch and many other pads. For one it
/// does not know, put a <c>gamecontrollerdb.txt</c> (the SDL mapping list) in the game's Assets folder.
/// </summary>
internal sealed unsafe class Gamepads : IDisposable
{
    public const int MaxPlayers = 4;

    // SDL's buttons in the order of GamepadButton's first 15
    private static readonly SDL_GamepadButton[] Buttons =
    {
        SDL_GamepadButton.SDL_GAMEPAD_BUTTON_SOUTH, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_EAST,
        SDL_GamepadButton.SDL_GAMEPAD_BUTTON_WEST, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_NORTH,
        SDL_GamepadButton.SDL_GAMEPAD_BUTTON_LEFT_SHOULDER, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_RIGHT_SHOULDER,
        SDL_GamepadButton.SDL_GAMEPAD_BUTTON_BACK, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_START,
        SDL_GamepadButton.SDL_GAMEPAD_BUTTON_GUIDE, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_LEFT_STICK,
        SDL_GamepadButton.SDL_GAMEPAD_BUTTON_RIGHT_STICK, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_UP,
        SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_RIGHT, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_DOWN,
        SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_LEFT,
    };

    /// <summary>One player's opened device and what it was last told.</summary>
    private sealed class Device
    {
        public SDL_JoystickID Id;
        public SDL_Gamepad* Handle;
        public TriggerEffect Left, Right;
    }

    private readonly Gamepad[] _players = Enumerable.Range(0, MaxPlayers).Select(i => new Gamepad(i)).ToArray();
    private readonly Device?[] _devices = new Device?[MaxPlayers];
    private readonly HashSet<SDL_JoystickID> _unknown = new();
    private bool _started, _failed;
    private int _current;

    public Gamepad this[int player] => _players[Math.Clamp(player, 0, MaxPlayers - 1)];

    /// <summary>The controller used last (the first player's until one is touched).</summary>
    public Gamepad Current => _players[_current].Connected ? _players[_current] : _players.FirstOrDefault(p => p.Connected) ?? _players[0];

    public void Poll(bool focused)
    {
        if (!Start()) return;
        SDL_UpdateGamepads();

        for (int player = 0; player < MaxPlayers; player++)
            if (_devices[player] is { } gone && !SDL_GamepadConnected(gone.Handle)) Unplug(player);
        OpenNewDevices();

        for (int player = 0; player < MaxPlayers; player++)
        {
            if (_devices[player] is not { } device) continue;
            var pad = _players[player];
            Read(pad, device.Handle);
            if (!focused) pad.Rest(); // another window has the player's attention
            else if (pad.Active) _current = player;
            Send(pad, device, focused);
        }
    }

    /// <summary>Frees every trigger and stops every rumble at once (the game stops, changes scene or closes).</summary>
    public void Silence()
    {
        for (int player = 0; player < MaxPlayers; player++)
        {
            _players[player].StopEffects();
            if (_devices[player] is { } device) Send(_players[player], device, focused: true);
        }
    }

    public void Dispose()
    {
        if (!_started) return;
        Silence();
        for (int player = 0; player < MaxPlayers; player++)
            if (_devices[player] != null) Unplug(player);
        SDL_QuitSubSystem(SDL_InitFlags.SDL_INIT_GAMEPAD);
        _started = false;
    }

    private bool Start()
    {
        if (_started || _failed) return _started;
        try
        {
            // the window belongs to GLFW, so SDL must not wait for one of its own to have the focus
            SDL_SetHint(SDL_HINT_JOYSTICK_ALLOW_BACKGROUND_EVENTS, "1"u8);
            if (!SDL_Init(SDL_InitFlags.SDL_INIT_GAMEPAD)) return Fail(SDL_GetError());
            SDL_SetGamepadEventsEnabled(false); // read directly each frame: nothing empties an event queue
            SDL_SetJoystickEventsEnabled(false);
            string file = ModelCache.ResolvePath("Assets/gamecontrollerdb.txt");
            if (File.Exists(file) && SDL_AddGamepadMappingsFromFile(file) < 0)
                Log.Info($"Could not read the controller mappings in {file}: {SDL_GetError()}");
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return Fail(e.Message);
        }
        return _started = true;
    }

    private bool Fail(string? why)
    {
        _failed = true;
        Log.Info($"Controllers are not available: {why}");
        return false;
    }

    private void OpenNewDevices()
    {
        int count;
        var joysticks = SDL_GetJoysticks(&count);
        if (joysticks == null) return;
        for (int i = 0; i < count; i++)
        {
            var id = joysticks[i];
            if (_devices.Any(d => d?.Id == id)) continue;
            if (!SDL_IsGamepad(id))
            {
                if (_unknown.Add(id))
                    Log.Info($"Joystick \"{SDL_GetJoystickNameForID(id)}\" has no button mapping: add it to Assets/gamecontrollerdb.txt to use it.");
                continue;
            }
            int player = Array.IndexOf(_devices, null);
            if (player < 0) break; // more controllers than players
            var handle = SDL_OpenGamepad(id);
            if (handle == null) continue;
            _devices[player] = new Device { Id = id, Handle = handle };
            Log.Info($"Controller {player + 1} connected: {SDL_GetGamepadName(handle)}");
        }
        SDL_free(joysticks);
    }

    private static void Read(Gamepad pad, SDL_Gamepad* handle)
    {
        Span<byte> buttons = stackalloc byte[Buttons.Length];
        for (int i = 0; i < Buttons.Length; i++) buttons[i] = (byte)(SDL_GetGamepadButton(handle, Buttons[i]) ? 1 : 0);

        float Axis(SDL_GamepadAxis axis) => Math.Max(SDL_GetGamepadAxis(handle, axis) / 32767f, -1f);
        Span<float> axes = stackalloc float[]
        {
            Axis(SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTX), Axis(SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTY),
            Axis(SDL_GamepadAxis.SDL_GAMEPAD_AXIS_RIGHTX), Axis(SDL_GamepadAxis.SDL_GAMEPAD_AXIS_RIGHTY),
            // SDL's triggers rest at 0; Read takes -1 at rest
            Axis(SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFT_TRIGGER) * 2f - 1f, Axis(SDL_GamepadAxis.SDL_GAMEPAD_AXIS_RIGHT_TRIGGER) * 2f - 1f,
        };

        pad.Read(SDL_GetGamepadName(handle) ?? "Controller", buttons, axes);
        pad.HasAdaptiveTriggers = SDL_GetGamepadType(handle) == SDL_GamepadType.SDL_GAMEPAD_TYPE_PS5 &&
                                  SDL_GetGamepadConnectionState(handle) != SDL_JoystickConnectionState.SDL_JOYSTICK_CONNECTION_WIRELESS;
    }

    /// <summary>Passes on what changed. With the window in the background the triggers are freed until it comes back.</summary>
    private static void Send(Gamepad pad, Device device, bool focused)
    {
        var rumble = pad.PendingRumble;
        pad.PendingRumble = null;

        // Every controller is told: SDL ignores the ones with no motors.
        if (!focused) rumble = (0f, 0f, 0f);
        if (rumble is { } r)
            SDL_RumbleGamepad(device.Handle, Motor(r.Strong), Motor(r.Weak), (uint)(Math.Clamp(r.Seconds, 0f, 60f) * 1000f));

        if (!pad.HasAdaptiveTriggers) return;
        var left = focused ? pad.LeftEffect : TriggerEffect.Off;
        var right = focused ? pad.RightEffect : TriggerEffect.Off;
        if (left == device.Left && right == device.Right) return;

        // The DualSense's output report: the first byte says which parts to apply, here only the two triggers.
        Span<byte> report = stackalloc byte[47];
        report.Clear();
        report[0] = 0x04 | 0x08;
        right.Write(report.Slice(10, 11));
        left.Write(report.Slice(21, 11));
        fixed (byte* data = report)
            if (SDL_SendGamepadEffect(device.Handle, (IntPtr)data, report.Length))
                (device.Left, device.Right) = (left, right);
    }

    private static ushort Motor(float strength) => (ushort)(Math.Clamp(strength, 0f, 1f) * ushort.MaxValue);

    private void Unplug(int player)
    {
        Log.Info($"Controller {player + 1} disconnected.");
        SDL_CloseGamepad(_devices[player]!.Handle);
        _devices[player] = null;
        _players[player].Disconnect();
    }
}
