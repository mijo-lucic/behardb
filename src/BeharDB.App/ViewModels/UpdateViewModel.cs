using System;
using System.Threading;
using System.Threading.Tasks;
using BeharDB.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BeharDB.App.ViewModels;

/// <summary>
/// Looks for a new version when BeharDB starts and then every few hours, or when asked. A new
/// version is downloaded in the background; a banner then offers to restart into it. Left alone,
/// it is installed the next time BeharDB starts.
/// </summary>
public sealed partial class UpdateViewModel : ViewModelBase
{
    private readonly IAppUpdater _updater;

    public UpdateViewModel(IAppUpdater updater)
    {
        _updater = updater;
    }

    /// <summary>The running version, for the status bar.</summary>
    public string VersionText => $"BeharDB {_updater.CurrentVersion}";

    /// <summary>The version that was found and downloaded, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BannerText))]
    public partial string? ReadyVersion { get; private set; }

    [ObservableProperty]
    public partial bool IsBannerVisible { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand))]
    public partial bool IsBusy { get; private set; }

    public string BannerText =>
        $"BeharDB {ReadyVersion} is ready. Restart now, or it is installed the next time you start BeharDB.";

    /// <summary>Set by the main view model: shows a line in the status bar.</summary>
    public Action<string>? Status { get; set; }

    /// <summary>Set by the main view model: asks before tabs with unsaved changes are closed. Returns true to go on.</summary>
    public Func<Task<bool>>? ConfirmRestart { get; set; }

    private bool CanCheck => !IsBusy;

    /// <summary>Looks for a new version now and says what it found.</summary>
    [RelayCommand(CanExecute = nameof(CanCheck))]
    private Task CheckAsync() => CheckCoreAsync(reportResult: true, CancellationToken.None);

    /// <summary>Looks for a new version without a word unless one is found.</summary>
    public Task CheckInBackgroundAsync(CancellationToken ct = default) => CheckCoreAsync(reportResult: false, ct);

    /// <summary>Checks now, then at each interval, until cancelled.</summary>
    public async Task RunPeriodicChecksAsync(TimeSpan interval, CancellationToken ct)
    {
        try
        {
            await CheckInBackgroundAsync(ct);
            using var timer = new PeriodicTimer(interval);
            while (await timer.WaitForNextTickAsync(ct))
            {
                await CheckInBackgroundAsync(ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task CheckCoreAsync(bool reportResult, CancellationToken ct)
    {
        if (IsBusy)
        {
            return;
        }
        if (ReadyVersion is not null)
        {
            // Already downloaded: asking again only brings the banner back.
            IsBannerVisible |= reportResult;
            return;
        }
        if (!_updater.IsInstalled)
        {
            if (reportResult)
            {
                Status?.Invoke("Only BeharDB installed from a release can update itself.");
            }
            return;
        }

        IsBusy = true;
        try
        {
            if (reportResult)
            {
                Status?.Invoke("Checking for updates…");
            }
            string? version = await _updater.CheckAsync(ct);
            if (version is null)
            {
                if (reportResult)
                {
                    Status?.Invoke($"BeharDB {_updater.CurrentVersion} is the newest version.");
                }
                return;
            }

            if (reportResult)
            {
                Status?.Invoke($"Downloading BeharDB {version}…");
            }
            await _updater.DownloadAsync(ct);
            ReadyVersion = version;
            IsBannerVisible = true;
            Status?.Invoke($"BeharDB {version} is ready to install.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // A check in the background fails quietly, for example without a network; the next one tries again.
            if (reportResult)
            {
                Status?.Invoke($"Could not check for updates: {ex.Message}");
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Restarts into the downloaded version, after asking about unsaved changes.</summary>
    [RelayCommand]
    private async Task RestartAsync()
    {
        if (ReadyVersion is null || (ConfirmRestart is not null && !await ConfirmRestart()))
        {
            return;
        }
        _updater.ApplyAndRestart();
    }

    /// <summary>Hides the banner; the update is installed the next time BeharDB starts.</summary>
    [RelayCommand]
    private void Later() => IsBannerVisible = false;
}
