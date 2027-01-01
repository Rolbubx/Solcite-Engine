using SolciteEngine.Gui;
using SolciteEngine.Scripting;

namespace SolciteEngine.Editor;

/// <summary>
/// The Input window: the project's input actions on the left, the keys and buttons of the chosen one on the right. Each
/// change is written at once into the project's <see cref="ProjectPaths.InputFile"/>; Save ships it with the game.
/// </summary>
public sealed partial class MapEditor
{
    private const float InputListWidth = 200f;
    private static readonly string[] InputKinds = { "Button (held or not)", "Axis (-1 to 1)", "Vector (a direction)" };

    private bool _inputOpen;
    private string? _inputSelection;
    private string _inputName = "";       // the name being typed, taken once it can be used
    private (string Action, InputPart Part, InputDevice Device)? _inputWait;   // the next key or button pressed is for this

    private InputActions Inputs => _window.Game.Inputs;

    /// <summary>The next key, button or stick goes to the part that asked for it. Escape gives up.</summary>
    private void TickInputWindow()
    {
        if (_inputWait is not { } wait) return;
        if (!_inputOpen || Playing || Inputs.Find(wait.Action) is not { } action || Inputs.Reader.WasKeyPressed(Keys.Escape))
        {
            _inputWait = null;
            return;
        }
        var pressed = InputBinding.Pressed(Inputs.Reader, wait.Device, action.Kind, wait.Part);
        if (!pressed.IsSet) return;
        _inputWait = null;
        ChangeInput(action.Name, action.Name, action.Kind, action.Project.Append(new InputSlot(wait.Part, pressed)));
    }

    private void DrawInputWindow()
    {
        if (!_inputOpen || Playing) return;   // it would hide the game
        var g = G;
        var vp = _window.Viewport;
        if (g.Begin("Input", new UiRect(MathF.Max(20f, vp.X - 20f), vp.Y + 20f, 660f, 470f), WindowFlags.Title | WindowFlags.Movable | WindowFlags.Resizable))
        {
            DrawInputActions();
        }
        g.End();
    }

    private void DrawInputActions()
    {
        var g = G;
        if (_inputSelection == null || Inputs.Find(_inputSelection) == null) SelectInput(Inputs.All.FirstOrDefault()?.Name);

        float footer = g.Theme.ButtonHeight + g.Theme.ItemSpacing * 2f + 24f;
        float height = MathF.Max(120f, g.AvailableHeight - footer);
        g.SetNextItemWidth(InputListWidth);
        g.BeginChild("inputlist", height);
        foreach (var action in Inputs.All.ToList())
            if (g.Selectable(action.Name + "##action", action.Name == _inputSelection)) SelectInput(action.Name);
        g.Spacing(4f);
        if (g.Button("+ Action"))
        {
            string name = "New action";
            for (int i = 2; Inputs.Find(name) != null; i++) name = $"New action {i}";
            SaveInput(ProjectInput().Append((name, InputActionKind.Button, Array.Empty<InputSlot>())));
            SelectInput(name);
        }
        g.EndChild();

        g.SameLine(InputListWidth + 16f);
        g.SetNextItemWidth(g.AvailableWidth - 12f);
        g.BeginChild("inputdetails", height, border: false);
        if (_inputSelection != null && Inputs.Find(_inputSelection) is { } selected) DrawInputAction(selected);
        else g.TextWrapped("No action yet.", dim: true);
        g.EndChild();

        g.Spacing(2f);
        if (Inputs.HasPlayerBindings)
        {
            if (g.Button("Forget my own keys")) Inputs.ResetBindings();
            g.Tooltip("You chose other keys in the game's controls menu on this computer: they replace the ones above when you play here.\nPlayers of the game get the ones above.");
            g.SameLine();
        }
        if (g.Button("Close")) _inputOpen = false;
    }

    private void DrawInputAction(InputAction action)
    {
        var g = G;
        if (g.InputText("Name", ref _inputName) && _inputName.Trim() is { Length: > 0 } name && Inputs.Find(name) == null)
        {
            ChangeInput(action.Name, name, action.Kind, action.Project);
            _inputSelection = name;
            return;
        }
        int kind = (int)action.Kind;
        if (g.Combo("Kind", ref kind, InputKinds))
        {
            ChangeInput(action.Name, action.Name, (InputActionKind)kind, action.Project);   // keeps what still fits
            return;
        }

        foreach (var part in InputAction.PartsOf(action.Kind))
        {
            bool stick = part == InputPart.Main && action.Kind != InputActionKind.Button;
            g.PushId(part.ToString());
            g.SeparatorText(stick ? "Stick" : part == InputPart.Main ? "Keys and buttons" : part.ToString());
            int index = 0;
            foreach (var slot in action.Project.Where(s => s.Part == part).ToList())
            {
                if (g.IconButton(IconKind.Close, $"remove{index++}"))
                    ChangeInput(action.Name, action.Name, action.Kind, action.Project.Where(s => s != slot));
                g.Tooltip("Remove");
                g.SameLine();
                var line = g.Reserve(g.AvailableWidth - 16f, g.Theme.ButtonHeight);   // clear of the scroll bar
                g.LabelRect(line, slot.Binding.Label(Inputs.Reader.Gamepad.Kind), g.Theme.Text, g.Theme.FontSize, FontWeight.Regular, TextAlign.Left);
                g.LabelRect(line, slot.Binding.Device == InputDevice.Keyboard ? "keyboard, mouse" : "controller", g.Theme.TextDim, g.Theme.SmallFontSize, FontWeight.Regular, TextAlign.Right);
            }
            if (!stick)
            {
                DrawInputAdd(action, part, InputDevice.Keyboard, "+ Key or mouse");
                g.SameLine();
            }
            DrawInputAdd(action, part, InputDevice.Gamepad, stick ? "+ Stick" : "+ Controller");
            g.PopId();
        }

        g.Spacing(6f);
        string call = action.Kind switch { InputActionKind.Button => "WasPressed", InputActionKind.Axis => "Value", _ => "Vector" };
        g.TextWrapped($"In a script: Game.Input(\"{action.Name}\").{call}", dim: true);
        if (g.Button("Delete action", 0f, ButtonStyle.Danger)) SaveInput(ProjectInput().Where(a => a.Name != action.Name));
    }

    private void DrawInputAdd(InputAction action, InputPart part, InputDevice device, string label)
    {
        bool waiting = _inputWait == (action.Name, part, device);
        string asked = device == InputDevice.Keyboard ? "Press a key..." : label == "+ Stick" ? "Push a stick..." : "Press a button...";
        if (!G.Button((waiting ? asked : label) + "##add" + device, 150f, waiting ? ButtonStyle.Primary : ButtonStyle.Normal)) return;
        _inputWait = waiting ? null : (action.Name, part, device);
    }

    private void SelectInput(string? name)
    {
        _inputSelection = name;
        _inputName = name ?? "";
        _inputWait = null;
    }

    private IEnumerable<(string Name, InputActionKind Kind, IReadOnlyList<InputSlot> Slots)> ProjectInput() =>
        Inputs.All.Select(a => (a.Name, a.Kind, a.Project));

    private void ChangeInput(string action, string name, InputActionKind kind, IEnumerable<InputSlot> slots)
    {
        var kept = slots.Where(s => s.Binding.Fits(kind, s.Part)).Distinct().ToList();
        SaveInput(ProjectInput().Select(a => a.Name == action ? (name, kind, kept) : a));
    }

    private void SaveInput(IEnumerable<(string Name, InputActionKind Kind, IReadOnlyList<InputSlot> Slots)> actions)
    {
        Inputs.SetProject(actions.ToList());
        if (Paths == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Paths.InputFile)!);
            File.WriteAllText(Paths.InputFile, Inputs.ProjectText);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say($"The input actions could not be saved: {e.Message}", error: true);
        }
    }
}
