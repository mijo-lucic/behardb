using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using BeharDB.App.ViewModels;

namespace BeharDB.App.Views;

public partial class QueryTabView : UserControl, ITabView
{
    private QueryTabViewModel? _viewModel;
    private SqlCompletionController? _completion;

    public QueryTabView()
    {
        InitializeComponent();

        EditorHighlighting.Install(Editor, "sql");
        AttachedToVisualTree += (_, _) => AttachCompletion();
        DetachedFromVisualTree += (_, _) => DetachCompletion();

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

    private void AttachCompletion()
    {
        if (_viewModel != null && this.IsAttachedToVisualTree())
            _completion ??= new SqlCompletionController(Editor, _viewModel, CompletionHint);
    }

    private void DetachCompletion()
    {
        _completion?.Dispose();
        _completion = null;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        DetachCompletion();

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
            AttachCompletion();
        }
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (_completion?.HandleKey(e) == true)
        {
            e.Handled = true;
            return;
        }
        bool run = e.Key == Key.F5 || (e.Key == Key.Enter && e.KeyModifiers == Shortcuts.Command);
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
