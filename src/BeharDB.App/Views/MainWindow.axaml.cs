using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BeharDB.App.ViewModels;
using BeharDB.Providers.Abstractions;

namespace BeharDB.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is MainViewModel vm)
        {
            vm.ShowConnectionDialog = dialogVm =>
                new ConnectionDialog { DataContext = dialogVm }.ShowDialog<ConnectionProfile?>(this);
            vm.ShowBackupDialog = dialogVm =>
                new BackupDialog { DataContext = dialogVm }.ShowDialog<string?>(this);
            vm.ShowRestoreDialog = dialogVm =>
                new RestoreDialog { DataContext = dialogVm }.ShowDialog<string?>(this);
            vm.Confirm = ConfirmAsync;
            vm.FocusSelectedTab = FocusSelectedTab;
        }
    }

    private bool _mayClose;

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_mayClose && DataContext is MainViewModel { HasUnsavedChanges: true } vm)
        {
            e.Cancel = true; // the question takes time, and closing cannot wait for it
            _ = CloseAfterAskingAsync(vm);
        }
        base.OnClosing(e);
    }

    private async Task CloseAfterAskingAsync(MainViewModel vm)
    {
        if (await vm.ConfirmExitAsync())
        {
            _mayClose = true;
            Close();
        }
    }

    /// <summary>Moves focus into the selected tab, so typing and F5 go there and not to the tree.</summary>
    private void FocusSelectedTab()
    {
        // Wait until the tab's view has been created.
        Dispatcher.UIThread.Post(
            () => this.GetVisualDescendants().OfType<ITabView>().FirstOrDefault()?.FocusContent(),
            DispatcherPriority.Background);
    }

    private void OnTreeDoubleTapped(object? sender, TappedEventArgs e)
    {
        // Use the row under the pointer, not the selection: the click may be beside the rows.
        var row = (e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true);
        if (DataContext is MainViewModel vm && row?.DataContext is TreeNodeViewModel node && vm.OpenTableDataCommand.CanExecute(node))
        {
            vm.OpenTableDataCommand.Execute(node);
            e.Handled = true;
        }
    }

    private async void OnHelpClick(object? sender, RoutedEventArgs e) => await new HelpDialog().ShowDialog(this);

    private Task<bool> ConfirmAsync(string question)
    {
        var dialog = new Window
        {
            Title = "BeharDB",
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };

        var yes = new Button { Content = "Yes" };
        var no = new Button { Content = "No", IsCancel = true, IsDefault = true };
        yes.Click += (_, _) => dialog.Close(true);
        no.Click += (_, _) => dialog.Close(false);

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 16,
            Children =
            {
                new TextBlock { Text = question, MaxWidth = 420, TextWrapping = TextWrapping.Wrap },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { yes, no },
                },
            },
        };

        return dialog.ShowDialog<bool>(this);
    }
}
