using SkiaSharp;

namespace SolciteEngine.Gui;

/// <summary>Colours and sizes of every widget. Change them to restyle the whole UI.</summary>
public sealed class Theme
{
    // ---- surfaces: neutral greys, like the Unity editor -------------------------------------------
    public SKColor Window = new(48, 48, 48);
    public SKColor WindowBorder = new(29, 29, 29);
    public SKColor TitleBar = new(40, 40, 40);
    public SKColor Frame = new(36, 36, 36);             // text boxes, slider tracks
    public SKColor FrameHover = new(40, 40, 40);
    public SKColor FrameActive = new(30, 30, 30);
    public SKColor Border = new(28, 28, 28);
    public SKColor BorderHover = new(96, 94, 88);
    public SKColor Header = new(58, 58, 58);            // section headers, tab strip
    public SKColor HeaderHover = new(68, 68, 68);
    public SKColor Separator = new(33, 33, 33);

    // ---- text: warm white -------------------------------------------------------------------------
    public SKColor Text = new(232, 230, 222);
    public SKColor TextStrong = new(255, 250, 230);     // selected rows, the active tab: text on a light-tinted highlight
    public SKColor TextDim = new(162, 159, 150);
    public SKColor TextDisabled = new(112, 110, 104);

    // ---- interaction: Solcite gold ----------------------------------------------------------------
    public SKColor Accent = new(214, 160, 20);
    public SKColor AccentHover = new(236, 188, 58);
    public SKColor AccentPressed = new(176, 130, 12);
    public SKColor OnAccent = new(30, 24, 8);           // text and icons drawn on the gold
    public SKColor Button = new(70, 70, 70);
    public SKColor ButtonHover = new(84, 84, 84);
    public SKColor ButtonPressed = new(56, 56, 56);
    public SKColor Danger = new(229, 83, 75);
    public SKColor Success = new(63, 185, 80);
    public SKColor Warning = new(232, 124, 44);         // orange, to stay apart from the accent
    public SKColor Selection = new(214, 160, 20, 72);   // selected rows, menu hover
    public SKColor Hover = new(255, 255, 255, 16);      // row hover
    public SKColor ScrollThumb = new(112, 110, 104, 160);
    public SKColor Shadow = new(0, 0, 0, 110);

    // ---- axis colours (used by vector fields and gizmo hints) -------------------------------------
    public SKColor AxisX = new(240, 84, 84);
    public SKColor AxisY = new(98, 205, 98);
    public SKColor AxisZ = new(84, 140, 250);

    // ---- metrics (in UI points) ------------------------------------------------------------------
    public float FontSize = 13f;
    public float SmallFontSize = 11f;
    public float HeadingFontSize = 15f;
    public float Rounding = 2f;
    public float FrameHeight = 22f;
    public float RowHeight = 22f;
    public float ButtonHeight = 26f;
    public float TitleBarHeight = 30f;
    public float WindowPadding = 10f;
    public float ItemSpacing = 4f;
    public float IndentWidth = 14f;
    public float ScrollbarWidth = 6f;
    public float LabelRatio = 0.42f;
    public float LabelMaxWidth = 150f;

    /// <summary>The default dark theme.</summary>
    public static Theme Dark() => new();

    /// <summary>A light theme: same sizes, light surfaces and dark text.</summary>
    public static Theme Light() => new()
    {
        Window = new(200, 200, 198), WindowBorder = new(150, 149, 144), TitleBar = new(190, 189, 184),
        Frame = new(242, 241, 236), FrameHover = new(248, 247, 243), FrameActive = new(255, 254, 250),
        Border = new(160, 158, 152), BorderHover = new(110, 108, 100),
        Header = new(186, 185, 180), HeaderHover = new(176, 175, 170), Separator = new(160, 159, 154),
        Text = new(28, 27, 23), TextStrong = new(10, 9, 5), TextDim = new(74, 72, 64), TextDisabled = new(126, 124, 114),
        Accent = new(214, 160, 20), AccentHover = new(150, 108, 0), AccentPressed = new(130, 94, 0), OnAccent = new(30, 24, 8),
        Button = new(226, 225, 220), ButtonHover = new(238, 237, 232), ButtonPressed = new(176, 175, 170),
        Selection = new(214, 160, 20, 110), Hover = new(0, 0, 0, 18), ScrollThumb = new(110, 108, 100, 150), Shadow = new(0, 0, 0, 60),
    };

    /// <summary>
    /// The default colours of a game's own UI (<c>UiCanvas</c>). They are apart from the editor's theme, so restyling the
    /// editor never changes how a game looks.
    /// </summary>
    public static readonly Theme Game = new()
    {
        Frame = new(18, 20, 24), FrameHover = new(24, 27, 32), Border = new(52, 57, 68), BorderHover = new(78, 86, 104),
        Text = new(228, 231, 238), TextDim = new(139, 146, 163), TextDisabled = new(92, 98, 112), Accent = new(76, 141, 255),
    };

    /// <summary>Copies every colour and size of <paramref name="source"/> into this theme, so a Gui that holds it is restyled in place.</summary>
    public void Apply(Theme source)
    {
        foreach (var field in typeof(Theme).GetFields())
            if (!field.IsStatic) field.SetValue(this, field.GetValue(source));
    }
}
