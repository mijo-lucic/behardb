using Avalonia.Controls;
using BeharDB.App.ViewModels;

namespace BeharDB.App.Views;

/// <summary>
/// Closes a backup or restore dialog when its view model asks, with the status line as result,
/// and stops a running tool when the window is closed some other way.
/// </summary>
internal sealed class ToolDialogBinder(Window window)
{
    private ToolDialogViewModel? _viewModel;

    public void Bind(ToolDialogViewModel? viewModel)
    {
        if (_viewModel is not null)
        {
            _viewModel.CloseRequested -= Close;
        }
        _viewModel = viewModel;
        if (_viewModel is not null)
        {
            _viewModel.CloseRequested += Close;
        }
    }

    public void OnClosing() => _viewModel?.StopRun();

    private void Close(string? message) => window.Close(message);
}
