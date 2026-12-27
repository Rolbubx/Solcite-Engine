using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using SDL;
using SolciteEngine.Core;
using SolciteEngine.Gui;
using SolciteEngine.UI;
using static SDL.SDL3;

namespace SolciteEngine.Tests;

[Collection("SDL")]   // SDL is started and stopped from one test at a time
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
    public void TriggerEffectsAreWrittenAsTheDualSenseReadsThem()
    {
        var bytes = new byte[11];
        TriggerEffect.Off.Write(bytes);
        Assert.Equal(new byte[] { 0x05, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, bytes);
        Assert.Equal(TriggerEffect.Off, TriggerEffect.Resistance(0.5f, 0f));

        TriggerEffect.Resistance(1f, 1f).Write(bytes); // the last of the ten positions, the strongest force
        Assert.Equal(new byte[] { 0x21, 0x00, 0x02, 0, 0, 0, 0x38, 0, 0, 0, 0 }, bytes);

        TriggerEffect.Weapon(0f, 1f, 0.5f).Write(bytes); // kept within positions 2 to 8
        Assert.Equal(new byte[] { 0x25, 0x04, 0x01, 3, 0, 0, 0, 0, 0, 0, 0 }, bytes);

        TriggerEffect.Vibration(0f, 1f, 30).Write(bytes);
        Assert.Equal(new byte[] { 0x26, 0xFF, 0x03, 0xFF, 0xFF, 0xFF, 0x3F, 0, 0, 30, 0 }, bytes);
    }

    private static readonly List<byte[]> Sent = new();

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe SDLBool Capture(IntPtr userdata, IntPtr data, int size)
    {
        Sent.Add(new ReadOnlySpan<byte>((void*)data, size).ToArray());
        return true;
    }

    /// <summary>The whole way through SDL, to a DualSense that only exists in software.</summary>
    [Fact]
    public unsafe void AVirtualDualSenseIsReadAndGetsItsTriggerEffects()
    {
        using var pads = new Gamepads();
        pads.Poll(focused: true); // starts SDL
        var desc = new SDL_VirtualJoystickDesc
        {
            version = (uint)sizeof(SDL_VirtualJoystickDesc),
            type = (ushort)SDL_JoystickType.SDL_JOYSTICK_TYPE_GAMEPAD,
            vendor_id = 0x054C,
            product_id = 0x0CE6,
            naxes = 6,
            nbuttons = 15,
            SendEffect = &Capture,
        };
        var id = SDL_AttachVirtualJoystick(&desc);
        Assert.NotEqual(default, id);
        try
        {
            pads.Poll(focused: true);
            var pad = pads[0];
            Assert.True(pad.Connected);
            Assert.True(pad.HasAdaptiveTriggers);
            Assert.Equal(0f, pad.RightTrigger);

            pad.SetRightTriggerEffect(TriggerEffect.Resistance(1f, 1f));
            pads.Poll(focused: true);
            pads.Poll(focused: true); // nothing changed: nothing sent again
            var report = Assert.Single(Sent);
            Assert.Equal(47, report.Length);
            Assert.Equal(0x0C, report[0]);
            Assert.Equal(0x21, report[10]); // R2
            Assert.Equal(0x05, report[21]); // L2 stays free

            pads.Poll(focused: false); // alt-tab frees the trigger, coming back restores it
            Assert.Equal(0x05, Sent[^1][10]);
            pads.Poll(focused: true);
            Assert.Equal(0x21, Sent[^1][10]);

            pads.Silence();
            Assert.Equal(0x05, Sent[^1][10]);
        }
        finally
        {
            SDL_DetachVirtualJoystick(id);
        }
    }

    private static readonly List<(ushort Low, ushort High)> Rumbles = new();

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static SDLBool CaptureRumble(IntPtr userdata, ushort low, ushort high)
    {
        Rumbles.Add((low, high));
        return true;
    }

    [Fact]
    public unsafe void AVirtualXboxPadRumbles()
    {
        using var pads = new Gamepads();
        pads.Poll(focused: true); // starts SDL
        var desc = new SDL_VirtualJoystickDesc
        {
            version = (uint)sizeof(SDL_VirtualJoystickDesc),
            type = (ushort)SDL_JoystickType.SDL_JOYSTICK_TYPE_GAMEPAD,
            vendor_id = 0x045E,
            product_id = 0x02EA,
            naxes = 6,
            nbuttons = 15,
            Rumble = &CaptureRumble,
        };
        var id = SDL_AttachVirtualJoystick(&desc);
        Assert.NotEqual(default, id);
        try
        {
            pads.Poll(focused: true);
            var pad = pads[0];
            Assert.False(pad.HasAdaptiveTriggers);

            pad.Rumble(1f, 0f, 10f);
            pads.Poll(focused: true);
            Assert.Equal((ushort.MaxValue, (ushort)0), Rumbles[^1]);

            pads.Silence();
            Assert.Equal(((ushort)0, (ushort)0), Rumbles[^1]);
        }
        finally
        {
            SDL_DetachVirtualJoystick(id);
        }
    }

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
