using Avalonia.Controls;
using Avalonia.Media;

namespace BeharDB.App.Views;

/// <summary>One step of the quick guide on the home page.</summary>
public sealed class GuideStep
{
    public Geometry? Icon { get; set; }

    public string Title { get; set; } = "";

    /// <summary>The shortcut, or empty. Keep in step with <see cref="HelpDialog.Shortcuts"/>.</summary>
    public string Keys { get => _keys; set => _keys = Shortcuts.ForDisplay(value); }

    private string _keys = "";

    public string Details { get => _details; set => _details = Shortcuts.ForProse(value); }

    private string _details = "";
}

/// <summary>The home page: a quick guide and what is new. Shown while no tab is open, and in the Home tab.</summary>
public partial class HomeView : UserControl
{
    public HomeView()
    {
        InitializeComponent();
    }
}
