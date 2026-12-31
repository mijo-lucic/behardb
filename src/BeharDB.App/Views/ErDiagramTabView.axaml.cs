using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using BeharDB.App.ViewModels;

namespace BeharDB.App.Views;

public partial class ErDiagramTabView : UserControl, ITabView
{
    public ErDiagramTabView()
    {
        InitializeComponent();
        Canvas.TableOpened += table => (DataContext as ErDiagramTabViewModel)?.Open(table);
    }

    public void FocusContent() => Canvas.Focus();

    private void OnFitClick(object? sender, RoutedEventArgs e) => Canvas.FitToView();

    private void OnZoomInClick(object? sender, RoutedEventArgs e) => Canvas.ZoomIn();

    private void OnZoomOutClick(object? sender, RoutedEventArgs e) => Canvas.ZoomOut();

    private void OnActualSizeClick(object? sender, RoutedEventArgs e) => Canvas.ActualSize();

    private async void OnSaveImageClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ErDiagramTabViewModel tab || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save diagram image",
            SuggestedFileName = $"{tab.Schema}.png",
            DefaultExtension = "png",
            FileTypeChoices = [FilePickerFileTypes.ImagePng],
            ShowOverwritePrompt = true,
        });
        if (file?.TryGetLocalPath() is not { } path)
        {
            return;
        }
        try
        {
            Canvas.SaveImage(path);
            tab.StatusText = $"Saved the diagram to {path}.";
        }
        catch (Exception ex)
        {
            tab.StatusText = $"Could not save the image: {ex.Message}";
        }
    }
}
