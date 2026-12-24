using Avalonia.Controls;
using SolciteHub.Core;

namespace SolciteHub;

/// <summary>What a <c>solcite://</c> link opens instead of the Hub: it asks, and only the button adds the package to the list.</summary>
public partial class AddPackageWindow : Window
{
    public AddPackageWindow() : this(HubPaths.ForCurrentUser(), "") { }

    public AddPackageWindow(HubPaths paths, string link)
    {
        InitializeComponent();
        CloseButton.Click += (_, _) => Close();

        if (PackageLink.ParseAdd(link) is not { } repo)
        {
            Finish("This link is not valid", "Nothing was added. A package link looks like solcite://add?repo=owner/name.");
            RepoBox.IsVisible = false;
            return;
        }

        Repo.Text = repo;
        var packages = new MyPackages(paths);
        try
        {
            if (packages.Contains(repo)) { Finish("Already in My packages", "You can install it from the Packages window of the editor."); return; }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Finish("Could not read My packages", e.Message); return; }

        Message.Text = $"A link asks to add github.com/{repo} to your list. This installs nothing: you choose that later, project by project, in the editor's Packages window.";
        AddButton.Click += (_, _) =>
        {
            try
            {
                packages.Add(repo);
                Finish("Added to My packages", "Open the Packages window of the editor to install it in a project.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Finish("Could not add it", e.Message); }
        };
    }

    private void Finish(string heading, string message)
    {
        Heading.Text = heading;
        Message.Text = message;
        AddButton.IsVisible = false;
        CloseButton.Content = "Close";
    }
}
