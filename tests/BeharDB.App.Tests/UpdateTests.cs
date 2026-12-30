using BeharDB.App.Services;
using BeharDB.App.ViewModels;
using BeharDB.Core;
using BeharDB.Providers.ContractTests;

namespace BeharDB.App.Tests;

public class UpdateTests
{
    private sealed class FakeUpdater : IAppUpdater
    {
        public bool IsInstalled { get; set; } = true;
        public string CurrentVersion => "1.0.0";
        public string? Newest { get; set; }
        public Exception? FailWith { get; set; }
        public int Checks { get; private set; }
        public int Downloads { get; private set; }
        public int Restarts { get; private set; }

        public Task<string?> CheckAsync(CancellationToken ct = default)
        {
            Checks++;
            return FailWith is not null ? Task.FromException<string?>(FailWith) : Task.FromResult(Newest);
        }

        public Task DownloadAsync(CancellationToken ct = default)
        {
            Downloads++;
            return Task.CompletedTask;
        }

        public void ApplyAndRestart() => Restarts++;
    }

    private readonly FakeUpdater _updater = new();
    private readonly List<string> _status = [];

    private UpdateViewModel Create() => new(_updater) { Status = _status.Add };

    [Fact]
    public async Task New_version_is_downloaded_and_offered_in_a_banner()
    {
        _updater.Newest = "1.1.0";
        var update = Create();

        await update.CheckInBackgroundAsync();

        Assert.Equal((1, 1), (_updater.Checks, _updater.Downloads));
        Assert.True(update.IsBannerVisible);
        Assert.Equal("1.1.0", update.ReadyVersion);
        Assert.Contains("1.1.0", update.BannerText);
    }

    [Fact]
    public async Task Background_check_stays_quiet_when_there_is_nothing_new_or_it_fails()
    {
        var update = Create();
        await update.CheckInBackgroundAsync();
        _updater.FailWith = new HttpRequestException("no network");
        await update.CheckInBackgroundAsync();

        Assert.Empty(_status);
        Assert.False(update.IsBannerVisible);
        Assert.Equal(0, _updater.Downloads);
    }

    [Fact]
    public async Task Manual_check_says_what_it_found()
    {
        var update = Create();
        await update.CheckCommand.ExecuteAsync(null);
        Assert.Equal("BeharDB 1.0.0 is the newest version.", _status[^1]);

        _updater.FailWith = new HttpRequestException("no network");
        await update.CheckCommand.ExecuteAsync(null);
        Assert.Equal("Could not check for updates: no network", _status[^1]);
    }

    [Fact]
    public async Task A_build_that_is_not_installed_never_checks()
    {
        _updater.IsInstalled = false;
        var update = Create();

        await update.CheckInBackgroundAsync();
        await update.CheckCommand.ExecuteAsync(null);

        Assert.Equal(0, _updater.Checks);
        Assert.Contains("installed from a release", Assert.Single(_status));
    }

    [Fact]
    public async Task Later_hides_the_banner_and_later_checks_do_not_download_again()
    {
        _updater.Newest = "1.1.0";
        var update = Create();
        await update.CheckInBackgroundAsync();

        update.LaterCommand.Execute(null);
        await update.CheckInBackgroundAsync();
        Assert.False(update.IsBannerVisible);

        await update.CheckCommand.ExecuteAsync(null);
        Assert.True(update.IsBannerVisible);
        Assert.Equal((1, 1), (_updater.Checks, _updater.Downloads));
    }

    [Fact]
    public async Task Restart_asks_about_unsaved_changes_first()
    {
        _updater.Newest = "1.1.0";
        bool answer = false;
        var update = Create();
        update.ConfirmRestart = () => Task.FromResult(answer);
        await update.CheckInBackgroundAsync();

        await update.RestartCommand.ExecuteAsync(null);
        Assert.Equal(0, _updater.Restarts);

        answer = true;
        await update.RestartCommand.ExecuteAsync(null);
        Assert.Equal(1, _updater.Restarts);
    }

    [Fact]
    public void Main_window_shows_the_running_version()
    {
        var manager = new ConnectionManager(new ProviderRegistry([new FakeDatabaseProvider()]), new InMemoryProfileStore(), new InMemorySecretStore());

        var main = new MainViewModel(manager, _updater);

        Assert.Equal("BeharDB 1.0.0", main.Update.VersionText);
    }
}
