using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace BeharDB.App.Views;

public partial class AboutDialog : Window
{
    public AboutDialog()
    {
        InitializeComponent();

        var assembly = typeof(AboutDialog).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString()
            ?? "unknown";
        VersionLabel.Text = $"Version {version.Split('+', 2)[0]}";
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
