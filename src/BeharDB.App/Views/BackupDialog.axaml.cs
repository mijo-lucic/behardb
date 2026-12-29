using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using BeharDB.App.ViewModels;

namespace BeharDB.App.Views;

public partial class BackupDialog : Window
{
    private readonly ToolDialogBinder _binder;

    public BackupDialog()
    {
        InitializeComponent();
        _binder = new ToolDialogBinder(this);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _binder.Bind(DataContext as ToolDialogViewModel);
        if (DataContext is BackupDialogViewModel vm)
        {
            vm.PickFolder = PickFolderAsync;
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        _binder.OnClosing();
        base.OnClosing(e);
    }

    private async Task<string?> PickFolderAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Folder for the backup" });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }
}
