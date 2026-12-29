using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace SolciteHub;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (desktop.Args?.FirstOrDefault(Core.PackageLink.IsLink) is { } link)
                desktop.MainWindow = new AddPackageWindow(Core.HubPaths.ForCurrentUser(), link);
            else
            {
                var window = new MainWindow();
                if (desktop.Args is [Core.SelfUpdate.FailedArgument, var error]) window.UpdateFailed(error);
                desktop.MainWindow = window;
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
