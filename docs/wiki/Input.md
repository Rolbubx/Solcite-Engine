# Input actions

An action is something the player can do, like *Jump*, whatever key or button does it. Scripts ask for the action, so
the keys can change without touching the code, and the keyboard and controllers work the same.

```csharp
public class Hero : Script
{
    public override void OnUpdate(float dt)
    {
        var move = Game.Input("Move").Vector;                     // X right, Y up
        Self.Translate(move.X * 4f * dt, 0f, -move.Y * 4f * dt);
        if (Game.Input("Jump").WasPressed) Game.Log("Hop!");
    }
}
```

## The Input window

Click the controller in the toolbar. Choose an action on the left, or add one, then press **+ Key or mouse** or
**+ Controller** and press what you want. An action can have as many keys as you like. Escape gives up.

A project starts with `Move`, `Jump` and `Run`, which the ready-made player uses. Changes are kept at once in
`S_Project_Settings/S_Other/input.json` (commit that file); **Save** puts them in the game.

| Kind | What it gives | Made of |
|---|---|---|
| Button | held or not | keys, mouse buttons, controller buttons |
| Axis | `Value`, -1 to 1 | two keys, or one way of a stick |
| Vector | `Vector`, a direction | four keys, or a stick |

## In a script

| Call | Gives |
|---|---|
| `Game.Input("Jump").IsDown` | held |
| `.WasPressed`, `.WasReleased` | true for one frame (keys and buttons, not sticks) |
| `.Value` | a number: 0 to 1 (how far a trigger is pulled), -1 to 1 for an axis |
| `.Vector` | a direction, never longer than 1 |
| `.Label()` | the key's name, to show on screen |

C scripts have `sol_is_action_down("Jump")`, `sol_was_action_pressed`, `sol_was_action_released`, `sol_action_value` and
`sol_action_vector`.

Actions can also be added from code. One that is already there stays as it is:

```csharp
Game.Inputs.Add("Fire", MouseButton.Left, GamepadButton.RightTrigger);
Game.Inputs.Add("Steer", InputActionKind.Axis,
    new InputSlot(InputPart.Negative, Keys.Left),
    new InputSlot(InputPart.Positive, Keys.Right),
    new InputSlot(InputPart.Main, InputStick.LeftX));
```

## Let the player choose the keys

Give a UI button the action `rebind`, or call `Game.Inputs.ShowMenu()`. A controls menu opens with every action, for the
keyboard and the controller. A key shown in orange is used twice. The game goes on behind the menu: set
`Game.Paused` if it should stop.

The player's choices are kept beside the [saves](Scenes-and-Saves.md#where-saves-live), in `bindings.json`, and come back the next time. The
editor shares them: if you changed keys while playing, **Forget my own keys** in the Input window goes back to the project's.

To make your own menu:

```csharp
var jump = Game.Inputs.Find("Jump")!;
Game.Log($"{jump.Label()} or {jump.Label(InputDevice.Gamepad)}");   // "Space or A", "Cross" on PlayStation
Game.Inputs.Listen("Jump", InputDevice.Keyboard, done: bound => Game.Log(bound ? "Changed" : "Cancelled"));
Game.Inputs.Rebind("Jump", Keys.J);
Game.Inputs.ResetBindings();
```

## Good to know

- Keys are places on a US keyboard: `Keys.W` is the key printed Z on a French one. Labels show what is printed.
- Actions read the controller used last. For several players, read each [controller](Gamepads.md#several-players).
- Mouse movement and the wheel are not actions: use `Game.MouseDelta` and `Game.MouseScroll`.
