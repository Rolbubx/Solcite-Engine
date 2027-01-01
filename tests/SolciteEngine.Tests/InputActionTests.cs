using OpenTK.Mathematics;
using Keys = OpenTK.Windowing.GraphicsLibraryFramework.Keys;
using MouseButton = OpenTK.Windowing.GraphicsLibraryFramework.MouseButton;
using SolciteEngine.Core;
using SolciteEngine.Player.Data;
using SolciteEngine.Scripting;

namespace SolciteEngine.Tests;

[Collection("SaveData")]   // the player's bindings go to the (static) save folder
public sealed class InputActionTests : IDisposable
{
    /// <summary>A keyboard, a mouse and a controller held by the test. <see cref="Frame"/> starts the next frame.</summary>
    private sealed class Player : IInputReader
    {
        private HashSet<object> _now = new(), _before = new();

        public Gamepad Gamepad { get; } = new(0);

        public void Frame(params object[] held) => Frame(Vector2.Zero, 0f, held);

        public void Frame(Vector2 stick, float trigger, params object[] held)
        {
            _before = _now;
            _now = held.ToHashSet();
            var buttons = new byte[15];
            foreach (var button in held.OfType<GamepadButton>()) buttons[(int)button] = 1;
            Gamepad.Read("PS5 Controller", buttons, new[] { stick.X, -stick.Y, 0f, 0f, -1f, trigger * 2f - 1f });
        }

        private bool Pressed(object o) => _now.Contains(o) && !_before.Contains(o);
        private bool Released(object o) => !_now.Contains(o) && _before.Contains(o);
        public bool IsKeyDown(Keys key) => _now.Contains(key);
        public bool WasKeyPressed(Keys key) => Pressed(key);
        public bool WasKeyReleased(Keys key) => Released(key);
        public bool IsMouseDown(MouseButton button) => _now.Contains(button);
        public bool WasMousePressed(MouseButton button) => Pressed(button);
        public bool WasMouseReleased(MouseButton button) => Released(button);
    }

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "solcite-input-" + Guid.NewGuid().ToString("N"));
    private readonly Player _player = new();
    private readonly InputActions _inputs;

    public InputActionTests()
    {
        SaveData.Folder = _folder;
        _inputs = new InputActions(_player);
    }

    public void Dispose()
    {
        SaveData.Folder = "";
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private InputAction Jump => _inputs.Get("Jump");

    [Fact]
    public void AKeyAndAButtonWorkTheSameAction()
    {
        _player.Frame(Keys.Space);
        Assert.True(Jump.WasPressed && Jump.IsDown);
        _player.Frame(Keys.Space, GamepadButton.A);
        Assert.False(Jump.WasPressed);   // held already
        _player.Frame(GamepadButton.A);
        Assert.False(Jump.WasReleased);
        _player.Frame();
        Assert.True(Jump.WasReleased);
        Assert.False(Jump.IsDown);
        _player.Frame(GamepadButton.A);
        Assert.True(Jump.WasPressed);
    }

    [Fact]
    public void APressTheMenusUsedIsNotAPressOfTheAction()
    {
        _player.Frame(GamepadButton.A);
        _player.Gamepad.Consume(GamepadButton.A);
        Assert.False(Jump.WasPressed);
    }

    [Fact]
    public void AVectorTakesKeysOrTheStickAndIsNeverLongerThanOne()
    {
        var move = _inputs.Get("Move");
        _player.Frame(Keys.W, Keys.D);
        Assert.Equal(1f, move.Vector.Length, 3);
        Assert.True(move.Vector.X > 0.7f && move.Vector.Y > 0.7f);
        _player.Frame(Keys.W, Keys.S);
        Assert.Equal(Vector2.Zero, move.Vector);
        _player.Frame(new Vector2(0f, 0.5f), 0f);
        Assert.InRange(move.Value, 0.3f, 0.6f);   // half a push is half a speed
        Assert.True(move.IsDown);
    }

    [Fact]
    public void AnAxisTakesTwoKeysAndAnalogTriggers()
    {
        var throttle = _inputs.Add("Throttle", InputActionKind.Axis, new InputSlot(InputPart.Negative, Keys.Q),
            new InputSlot(InputPart.Positive, Keys.E), new InputSlot(InputPart.Positive, GamepadButton.RightTrigger), new InputSlot(InputPart.Main, InputStick.LeftX));
        _player.Frame(Keys.Q);
        Assert.Equal(-1f, throttle.Value);
        _player.Frame(Vector2.Zero, 0.3f);
        Assert.Equal(0.3f, throttle.Value, 3);
        _player.Frame(new Vector2(-1f, 0f), 0f);
        Assert.Equal(-1f, throttle.Value, 3);
    }

    [Fact]
    public void AddingAnActionThatExistsKeepsIt()
    {
        Assert.Same(Jump, _inputs.Add("Jump", Keys.J));
        _player.Frame(Keys.J);
        Assert.False(Jump.IsDown);
        _player.Frame(MouseButton.Left);
        Assert.True(_inputs.Add("Fire", MouseButton.Left).WasPressed);
    }

    [Fact]
    public void AnUnknownActionRests()
    {
        _player.Frame(Keys.Space);
        Assert.False(_inputs.Get("Nope").IsDown);
        Assert.Null(_inputs.Find("Nope"));
    }

    [Fact]
    public void WhatThePlayerChoosesIsKeptForTheNextGame()
    {
        Assert.True(_inputs.Rebind("Jump", Keys.J));
        Assert.True(_inputs.Rebind("Move", Keys.I, InputPart.Up));
        Assert.False(_inputs.Rebind("Jump", InputStick.Left));   // a stick is not a button
        Assert.False(_inputs.Rebind("Jump", default));
        Assert.Empty(SaveData.DataList());   // it is not a save of the game

        var next = new InputActions(_player);
        next.LoadProject(null);
        _player.Frame(Keys.J);
        Assert.True(next.Get("Jump").WasPressed);
        _player.Frame(Keys.Space);
        Assert.False(next.Get("Jump").IsDown);
        _player.Frame(GamepadButton.A);
        Assert.True(next.Get("Jump").IsDown);   // the controller's button stays
        _player.Frame(Keys.Up);
        Assert.False(next.Get("Move").IsDown);   // in place of both W and the arrow

        next.ResetBindings();
        Assert.False(next.HasPlayerBindings);
        Assert.Empty(Directory.GetFiles(_folder));
        _player.Frame(Keys.Space);
        Assert.True(next.Get("Jump").IsDown);
    }

    [Fact]
    public void ListeningBindsTheNextKeyWithoutJumping()
    {
        bool? bound = null;
        _player.Frame(Keys.Enter);   // what clicked the menu
        _inputs.Listen("Jump", InputDevice.Keyboard, done: b => bound = b);
        _player.Frame(Keys.Enter);
        _inputs.Update(0.1f);
        Assert.True(_inputs.IsListening);

        _player.Frame(Keys.J);
        _inputs.Update(0.1f);
        Assert.True(bound);
        Assert.False(Jump.WasPressed || Jump.IsDown);   // until it is let go
        _player.Frame();
        _inputs.Update(0.1f);
        _player.Frame();
        _inputs.Update(0.1f);
        _player.Frame(Keys.J);
        _inputs.Update(0.1f);
        Assert.True(Jump.WasPressed);
    }

    [Fact]
    public void EscapeOrNoAnswerGivesUp()
    {
        bool? bound = null;
        _inputs.Listen("Jump", InputDevice.Keyboard, done: b => bound = b);
        _player.Frame(Keys.Escape);
        _inputs.Update(0.1f);
        Assert.False(bound);

        bound = null;
        _inputs.Listen("Jump", InputDevice.Gamepad, done: b => bound = b);
        _player.Frame();
        for (int i = 0; i < 70; i++) _inputs.Update(0.1f);
        Assert.False(bound);
        Assert.False(_inputs.Resting);
        Assert.False(Jump.IsRebound);
    }

    [Fact]
    public void AStickIsListenedToForAVector()
    {
        _inputs.Listen("Move", InputDevice.Gamepad, InputPart.Main);
        _player.Frame(new Vector2(0f, 1f), 0f);
        _inputs.Update(0.1f);
        Assert.False(_inputs.IsListening);
        Assert.Contains(new InputSlot(InputPart.Main, InputStick.Left), _inputs.Get("Move").Bindings);
    }

    [Fact]
    public void TheProjectsFileSurvivesSaveAndLoad()
    {
        var slots = new[] { new InputSlot(InputPart.Main, Keys.F), new InputSlot(InputPart.Main, MouseButton.Right), new InputSlot(InputPart.Main, GamepadButton.X) };
        _inputs.SetProject(new[] { ("Use", InputActionKind.Button, (IReadOnlyList<InputSlot>)slots) });
        Directory.CreateDirectory(_folder);
        string file = Path.Combine(_folder, "input.json");
        File.WriteAllText(file, _inputs.ProjectText);

        var loaded = new InputActions(_player);
        loaded.LoadProject(file);
        Assert.Equal("Use", Assert.Single(loaded.All).Name);
        Assert.Equal(slots, loaded.Get("Use").Bindings);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("[]")]
    public void ADamagedFileFallsBackToTheUsualActions(string text)
    {
        Directory.CreateDirectory(_folder);
        string file = Path.Combine(_folder, "input.json");
        File.WriteAllText(file, text);
        File.WriteAllText(Path.Combine(_folder, "bindings.json"), text);
        _inputs.LoadProject(file);
        Assert.Equal(new[] { "Move", "Jump", "Run" }, _inputs.All.Select(a => a.Name));
    }

    [Fact]
    public void BindingsItDoesNotKnowAreLeftOut()
    {
        Directory.CreateDirectory(_folder);
        string file = Path.Combine(_folder, "input.json");
        File.WriteAllText(file, """{"actions":[{"name":"Use","kind":"Button","bindings":["Main Key:F","Main Key:Nope","Main Stick:Left","Main Gyro:X",3]},{"kind":"Button"},7]}""");
        _inputs.LoadProject(file);
        Assert.Equal(new InputSlot(InputPart.Main, Keys.F), Assert.Single(Assert.Single(_inputs.All).Bindings));
    }

    [Fact]
    public void EveryBindingReadsBackWhatItWrites()
    {
        var all = Enum.GetValues<Keys>().Where(k => k != Keys.Unknown).Select(k => (InputBinding)k)
            .Concat(Enumerable.Range(0, 8).Select(i => (InputBinding)(MouseButton)i))
            .Concat(Enum.GetValues<GamepadButton>().Select(b => (InputBinding)b))
            .Concat(Enum.GetValues<InputStick>().Select(s => (InputBinding)s));
        foreach (var binding in all)
        {
            Assert.True(InputBinding.TryParse(binding.ToString(), out var read), binding.ToString());
            Assert.Equal(binding, read);
            Assert.NotEmpty(binding.Label());
        }
    }

    [Fact]
    public void LabelsAreWhatTheControllerPrints()
    {
        _player.Frame();   // a PlayStation controller
        Assert.Equal("Cross", Jump.Label(InputDevice.Gamepad));
        Assert.Equal("Space", Jump.Label());
        Assert.Equal("W / Up arrow", _inputs.Get("Move").Label(InputDevice.Keyboard, InputPart.Up));
    }
}
