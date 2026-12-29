using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using BeharDB.App.ViewModels;

namespace BeharDB.App.Views;

public partial class QueryTabView : UserControl, ITabView
{
    private QueryTabViewModel? _viewModel;

    public QueryTabView()
    {
        InitializeComponent();

        SqlHighlighting.Install(Editor);

        // The editor is not bindable: copy its text to the view model as it changes.
        Editor.TextChanged += (_, _) =>
        {
            if (_viewModel is not null)
            {
                _viewModel.SqlText = Editor.Text;
            }
        };

        // MainWindow has the same keys for when focus is elsewhere. Here they are also swallowed while
        // a query is running, so that Ctrl+Enter does not add a line to the script.
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
    }

    public void FocusContent() => Editor.TextArea.Focus();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_viewModel is not null)
        {
            _viewModel.GetSelectedText = null;
        }

        // Detach first so loading the new tab's text is not written back to the old tab.
        _viewModel = null;
        if (DataContext is QueryTabViewModel viewModel)
        {
            Editor.Text = viewModel.SqlText;
            viewModel.GetSelectedText = () => Editor.SelectedText;
            _viewModel = viewModel;
        }
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        bool run = e.Key == Key.F5 || (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control);
        if (run && _viewModel is { } viewModel)
        {
            e.Handled = true;
            if (viewModel.RunCommand.CanExecute(null))
            {
                viewModel.RunCommand.Execute(null);
            }
        }
        else if (e.Key == Key.Escape && _viewModel?.CancelCommand.CanExecute(null) == true)
        {
            e.Handled = true;
            _viewModel.CancelCommand.Execute(null);
        }
    }
}
