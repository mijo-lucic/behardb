using System;
using System.ComponentModel;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using BeharDB.App.ViewModels;

namespace BeharDB.App.Views;

/// <summary>The SQL behind the rows of a table data tab, in an editor.</summary>
public partial class SqlPaneView : UserControl
{
    private TableDataTabViewModel? _viewModel;

    public SqlPaneView()
    {
        InitializeComponent();
        EditorHighlighting.Install(Editor, "sql");

        // The editor is not bindable: copy its text to the view model as it changes.
        Editor.TextChanged += (_, _) =>
        {
            if (_viewModel is not null)
            {
                _viewModel.SqlText = Editor.Text;
            }
        };

        // As in QueryTabView: swallowed also while loading, so that Ctrl+Enter does not add a line.
        Editor.AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>Call after adding the view, which gets its layout, and can take the focus, only later.</summary>
    public void FocusEditor() => Dispatcher.UIThread.Post(() => Editor.TextArea.Focus(), DispatcherPriority.Background);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        // Detach first so loading the new tab's text is not written back to the old tab.
        _viewModel = null;
        if (DataContext is TableDataTabViewModel viewModel)
        {
            Editor.Text = viewModel.SqlText;
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel = viewModel;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TableDataTabViewModel.SqlText) && Editor.Text != _viewModel!.SqlText)
        {
            Editor.Document.Text = _viewModel.SqlText; // unlike Editor.Text, this can be undone
        }
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        bool run = e.Key == Key.F5 || (e.Key == Key.Enter && e.KeyModifiers == Shortcuts.Command);
        ICommand? command = run ? _viewModel.PrimaryCommand : e.Key == Key.Escape ? _viewModel.StopCommand : null;
        if (command?.CanExecute(null) == true)
        {
            command.Execute(null);
            e.Handled = true;
        }
        e.Handled |= run;
    }
}
