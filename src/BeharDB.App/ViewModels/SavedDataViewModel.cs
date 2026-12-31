using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BeharDB.Core;
using BeharDB.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BeharDB.App.ViewModels;

/// <summary>
/// Where BeharDB keeps the saved connections, their passwords and the settings, and how to delete them.
/// Uninstalling on Windows asks about them (see UninstallCleanup). On macOS and Linux the app is removed
/// by deleting it, which runs no code of BeharDB, so a notice says once that the data stays, and About
/// offers to delete it first.
/// </summary>
public sealed partial class SavedDataViewModel : ViewModelBase
{
    private readonly ConnectionManager _manager;
    private readonly IAppSettingsStore _settings;

    /// <param name="folder">The folder with connections.json, secrets and settings.json.</param>
    /// <param name="noticeApplies">True where uninstalling does not ask about the data: macOS and Linux.</param>
    public SavedDataViewModel(ConnectionManager manager, IAppSettingsStore settings, string folder, bool noticeApplies)
    {
        _manager = manager;
        _settings = settings;
        Folder = folder;
        IsNoticeVisible = noticeApplies && !settings.Load().SavedDataNoticeSeen;
    }

    public string Folder { get; }

    public string NoticeText =>
        $"BeharDB keeps your saved connections, their passwords and your settings in {Folder}. Removing the app does not delete them: " +
        "to delete them, choose Delete saved data in About BeharDB before you remove it.";

    public string AboutText => $"Your saved connections, their passwords and your settings are kept in {Folder}.";

    [ObservableProperty]
    public partial bool IsNoticeVisible { get; set; }

    /// <summary>Set by the main view model: asks a yes or no question.</summary>
    public Func<string, Task<bool>>? Confirm { get; set; }

    /// <summary>Set by the main view model: asks about unsaved changes and returns false to stay open.</summary>
    public Func<Task<bool>>? ConfirmExit { get; set; }

    /// <summary>Set by the window: closes BeharDB without asking again.</summary>
    public Action? Exit { get; set; }

    /// <summary>Set by the main view model: shows a line in the status bar.</summary>
    public Action<string>? Status { get; set; }

    [RelayCommand]
    private void DismissNotice()
    {
        IsNoticeVisible = false;
        try
        {
            _settings.Save(_settings.Load() with { SavedDataNoticeSeen = true });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Then the notice comes again next time, which is no harm.
        }
    }

    /// <summary>
    /// Deletes every saved connection with its password, wherever the system keeps it, and then the folder,
    /// and closes BeharDB, which would otherwise write its settings there again.
    /// </summary>
    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (Confirm is null || !await Confirm(
                $"Delete all your saved connections, their passwords and your settings?\n\n{Folder}\n\n" +
                "This cannot be undone. BeharDB closes afterwards."))
        {
            return;
        }
        if (ConfirmExit is not null && !await ConfirmExit())
        {
            return;
        }
        try
        {
            // One by one, so that passwords in the keychain or keyring go too, not only the files.
            foreach (var profile in _manager.GetProfiles().ToList())
            {
                _manager.Delete(profile);
            }
            if (Directory.Exists(Folder))
            {
                Directory.Delete(Folder, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Status?.Invoke($"Could not delete all saved data: {e.Message} Delete {Folder} yourself.");
            return;
        }
        Exit?.Invoke();
    }
}
