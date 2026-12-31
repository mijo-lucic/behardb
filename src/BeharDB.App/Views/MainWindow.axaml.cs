using System;
using System.Collections.Specialized;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BeharDB.App.ViewModels;
using BeharDB.Providers.Abstractions;
using CommunityToolkit.Mvvm.Input;

namespace BeharDB.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        KeyBindings.Add(new KeyBinding
        {
            Gesture = new KeyGesture(Key.F1),
            Command = new AsyncRelayCommand(ShowKeyboardShortcutsAsync),
        });
        Shortcuts.AddMacKeys(Tree.KeyBindings);

        // Use the same monitor as CenterScreen to size the first window before it is shown.
        if ((Screens.ScreenFromPoint(Position) ?? Screens.Primary) is { } screen)
        {
            var available = GetAvailableClientSize(this, screen);
            MinWidth = Math.Min(MinWidth, available.Width);
            MinHeight = Math.Min(MinHeight, available.Height);
            Width = Math.Min(Width, available.Width);
            Height = Math.Min(Height, available.Height);
        }
    }

    private MainViewModel? _connectionsOf;

    // A moved connection gets a new row, and the tree loses focus with the old one. Focus the new row,
    // so that the next Alt+Up moves the connection on.
    private void OnConnectionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Move && e.NewItems?[0] is { } moved)
        {
            Dispatcher.UIThread.Post(() => (Tree.ContainerFromItem(moved) as TreeViewItem)?.Focus(), DispatcherPriority.Loaded);
        }
    }

    // Window key bindings run before the editor can dismiss its completion popup.
    // Give focused controls first use of Escape and stop the tab only if it bubbles up.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None &&
            DataContext is MainViewModel { SelectedTab.StopCommand: { } stop } && stop.CanExecute(null))
        {
            e.Handled = true;
            stop.Execute(null);
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is MainViewModel vm)
        {
            vm.ShowConnectionDialog = dialogVm =>
                ShowFittedDialogAsync<ConnectionProfile?>(new ConnectionDialog { DataContext = dialogVm });
            vm.ShowBackupDialog = dialogVm =>
                ShowFittedDialogAsync<string?>(new BackupDialog { DataContext = dialogVm });
            vm.ShowRestoreDialog = dialogVm =>
                ShowFittedDialogAsync<string?>(new RestoreDialog { DataContext = dialogVm });
            vm.Confirm = ConfirmAsync;
            vm.AskText = AskTextAsync;
            vm.FocusSelectedTab = FocusSelectedTab;
            vm.PickSqlFile = PickSqlFileAsync;
            vm.PickSaveSqlFile = PickSaveSqlFileAsync;
            if (vm.SavedData is { } savedData)
            {
                savedData.Exit = () =>
                {
                    _mayClose = true;
                    Close();
                };
            }
        }

        if (_connectionsOf is not null)
        {
            _connectionsOf.Connections.CollectionChanged -= OnConnectionsChanged;
        }
        _connectionsOf = DataContext as MainViewModel;
        if (_connectionsOf is not null)
        {
            _connectionsOf.Connections.CollectionChanged += OnConnectionsChanged;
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

    private async void OnKeyboardShortcutsClick(object? sender, RoutedEventArgs e) => await ShowKeyboardShortcutsAsync();

    private Task ShowKeyboardShortcutsAsync() => ShowFittedDialogAsync<object?>(new HelpDialog());

    private async void OnAboutClick(object? sender, RoutedEventArgs e) =>
        await ShowFittedDialogAsync<object?>(new AboutDialog { DataContext = (DataContext as MainViewModel)?.SavedData });

    private Task<TResult> ShowFittedDialogAsync<TResult>(Window dialog)
    {
        if ((Screens.ScreenFromWindow(this) ?? Screens.Primary) is { } screen)
        {
            var available = GetAvailableClientSize(dialog, screen);
            dialog.MaxWidth = available.Width;
            dialog.MaxHeight = available.Height;
        }

        return dialog.ShowDialog<TResult>(this);
    }

    private static Size GetAvailableClientSize(Window window, Screen screen)
    {
        // Reserve room for the native frame, which may not be measured until the window opens.
        var frame = window.FrameSize is { } frameSize ? frameSize - window.ClientSize : default;
        return new Size(
            Math.Max(1, Math.Floor(screen.WorkingArea.Width / screen.Scaling - Math.Max(16, frame.Width))),
            Math.Max(1, Math.Floor(screen.WorkingArea.Height / screen.Scaling - Math.Max(48, frame.Height))));
    }

    private static readonly FilePickerFileType SqlScripts = new("SQL scripts") { Patterns = ["*.sql"] };

    private async Task<string?> PickSqlFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open SQL file",
            FileTypeFilter = [SqlScripts, FilePickerFileTypes.All],
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private async Task<string?> PickSaveSqlFileAsync(string name)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save SQL file",
            SuggestedFileName = name,
            DefaultExtension = "sql",
            FileTypeChoices = [SqlScripts, FilePickerFileTypes.All],
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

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

        return ShowFittedDialogAsync<bool>(dialog);
    }

    private Task<string?> AskTextAsync(string prompt)
    {
        var dialog = new Window
        {
            Title = "BeharDB",
            Width = 400,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };

        var text = new TextBox();
        var ok = new Button { Content = "OK", Classes = { "accent" }, IsDefault = true };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        ok.Click += (_, _) => dialog.Close(text.Text);
        cancel.Click += (_, _) => dialog.Close(null);
        dialog.Opened += (_, _) => text.Focus();

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap },
                text,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Margin = new Thickness(0, 4, 0, 0),
                    Children = { ok, cancel },
                },
            },
        };

        return ShowFittedDialogAsync<string?>(dialog);
    }
}
