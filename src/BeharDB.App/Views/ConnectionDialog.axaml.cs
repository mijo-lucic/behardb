using System;
using Avalonia.Controls;
using BeharDB.App.ViewModels;

namespace BeharDB.App.Views;

public partial class ConnectionDialog : Window
{
    private ConnectionDialogViewModel? _viewModel;

    public ConnectionDialog()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_viewModel is not null)
        {
            _viewModel.CloseRequested -= Close;
        }
        _viewModel = DataContext as ConnectionDialogViewModel;
        if (_viewModel is not null)
        {
            _viewModel.CloseRequested += Close;
        }
    }
}
