using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SolciteHub.Core;

namespace SolciteHub;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) 
            desktop.MainWindow = desktop.Args?.FirstOrDefault(PackageLink.IsLink) is { } link
                ? new AddPackageWindow(HubPaths.ForCurrentUser(), link)
                : new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }
}
