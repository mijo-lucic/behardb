using Avalonia.Controls;
using Avalonia.Interactivity;
using BeharDB.App.Services;

namespace BeharDB.App.Views;

public partial class AboutDialog : Window
{
    public AboutDialog()
    {
        InitializeComponent();
        VersionLabel.Text = $"Version {AssemblyVersion.Text}";
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
