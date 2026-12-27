using Avalonia.Controls;

namespace SolciteHub;

/// <summary>A question with a yes and a no.</summary>
public partial class AskWindow : Window
{
    public AskWindow()
    {
        InitializeComponent();
        YesButton.Click += (_, _) => Close(true);
        NoButton.Click += (_, _) => Close(false);
    }

    /// <summary>True for yes; closing the window means no.</summary>
    public static Task<bool> ShowAsync(Window owner, string question, string explanation, string yes)
    {
        var window = new AskWindow();
        window.Question.Text = question;
        window.Explanation.Text = explanation;
        window.YesButton.Content = yes;
        return window.ShowDialog<bool>(owner);
    }
}
