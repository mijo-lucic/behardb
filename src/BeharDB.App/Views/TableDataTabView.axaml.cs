using System;
using System.ComponentModel;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Input;
using BeharDB.App.ViewModels;

namespace BeharDB.App.Views;

public partial class TableDataTabView : UserControl, ITabView
{
    private const int SqlRow = 2;

    private TableDataTabViewModel? _viewModel;
    private GridLength _sqlHeight = new(150);

    public TableDataTabView()
    {
        InitializeComponent();
        ResultSet.KeyDown += OnResultSetKeyDown;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }
        _viewModel = DataContext as TableDataTabViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
        ShowOrHideSql();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TableDataTabViewModel.IsSqlVisible))
        {
            ShowOrHideSql();
            if (_viewModel!.IsSqlVisible)
            {
                (SqlHost.Content as SqlPaneView)?.FocusEditor();
            }
        }
    }

    private void ShowOrHideSql()
    {
        bool show = _viewModel?.IsSqlVisible == true;
        var row = Layout.RowDefinitions[SqlRow];
        if (show && SqlHost.Content is null)
        {
            SqlHost.Content = new SqlPaneView();
            row.Height = _sqlHeight;
        }
        else if (!show && SqlHost.Content is not null)
        {
            SqlHost.Content = null;
            _sqlHeight = row.Height; // the user may have dragged the splitter
            row.Height = GridLength.Auto;
        }
    }

    /// <summary>
    /// Not key bindings: those run before the cell editor sees the key, and Delete would then delete
    /// the row while its text is being edited.
    /// </summary>
    private void OnResultSetKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not TableDataTabViewModel vm)
        {
            return;
        }

        if (e.Key == Key.G && e.KeyModifiers == Shortcuts.Command)
        {
            e.Handled = ResultSet.FollowCurrentLink();
            return;
        }

        ICommand? command = (e.Key, e.KeyModifiers) switch
        {
            var (key, modifiers) when Shortcuts.IsDelete(key, modifiers) && !ResultSet.IsEditingCell => vm.DeleteRowsCommand,
            var (key, modifiers) when Shortcuts.IsInsert(key, modifiers) => vm.AddRowCommand,
            (Key.D0 or Key.NumPad0, var modifiers) when modifiers == Shortcuts.Command => vm.SetNullCommand,
            _ => null,
        };
        if (command?.CanExecute(null) == true)
        {
            command.Execute(null);
            e.Handled = true;
        }
    }

    public void FocusContent() => ResultSet.FocusGrid();
}
