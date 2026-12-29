using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using BeharDB.App.ViewModels;

namespace BeharDB.App.Views;

public partial class RestoreDialog : Window
{
    private readonly ToolDialogBinder _binder;

    public RestoreDialog()
    {
        InitializeComponent();
        _binder = new ToolDialogBinder(this);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _binder.Bind(DataContext as ToolDialogViewModel);
        if (DataContext is RestoreDialogViewModel vm)
        {
            vm.PickFile = PickFileAsync;
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        _binder.OnClosing();
        base.OnClosing(e);
    }

    private async Task<string?> PickFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Backup to restore",
            FileTypeFilter =
            [
                new FilePickerFileType("Backups") { Patterns = ["*.sql", "*.backup", "*.dump"] },
                FilePickerFileTypes.All,
            ],
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }
}
