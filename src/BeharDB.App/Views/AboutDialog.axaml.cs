using Avalonia.Controls;
using Avalonia.Interactivity;
using BeharDB.App.Services;
using BeharDB.App.ViewModels;

namespace BeharDB.App.Views;

public partial class AboutDialog : Window
{
    public AboutDialog()
    {
        InitializeComponent();
        VersionLabel.Text = $"Version {AssemblyVersion.Text}";
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    /// <summary>Closes About first, so that the question is not a dialog over a dialog, and BeharDB can close after.</summary>
    private async void OnDeleteSavedDataClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SavedDataViewModel data)
        {
            Close();
            await data.DeleteCommand.ExecuteAsync(null);
        }
    }
}
