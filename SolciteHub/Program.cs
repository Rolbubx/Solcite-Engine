using Avalonia;
using SolciteHub.Core;

namespace SolciteHub;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        LinkRegistration.Register(HubPaths.ForCurrentUser());
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
