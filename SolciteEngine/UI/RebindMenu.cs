using OpenTK.Mathematics;
using SolciteEngine.Scripting;

namespace SolciteEngine.UI;

/// <summary>
/// The controls menu of <see cref="InputActions.ShowMenu"/>: a line for each part of each action, with what does it on the
/// keyboard and on the controller. Made of ordinary elements, so the mouse and the D-pad both work it.
/// </summary>
internal sealed class RebindMenu
{
    private const float Width = 620f, RowHeight = 40f, Top = 96f, Bottom = 66f, LabelWidth = 190f, CellWidth = 190f;
    private static readonly Color4 Cell = new(1f, 1f, 1f, 0.08f), Waiting = new(0.30f, 0.55f, 1f, 1f), Shared = new(1f, 0.66f, 0.25f, 1f);

    private sealed record Row(TextLabel Label, TextButton Keyboard, TextButton Gamepad);

    private readonly InputActions _inputs;
    private readonly UiCanvas _canvas;
    private readonly Frame _frame;
    private readonly List<Row> _rows = new();
    private readonly TextLabel _hint;
    private readonly TextButton _reset, _previous, _next, _close;
    private (InputAction Action, InputPart Part, InputDevice Device)? _waiting;
    private int _page;

    public RebindMenu(InputActions inputs, UiCanvas canvas, float viewHeight)
    {
        _inputs = inputs;
        _canvas = canvas;
        int count = Math.Clamp((int)((viewHeight / canvas.Scale - Top - Bottom - 20f) / RowHeight), 3, 12);
        count = Math.Min(count, Math.Max(1, Lines().Count));

        _frame = canvas.Add(new Frame
        {
            Name = "Controls menu", Anchor = UiAnchor.Center, Size = new Vector2(Width, Top + count * RowHeight + Bottom),
            Background = new Color4(0.07f, 0.08f, 0.11f, 0.96f), BorderWidth = 1f, CornerRadius = 14f,
        });
        Label("Controls", 20f, 14f, 300f, 24f, bold: true);
        Label("Keyboard and mouse", LabelWidth + 20f, 62f, CellWidth, 14f);
        Label("Controller", LabelWidth + CellWidth + 30f, 62f, CellWidth, 14f);
        _hint = Label("", 200f, 18f, Width - 220f, 14f, Gui.TextAlign.Right);

        for (int i = 0; i < count; i++)
        {
            int index = i;
            float y = Top + i * RowHeight;
            var row = new Row(Label("", 20f, y, LabelWidth - 10f, 16f),
                Button("", LabelWidth + 20f, y, CellWidth, () => Choose(index, InputDevice.Keyboard)),
                Button("", LabelWidth + CellWidth + 30f, y, CellWidth, () => Choose(index, InputDevice.Gamepad)));
            _rows.Add(row);
        }

        float bottom = Top + count * RowHeight + 14f;
        _reset = Button("Reset all", 20f, bottom, 120f, inputs.ResetBindings);
        _previous = Button("<", 240f, bottom, 50f, () => Turn(-1));
        _next = Button(">", 300f, bottom, 50f, () => Turn(1));
        _close = Button("Close", Width - 140f, bottom, 120f, inputs.HideMenu);
        inputs.Changed += Refresh;
        Refresh();
    }

    public void Close()
    {
        _inputs.Changed -= Refresh;
        _canvas.Remove(_frame);
        _canvas.Focused = null;
    }

    private List<(InputAction Action, InputPart Part)> Lines() =>
        _inputs.All.SelectMany(a => InputAction.PartsOf(a.Kind).Select(p => (a, p))).ToList();

    private int Pages => Math.Max(1, (Lines().Count + _rows.Count - 1) / _rows.Count);

    private void Turn(int way)
    {
        _page = (_page + way + Pages) % Pages;
        Refresh();
    }

    private void Choose(int row, InputDevice device)
    {
        var lines = Lines();
        int at = _page * _rows.Count + row;
        if (at >= lines.Count) return;
        var (action, part) = lines[at];
        _waiting = (action, part, device);   // before Listen, which refreshes the menu
        _inputs.Listen(action.Name, device, part, _ => _waiting = null);
    }

    /// <summary>Writes the current bindings. While a key is being chosen nothing can be clicked, so the mouse can be chosen too.</summary>
    private void Refresh()
    {
        var lines = Lines();
        _page = Math.Min(_page, Pages - 1);
        bool live = !_inputs.Resting;
        for (int i = 0; i < _rows.Count; i++)
        {
            var (label, keyboard, gamepad) = _rows[i];
            int at = _page * _rows.Count + i;
            bool used = at < lines.Count;
            label.Visible = used;
            keyboard.Visible = used && InputActions.CanListen(lines[at].Action.Kind, InputDevice.Keyboard, lines[at].Part);
            gamepad.Visible = used;
            if (!used) continue;
            var (action, part) = lines[at];
            label.Text = part == InputPart.Main ? (action.Kind == InputActionKind.Button ? action.Name : $"{action.Name} (stick)") : $"{action.Name} {part.ToString().ToLowerInvariant()}";
            Write(keyboard, action, part, InputDevice.Keyboard, live);
            Write(gamepad, action, part, InputDevice.Gamepad, live);
        }
        _previous.Visible = _next.Visible = Pages > 1;
        _reset.Enabled = _previous.Enabled = _next.Enabled = _close.Enabled = live;
        _hint.Text = _inputs.IsListening ? "Escape cancels" : Pages > 1 ? $"Page {_page + 1} of {Pages}" : "";
    }

    private void Write(TextButton button, InputAction action, InputPart part, InputDevice device, bool live)
    {
        bool waiting = _inputs.IsListening && _waiting == (action, part, device);
        string text = action.Label(device, part);
        button.Enabled = live;
        button.Text = waiting ? (part == InputPart.Main && action.Kind != InputActionKind.Button ? "Push a stick..." : "Press...") : text.Length > 0 ? text : "-";
        button.Background = waiting ? Waiting : Cell;
        button.TextColor = !waiting && IsShared(action, part, device) ? Shared : Color4.White;   // a warning: two actions have this key
    }

    private bool IsShared(InputAction action, InputPart part, InputDevice device) =>
        action.Bindings.Where(s => s.Part == part && s.Binding.Device == device)
            .Any(mine => _inputs.All.Any(a => a.Bindings.Any(s => s.Binding == mine.Binding && (a != action || s.Part != part))));

    private TextLabel Label(string text, float x, float y, float width, float size, Gui.TextAlign align = Gui.TextAlign.Left, bool bold = false) =>
        _canvas.Add(new TextLabel(text) { Offset = new Vector2(x, y), Size = new Vector2(width, RowHeight - 6f), FontSize = size, Align = align, Bold = bold }, _frame);

    private TextButton Button(string text, float x, float y, float width, Action click)
    {
        var button = _canvas.Add(new TextButton(text)
        {
            Offset = new Vector2(x, y), Size = new Vector2(width, RowHeight - 6f), FontSize = 15f, Background = Cell, CornerRadius = 6f,
        }, _frame);
        button.Clicked += _ => click();
        return button;
    }
}
