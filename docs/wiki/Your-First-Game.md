# Your first game: coin hunt

You will walk around, pick up five coins, and win. It takes about fifteen minutes.

## 1. Create the project

In the launcher, open **New project**, choose **Game**, name it `CoinHunt` and create it.
You start with a sun, a sky and a large checkered floor.

## 2. Add the player

In the **Hierarchy** (left), press **+** and choose **Gameplay > Player (capsule)**.
This adds a capsule that walks, and a camera that follows it.

Press **Play**. Move with **WASD** or the arrows, run with **Shift**, jump with **Space**, and hold the
**right mouse button** to look around. A gamepad also works. Press **Stop**.

![The player on the floor, with the Hierarchy visible](images/player.png)

## 3. Add the game rules

In the bottom panel, open **Project**, right-click an empty spot, choose **C# script** and name it `Rules`.
Replace its content with this:

```csharp
public class Rules : Script
{
    public int CoinsToWin = 5;
    private int _coins;
    private bool _won;

    public override void OnStart() => Show($"Coins: 0 / {CoinsToWin}");

    public void Collect()
    {
        _coins++;
        _won = _coins >= CoinsToWin;
        Show(_won ? "You win! Press R to play again." : $"Coins: {_coins} / {CoinsToWin}");
    }

    public override void OnUpdate(float deltaTime)
    {
        if (_won && (Game.WasKeyPressed(Keys.R) || Game.WasButtonPressed(GamepadButton.Start)))
            Game.ReloadScene();
    }

    private void Show(string text)
    {
        if (Game.Ui.Find("Score") is { } label) label.Text = text;
    }
}
```

Now add an object to hold it: **+ > 3D object > Cube**. In the **Inspector** (right), name it `Rules`,
move it under the floor so nobody sees it, and pick `Rules` in **Add script**.

## 4. Add the score text

Open the **UI** tab (next to the Hierarchy) and add a **Label**. Name it `Score` and drag it to the top of the view.

![The UI tab with the Score label](images/score.png)

## 5. Make a coin

Create a second script named `Coin`:

```csharp
public class Coin : Script
{
    public float SpinSpeed = 120f;
    public float PickUpDistance = 1.2f;

    public override void OnStart() => Self.Collision = CollisionMode.None;   // walk through it

    public override void OnUpdate(float deltaTime)
    {
        Self.RotateY(SpinSpeed * deltaTime);

        var player = Game.FindByTag("Player").FirstOrDefault();
        if (player == null || Self.DistanceTo(player) > PickUpDistance) return;

        Game.Find("Rules")?.GetScript<Rules>()?.Collect();
        Game.Destroy(Self);
    }
}

```

Add a **+ > 3D object > Cylinder**. In the Inspector, make it flat and small, stand it up, give it a yellow colour,
name it `Coin`, and add the `Coin` script. Place it just above the floor.

## 6. Make five coins

Select the coin and press **Ctrl+D** four times. Drag each copy somewhere else.

![Five coins spread on the floor](images/coins.png)

## 7. Play

Press **Play** and collect them all. Then press **Save**.

## Ideas to go further

- Add walls and platforms with **+ > 3D object**.
- Add a sound when a coin is taken: `Game.PlaySound("Assets/Sounds/coin.wav")` (put your file there first).
- [Keep the best time](Scenes-and-Saves.md), add [physics crates](Physics.md), then [build the game](Exporting.md).
