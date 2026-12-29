using Avalonia;
using SolciteHub.Core;

namespace SolciteHub;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // The new Hub of an update, started by the old one: no window, it only takes its place
        if (args is [SelfUpdate.ApplyArgument, var target, var pid] && int.TryParse(pid, out int old))
        {
            SelfUpdate.ApplyAndRestart(target, old);
            return;
        }
        LinkRegistration.Register(HubPaths.ForCurrentUser());
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
