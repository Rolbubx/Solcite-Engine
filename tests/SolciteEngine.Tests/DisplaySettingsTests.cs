using SolciteEngine.Editor;

namespace SolciteEngine.Tests;

public class DisplaySettingsTests
{
    [Fact]
    public void Old_build_files_keep_a_window_with_vsync()
    {
        var settings = System.Text.Json.JsonSerializer.Deserialize<BuildSettings>("{}")!;
        Assert.False(settings.Fullscreen);
        Assert.Equal((0, 0), (settings.Width, settings.Height));
        Assert.True(settings.VSync);
    }
}
