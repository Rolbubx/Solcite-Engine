using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Gui;
using SolciteEngine.UI;

namespace SolciteEngine.Tests;

public class GamepadTests
{
    private static void Read(Gamepad pad, GamepadButton[]? held = null, float leftX = 0f, float leftY = 0f, float leftTrigger = -1f)
    {
        var buttons = new byte[15];
        foreach (var button in held ?? Array.Empty<GamepadButton>()) buttons[(int)button] = 1;
        pad.Read("Xbox Controller", buttons, new[] { leftX, leftY, 0f, 0f, leftTrigger, -1f });
    }

    [Fact]
    public void AButtonIsPressedForOneFrameOnly()
    {
        var pad = new Gamepad(0);
        Read(pad, new[] { GamepadButton.A });
        Assert.True(pad.WasPressed(GamepadButton.A));
        Read(pad, new[] { GamepadButton.A });
        Assert.True(pad.IsDown(GamepadButton.A));
        Assert.False(pad.WasPressed(GamepadButton.A));
        Read(pad);
        Assert.True(pad.WasReleased(GamepadButton.A));
    }

    [Fact]
    public void SticksHaveADeadZoneAndPointUp()
    {
        var pad = new Gamepad(0);
        Read(pad, leftX: 0.1f, leftY: -0.1f);
        Assert.Equal(Vector2.Zero, pad.LeftStick);
        Read(pad, leftY: -1f);
        Assert.Equal(1f, pad.LeftStick.Y, 3);
        Read(pad, leftX: 1f, leftY: 1f);
        Assert.Equal(1f, pad.LeftStick.Length, 3); // the corners go no faster
    }

    [Fact]
    public void ATriggerGoesFromZeroToOneAndAlsoActsAsAButton()
    {
        var pad = new Gamepad(0);
        Read(pad);
        Assert.Equal(0f, pad.LeftTrigger);
        Read(pad, leftTrigger: 1f);
        Assert.Equal(1f, pad.LeftTrigger);
        Assert.True(pad.WasPressed(GamepadButton.LeftTrigger));
        pad.Disconnect();
        Assert.False(pad.Connected);
        Assert.False(pad.IsDown(GamepadButton.LeftTrigger));
    }

    [Theory]
    [InlineData("Xbox Controller", GamepadKind.Xbox)]
    [InlineData("XInput Gamepad (GLFW)", GamepadKind.Xbox)]
    [InlineData("PS5 Controller", GamepadKind.PlayStation)]
    [InlineData("Nintendo Switch Pro Controller", GamepadKind.Nintendo)]
    [InlineData("8BitDo Pro 2", GamepadKind.Generic)]
    public void TheFamilyComesFromTheName(string name, GamepadKind kind) => Assert.Equal(kind, Gamepad.KindOf(name));

    [Fact]
    public void TheDPadAndAWorkAMenu()
    {
        using var ui = new UiCanvas();
        var play = ui.Add(new TextButton("Play"));
        var volume = ui.Add(new UiElement(UiKind.Slider) { Min = 0f, Max = 1f, Value = 0.5f });
        var quit = ui.Add(new TextButton("Quit"));
        (play.Anchor, volume.Anchor, quit.Anchor) = (UiAnchor.Top, UiAnchor.Center, UiAnchor.Bottom);
        int clicks = 0;
        quit.Clicked += _ => clicks++;

        var screen = new UiRect(0f, 0f, 800f, 600f);
        var pad = new Gamepad(0);
        void Press(params GamepadButton[] buttons)
        {
            Read(pad);
            Read(pad, buttons);
            ui.Navigate(pad, screen, paused: false);
        }

        Press(GamepadButton.A);
        Assert.Null(ui.Focused);
        Assert.True(pad.WasPressed(GamepadButton.A)); // no menu picked: the press is the game's
        Press(GamepadButton.DPadDown);
        Assert.Same(play, ui.Focused);
        Press(GamepadButton.DPadDown);
        Press(GamepadButton.DPadRight);
        Assert.Equal(0.55f, volume.Value, 3);
        Press(GamepadButton.DPadDown);
        Press(GamepadButton.A);
        Assert.Equal(1, clicks);
        Assert.False(pad.WasPressed(GamepadButton.A));
        quit.Visible = false;
        Press();
        Assert.Null(ui.Focused);
    }
}
