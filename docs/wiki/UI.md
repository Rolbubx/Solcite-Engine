# UI: menus and HUD

## Design it in the editor

Open the **UI** tab next to the Hierarchy. Add a panel, label, button, progress bar, slider, check box, text box,
image, image button or shape, or a ready-made **HUD preset** / **Menu preset**.

Click an element to select it, drag to move, drag its corner to resize (Snap rounds to 8 px). Elements sit inside
panels, placed from an **anchor** (corner, edge, centre or stretch) plus an offset, so they stay put at any window
size. **UI scale** enlarges everything. Drop an image file on the window to use it.

![The UI tab with a HUD preset](images/hud.png)

## Button actions

A button's **Action** can be `quit`, `rebind` (the [controls menu](Input.md#let-the-player-choose-the-keys)), `show:Name`, `hide:Name`, `toggle:Name`, `cursor:on`, `cursor:off`, or any
other text, which your code receives.

## Talk to the UI from scripts

```csharp
public class Hud : Script
{
    private int _score;
    private float _volume = 1f;

    public override void OnStart()
    {
        Game.Ui.ActionTriggered += e => { if (e.Action == "start") Game.Log("start!"); };
        if (Game.Ui.Find("Volume") is { } slider) slider.Changed += e => _volume = e.Value;
    }

    public override void OnUpdate(float dt)
    {
        if (Game.Ui.Find("HealthBar") is { } bar) bar.Value = 0.4f;
        if (Game.Ui.Find("Score") is { } score) score.Text = $"Score {_score}";
    }
}
```

`Visible` and `Enabled` hide or grey an element.

## Build it in code

| Class | What it is |
|---|---|
| `Frame` | a box that holds other elements |
| `TextLabel` | text |
| `TextButton` | a button with text |
| `Image` | a picture (`ImagePath`, `Tint`) |
| `ImageButton` | a clickable picture |
| `BasicObject` | a line, rectangle, ellipse or triangle (`Filled`, `Thickness`) |

For a progress bar, slider, check box or text box, use `new UiElement(UiKind.ProgressBar)` and so on.

**Props** change the look: `CornerProp(radius)` rounds corners, `GradientProp(from, to, rotation)` fills with a
gradient (0° is left to right, 90° is top to bottom).

```csharp
var card = Game.Ui.Add(new Frame
{
    Anchor = UiAnchor.Center, Size = new Vector2(360f, 220f),
    Props = { new CornerProp(20f), new GradientProp(new Color4(0.1f, 0.1f, 0.3f, 0.95f), new Color4(0.5f, 0.1f, 0.4f, 0.95f), 45f) },
});
card.Add(new TextLabel("Game over") { Name = "Title", Offset = new Vector2(16f, 12f), FontSize = 26f, Bold = true });
card.Add(BasicObject.Line(new Vector2(16f, 52f), new Vector2(344f, 52f), 2f));
var retry = card.Add(new TextButton("Retry") { Offset = new Vector2(16f, 150f), Props = { new CornerProp(22f) } });
retry.Clicked += _ => Game.ReloadScene();
card.Add(new ImageButton("Assets/UI/home.png") { Anchor = UiAnchor.BottomRight, Offset = new Vector2(-16f, -16f), Size = new Vector2(48f, 48f) });

Game.Ui.Find<TextLabel>("Title")!.Text = "You win!";
```

## Fonts

The game's UI uses **Liberation Sans**. The editor itself uses Inter.

## Menus with a gamepad

The D-pad moves between buttons, **A** presses, **B** leaves. See [Gamepads](Gamepads.md#menus).
