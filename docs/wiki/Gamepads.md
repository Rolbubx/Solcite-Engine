# Gamepads

Xbox, PlayStation, Switch and other controllers work, up to 4 players. Plug them in at any time.

## What works with no code

| Where | Controls |
|---|---|
| Player | left stick walks; push the stick in or hold the left trigger to run; **A** jumps |
| Game camera | right stick looks; bumpers zoom |
| Free camera | sticks move and look; triggers go down and up |
| Menus | D-pad moves; **A** confirms; **B** leaves |

To make one thing work on both the keyboard and a controller, use [input actions](Input.md).

## Read a controller

```csharp
var pad = Game.Gamepad;                       // the one used last
if (pad.WasPressed(GamepadButton.A)) Game.Log($"{pad.Name} pressed A");
var move = pad.LeftStick;                     // X right, Y up
float throttle = pad.RightTrigger;            // 0 to 1
Self.Translate(move.X * Game.DeltaTime, 0f, -move.Y * Game.DeltaTime);
```

`Game.IsButtonDown`, `Game.WasButtonPressed` and `Game.WasButtonReleased` are shortcuts.
Buttons have Xbox names: `GamepadButton.A` is PlayStation's Cross.

A pad also has `Connected`, `Name`, `Kind`, `IsDown`, `WasReleased` and `RightStick`.

## Several players

```csharp
for (int player = 0; player < 4; player++)
{
    var pad = Game.GetGamepad(player);
    if (pad.Connected && pad.WasPressed(GamepadButton.Start)) Game.Log($"Player {player + 1} joins");
}
```

## Rumble

```csharp
Game.Gamepad.Rumble(0.8f, 0.3f, 0.4f);   // strong motor, weak motor, seconds
```

Works on any controller with motors.

## DualSense triggers

A PS5 controller **plugged in by USB** can make its triggers resist, click or shake.

```csharp
var pad = Game.Gamepad;
if (pad.HasAdaptiveTriggers)
{
    pad.SetLeftTriggerEffect(TriggerEffect.Resistance(0.3f, 0.8f));       // start, force
    pad.SetRightTriggerEffect(TriggerEffect.Weapon(0.2f, 0.6f, 1f));      // start, end, force
}
```

There is also `TriggerEffect.Vibration(start, force, frequency)` and `TriggerEffect.Off`.
`pad.StopEffects()` stops everything. Triggers are freed when the game stops or loses focus.
Other controllers ignore trigger effects.

## Menus

Gamepad menu navigation is on by default (`Game.Ui.GamepadNavigation`). The left stick also moves through menus
when the mouse cursor is shown or the game is paused. Left and right change a slider by one step in 20.

## A controller is not recognised

Put an SDL `gamecontrollerdb.txt` file in your project's `S_Assets/` folder.
