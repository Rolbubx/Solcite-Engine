using OpenTK.Mathematics;
using SolciteEngine.Core;

namespace SolciteEngine.Scripting;

/// <summary>What an <see cref="InputAction"/> gives.</summary>
public enum InputActionKind
{
    /// <summary>Held or not: jump, fire.</summary>
    Button,

    /// <summary>A number from -1 to 1: throttle, steering. Two keys, or one way of a stick.</summary>
    Axis,

    /// <summary>A direction: walking. Four keys, or a stick.</summary>
    Vector,
}

/// <summary>Which part of an action a binding works.</summary>
public enum InputPart
{
    /// <summary>All of it: the button, or the stick of an axis or a vector.</summary>
    Main,
    /// <summary>Towards -1 (axis).</summary>
    Negative,
    /// <summary>Towards 1 (axis).</summary>
    Positive,
    Up,
    Down,
    Left,
    Right,
}

/// <summary>One binding of an action, and the part it works.</summary>
public readonly record struct InputSlot(InputPart Part, InputBinding Binding);

/// <summary>
/// Something the player can do, by name ("Jump"), whatever key or button does it. Ask the game for it:
/// <c>Game.Input("Jump").WasPressed</c>, <c>Game.Input("Move").Vector</c>.
/// </summary>
/// <example>
/// <code>
/// if (Game.Input("Jump").WasPressed) Game.Log("Hop!");
/// </code>
/// </example>
public sealed class InputAction
{
    private readonly InputActions _owner;
    private List<InputSlot> _slots;

    internal InputAction(InputActions owner, string name, InputActionKind kind, IEnumerable<InputSlot> slots)
    {
        _owner = owner;
        Name = name;
        Kind = kind;
        Project = slots.Where(s => s.Binding.Fits(kind, s.Part)).Distinct().ToList();
        _slots = Project.ToList();
    }

    public string Name { get; }
    public InputActionKind Kind { get; }

    /// <summary>The bindings in use: the project's, or the ones the player chose.</summary>
    public IReadOnlyList<InputSlot> Bindings => _slots;

    /// <summary>The bindings the project gives it.</summary>
    internal IReadOnlyList<InputSlot> Project { get; }

    /// <summary>True when the player changed its bindings.</summary>
    public bool IsRebound => !_slots.SequenceEqual(Project);

    internal void Use(IEnumerable<InputSlot> slots) => _slots = slots.Where(s => s.Binding.Fits(Kind, s.Part)).Distinct().ToList();

    /// <summary>The parts an action of this kind has, in the order a menu shows them.</summary>
    public static IReadOnlyList<InputPart> PartsOf(InputActionKind kind) => kind switch
    {
        InputActionKind.Button => ButtonParts,
        InputActionKind.Axis => AxisParts,
        _ => VectorParts,
    };

    private static readonly InputPart[] ButtonParts = { InputPart.Main };
    private static readonly InputPart[] AxisParts = { InputPart.Negative, InputPart.Positive, InputPart.Main };
    private static readonly InputPart[] VectorParts = { InputPart.Up, InputPart.Down, InputPart.Left, InputPart.Right, InputPart.Main };

    // ---- state -----------------------------------------------------------------------------------

    /// <summary>True while it is held (or, for an axis or a vector, pushed any way).</summary>
    public bool IsDown
    {
        get
        {
            if (_owner.Resting) return false;
            foreach (var slot in _slots)
                if (slot.Binding.IsDown(_owner.Reader)) return true;
            return false;
        }
    }

    /// <summary>True only on the frame it went down. Holding one key and pressing another of the same action is not a new press. Sticks do not count.</summary>
    public bool WasPressed
    {
        get
        {
            if (_owner.Resting) return false;
            bool pressed = false;
            foreach (var slot in _slots)
            {
                bool now = slot.Binding.WasPressed(_owner.Reader);
                if (!now && !slot.Binding.IsStick && (slot.Binding.IsDown(_owner.Reader) || slot.Binding.WasReleased(_owner.Reader))) return false;   // it was held already
                pressed |= now;
            }
            return pressed;
        }
    }

    /// <summary>True only on the frame the last key or button that held it was released. Sticks do not count.</summary>
    public bool WasReleased
    {
        get
        {
            if (_owner.Resting) return false;
            bool released = false;
            foreach (var slot in _slots)
            {
                if (slot.Binding.IsStick) continue;
                if (slot.Binding.IsDown(_owner.Reader)) return false;
                released |= slot.Binding.WasReleased(_owner.Reader);
            }
            return released;
        }
    }

    /// <summary>
    /// A button: 0 to 1 (how far a trigger is pulled). An axis: -1 to 1. A vector: how far it is pushed, 0 to 1.
    /// </summary>
    public float Value => Kind switch
    {
        InputActionKind.Button => Amount(InputPart.Main),
        InputActionKind.Axis => Math.Clamp(Amount(InputPart.Positive) - Amount(InputPart.Negative) + Stick().X, -1f, 1f),
        _ => Vector.Length,
    };

    /// <summary>The direction of a vector action: X to the right, Y up, never longer than 1. An axis gives its value as X.</summary>
    public Vector2 Vector
    {
        get
        {
            if (Kind != InputActionKind.Vector) return new Vector2(Value, 0f);
            var v = Stick() + new Vector2(Amount(InputPart.Right) - Amount(InputPart.Left), Amount(InputPart.Up) - Amount(InputPart.Down));
            return v.LengthSquared > 1f ? Vector2.Normalize(v) : v;
        }
    }

    private float Amount(InputPart part)
    {
        float most = 0f;
        if (_owner.Resting) return most;
        foreach (var slot in _slots)
            if (slot.Part == part) most = MathF.Max(most, slot.Binding.Amount(_owner.Reader));
        return most;
    }

    private Vector2 Stick()
    {
        var most = Vector2.Zero;
        if (_owner.Resting) return most;
        foreach (var slot in _slots)
            if (slot.Binding.Stick(_owner.Reader) is var v && v.LengthSquared > most.LengthSquared) most = v;
        return most;
    }

    // ---- text ------------------------------------------------------------------------------------

    /// <summary>
    /// What to press, to write it on screen: <c>$"Press {Game.Input("Jump").Label()} to jump"</c>. Empty if that device has nothing for it.
    /// </summary>
    public string Label(InputDevice device = InputDevice.Keyboard) =>
        string.Join(" / ", PartsOf(Kind).Select(p => Label(device, p)).Where(l => l.Length > 0));

    /// <summary>The same for one part of it: the key that goes <see cref="InputPart.Up"/>.</summary>
    public string Label(InputDevice device, InputPart part) => string.Join(" / ",
        _slots.Where(s => s.Part == part && s.Binding.Device == device).Select(s => s.Binding.Label(_owner.Reader.Gamepad.Kind)));
}
