using OpenTK.Mathematics;
using SolciteEngine.Core;

namespace SolciteEngine.Scripting;

/// <summary>A stick of a controller, whole (for a <see cref="InputActionKind.Vector"/>) or one way only (for an <see cref="InputActionKind.Axis"/>).</summary>
public enum InputStick
{
    Left,
    Right,
    /// <summary>The left stick, left and right.</summary>
    LeftX,
    /// <summary>The left stick, down and up.</summary>
    LeftY,
    /// <summary>The right stick, left and right.</summary>
    RightX,
    /// <summary>The right stick, down and up.</summary>
    RightY,
}

/// <summary>The two columns of a controls menu.</summary>
public enum InputDevice
{
    /// <summary>The keyboard and the mouse's buttons.</summary>
    Keyboard,
    Gamepad,
}

/// <summary>What the actions read the keys from: the game, or a test.</summary>
internal interface IInputReader
{
    bool IsKeyDown(Keys key);
    bool WasKeyPressed(Keys key);
    bool WasKeyReleased(Keys key);
    bool IsMouseDown(MouseButton button);
    bool WasMousePressed(MouseButton button);
    bool WasMouseReleased(MouseButton button);
    Gamepad Gamepad { get; }
}

/// <summary>
/// One key, mouse button, controller button or stick that works an <see cref="InputAction"/>. A <c>Keys</c>, a
/// <c>MouseButton</c>, a <see cref="GamepadButton"/> or an <see cref="InputStick"/> turns into one by itself.
/// </summary>
public readonly record struct InputBinding
{
    private enum Source : byte { None, Key, Mouse, Pad, Stick }

    private readonly Source _source;
    private readonly int _code;

    private InputBinding(Source source, int code) => (_source, _code) = (source, code);

    public static implicit operator InputBinding(Keys key) => key == Keys.Unknown ? default : new(Source.Key, (int)key);
    public static implicit operator InputBinding(MouseButton button) => new(Source.Mouse, (int)button);
    public static implicit operator InputBinding(GamepadButton button) => new(Source.Pad, (int)button);
    public static implicit operator InputBinding(InputStick stick) => new(Source.Stick, (int)stick);

    /// <summary>False for <c>default</c>, which is bound to nothing.</summary>
    public bool IsSet => _source != Source.None;

    public InputDevice Device => _source is Source.Pad or Source.Stick ? InputDevice.Gamepad : InputDevice.Keyboard;

    internal bool IsStick => _source == Source.Stick;

    /// <summary>True if it can be the <paramref name="part"/> of an action of this <paramref name="kind"/>.</summary>
    internal bool Fits(InputActionKind kind, InputPart part) => IsSet && InputAction.PartsOf(kind).Contains(part) &&
        (part == InputPart.Main && kind != InputActionKind.Button
            ? IsStick && ((InputStick)_code is InputStick.Left or InputStick.Right) == (kind == InputActionKind.Vector)
            : !IsStick);

    // ---- state -----------------------------------------------------------------------------------

    internal bool IsDown(IInputReader input) => _source switch
    {
        Source.Key => input.IsKeyDown((Keys)_code),
        Source.Mouse => input.IsMouseDown((MouseButton)_code),
        Source.Pad => input.Gamepad.IsDown((GamepadButton)_code),
        Source.Stick => Stick(input) != Vector2.Zero,
        _ => false,
    };

    internal bool WasPressed(IInputReader input) => _source switch
    {
        Source.Key => input.WasKeyPressed((Keys)_code),
        Source.Mouse => input.WasMousePressed((MouseButton)_code),
        Source.Pad => input.Gamepad.WasPressed((GamepadButton)_code),
        _ => false,
    };

    internal bool WasReleased(IInputReader input) => _source switch
    {
        Source.Key => input.WasKeyReleased((Keys)_code),
        Source.Mouse => input.WasMouseReleased((MouseButton)_code),
        Source.Pad => input.Gamepad.WasReleased((GamepadButton)_code),
        _ => false,
    };

    /// <summary>0 or 1, and how far it is pulled for a trigger.</summary>
    internal float Amount(IInputReader input) => _source != Source.Pad ? (IsDown(input) ? 1f : 0f) : (GamepadButton)_code switch
    {
        GamepadButton.LeftTrigger => input.Gamepad.LeftTrigger,
        GamepadButton.RightTrigger => input.Gamepad.RightTrigger,
        _ => IsDown(input) ? 1f : 0f,
    };

    /// <summary>The stick, or the part of it this binding takes (along X).</summary>
    internal Vector2 Stick(IInputReader input) => _source != Source.Stick ? Vector2.Zero : (InputStick)_code switch
    {
        InputStick.Left => input.Gamepad.LeftStick,
        InputStick.Right => input.Gamepad.RightStick,
        InputStick.LeftX => new Vector2(input.Gamepad.LeftStick.X, 0f),
        InputStick.LeftY => new Vector2(input.Gamepad.LeftStick.Y, 0f),
        InputStick.RightX => new Vector2(input.Gamepad.RightStick.X, 0f),
        _ => new Vector2(input.Gamepad.RightStick.Y, 0f),
    };

    // ---- text ------------------------------------------------------------------------------------

    /// <summary>What the keyboard in use prints on a key (W is Z on a French keyboard). Set by the window.</summary>
    internal static Func<Keys, string?>? PrintedKey { get; set; }

    /// <summary>A name to show the player: "Space", "Left click", "A", or "Cross" on a PlayStation controller.</summary>
    public string Label(GamepadKind pad = GamepadKind.Generic) => _source switch
    {
        Source.Key => KeyLabel((Keys)_code),
        Source.Mouse => _code switch { 0 => "Left click", 1 => "Right click", 2 => "Middle click", _ => $"Mouse {_code + 1}" },
        Source.Pad => PadLabel((GamepadButton)_code, pad),
        Source.Stick => (InputStick)_code switch
        {
            InputStick.Left => "Left stick",
            InputStick.Right => "Right stick",
            InputStick.LeftX => "Left stick, sideways",
            InputStick.LeftY => "Left stick, up/down",
            InputStick.RightX => "Right stick, sideways",
            _ => "Right stick, up/down",
        },
        _ => "",
    };

    private static string KeyLabel(Keys key)
    {
        // Only the keys of the main block: the printed name of the pad's 1 is the same as the other 1's
        if (key is > Keys.Space and < Keys.Escape && PrintedKey?.Invoke(key) is { Length: > 0 } printed) return printed.ToUpperInvariant();
        if (key is >= Keys.D0 and <= Keys.D9) return ((int)key - (int)Keys.D0).ToString();
        if (key == Keys.Menu) return "Menu";
        if (key is Keys.Up or Keys.Down or Keys.Left or Keys.Right) return $"{key} arrow";
        return Words(key.ToString());
    }

    private static string PadLabel(GamepadButton button, GamepadKind pad) => (pad, button) switch
    {
        (GamepadKind.PlayStation, GamepadButton.A) => "Cross",
        (GamepadKind.PlayStation, GamepadButton.B) => "Circle",
        (GamepadKind.PlayStation, GamepadButton.X) => "Square",
        (GamepadKind.PlayStation, GamepadButton.Y) => "Triangle",
        (GamepadKind.PlayStation, GamepadButton.LeftBumper) => "L1",
        (GamepadKind.PlayStation, GamepadButton.RightBumper) => "R1",
        (GamepadKind.PlayStation, GamepadButton.LeftTrigger) => "L2",
        (GamepadKind.PlayStation, GamepadButton.RightTrigger) => "R2",
        (GamepadKind.PlayStation, GamepadButton.LeftStick) => "L3",
        (GamepadKind.PlayStation, GamepadButton.RightStick) => "R3",
        // Buttons are named by position: Nintendo prints the letters the other way round
        (GamepadKind.Nintendo, GamepadButton.A) => "B",
        (GamepadKind.Nintendo, GamepadButton.B) => "A",
        (GamepadKind.Nintendo, GamepadButton.X) => "Y",
        (GamepadKind.Nintendo, GamepadButton.Y) => "X",
        (_, GamepadButton.LeftStick) => "Left stick press",
        (_, GamepadButton.RightStick) => "Right stick press",
        (_, GamepadButton.DPadUp) => "D-pad up",
        (_, GamepadButton.DPadDown) => "D-pad down",
        (_, GamepadButton.DPadLeft) => "D-pad left",
        (_, GamepadButton.DPadRight) => "D-pad right",
        _ => Words(button.ToString()),
    };

    /// <summary>"LeftShift" as "Left shift".</summary>
    private static string Words(string name) =>
        string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + char.ToLowerInvariant(c) : c.ToString()));

    /// <summary>As written in the project's file: <c>Key:Space</c>, <c>Mouse:0</c>, <c>Pad:A</c>, <c>Stick:Left</c>.</summary>
    public override string ToString() => _source switch
    {
        Source.Key => $"Key:{(Keys)_code}",
        Source.Mouse => $"Mouse:{_code}",
        Source.Pad => $"Pad:{(GamepadButton)_code}",
        Source.Stick => $"Stick:{(InputStick)_code}",
        _ => "",
    };

    internal static bool TryParse(string text, out InputBinding binding)
    {
        binding = default;
        int colon = text.IndexOf(':');
        if (colon < 0) return false;
        string name = text[(colon + 1)..];
        switch (text[..colon])
        {
            case "Key" when Enum.TryParse(name, out Keys key) && Enum.IsDefined(key): binding = key; break;
            case "Mouse" when int.TryParse(name, out int mouse) && mouse is >= 0 and < 8: binding = (MouseButton)mouse; break;
            case "Pad" when Enum.TryParse(name, out GamepadButton button) && Enum.IsDefined(button): binding = button; break;
            case "Stick" when Enum.TryParse(name, out InputStick stick) && Enum.IsDefined(stick): binding = stick; break;
        }
        return binding.IsSet;
    }

    // ---- listening -------------------------------------------------------------------------------

    private static readonly Keys[] AllKeys = Enum.GetValues<Keys>().Where(k => k is not (Keys.Unknown or Keys.Escape)).Distinct().ToArray();

    /// <summary>What was pressed this frame that can be this <paramref name="part"/> of an action, or nothing. Escape is never taken.</summary>
    internal static InputBinding Pressed(IInputReader input, InputDevice device, InputActionKind kind, InputPart part)
    {
        if (device == InputDevice.Keyboard)
        {
            foreach (var key in AllKeys)
                if (input.WasKeyPressed(key)) return key;
            for (int i = 0; i < 8; i++)
                if (input.WasMousePressed((MouseButton)i)) return (MouseButton)i;
            return default;
        }
        if (part == InputPart.Main && kind != InputActionKind.Button)
        {
            bool right = input.Gamepad.RightStick.Length > input.Gamepad.LeftStick.Length;
            var stick = right ? input.Gamepad.RightStick : input.Gamepad.LeftStick;
            if (stick.Length < 0.6f) return default;
            if (kind == InputActionKind.Vector) return right ? InputStick.Right : InputStick.Left;
            bool sideways = MathF.Abs(stick.X) > MathF.Abs(stick.Y);
            return right ? (sideways ? InputStick.RightX : InputStick.RightY) : (sideways ? InputStick.LeftX : InputStick.LeftY);
        }
        foreach (var button in Enum.GetValues<GamepadButton>())
            if (button != GamepadButton.Guide && input.Gamepad.WasPressed(button)) return button;
        return default;
    }
}
