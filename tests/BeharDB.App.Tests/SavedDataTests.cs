using BeharDB.App.ViewModels;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using BeharDB.Providers.ContractTests;
using BeharDB.Storage;

namespace BeharDB.App.Tests;

/// <summary>The notice that the saved data stays when the app is removed, and deleting it from About.</summary>
public sealed class SavedDataTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "behardb-saved-" + Guid.NewGuid().ToString("N"));
    private readonly InMemorySecretStore _secrets = new();
    private readonly InMemoryAppSettingsStore _settings = new();
    private readonly ConnectionManager _manager;
    private readonly List<string> _questions = [];
    private bool _answer = true;
    private int _exits;

    public SavedDataTests()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "connections.json"), "[]");
        _manager = new ConnectionManager(new ProviderRegistry([new FakeDatabaseProvider()]), new InMemoryProfileStore(), _secrets);
        _manager.Save(new ConnectionProfile { Name = "shop", ProviderId = "fake", Password = "pw" });
        _manager.Save(new ConnectionProfile { Name = "reports", ProviderId = "fake", Password = "pw2" });
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private (MainViewModel Main, SavedDataViewModel Data) Create(bool noticeApplies = true)
    {
        var data = new SavedDataViewModel(_manager, _settings, _folder, noticeApplies);
        var main = new MainViewModel(_manager, savedData: data)
        {
            Confirm = q =>
            {
                _questions.Add(q);
                return Task.FromResult(_answer);
            },
        };
        data.Exit = () => _exits++;
        return (main, data);
    }

    [Fact]
    public void The_notice_shows_once_on_macOS_and_Linux_and_not_on_Windows()
    {
        var (_, data) = Create();
        Assert.True(data.IsNoticeVisible);
        Assert.Contains(_folder, data.NoticeText);
        Assert.Contains("Removing the app does not delete them", data.NoticeText);

        data.DismissNoticeCommand.Execute(null);

        Assert.False(data.IsNoticeVisible);
        Assert.False(Create().Data.IsNoticeVisible);
        _settings.Save(new AppSettings());
        Assert.False(Create(noticeApplies: false).Data.IsNoticeVisible);
    }

    [Fact]
    public void Choosing_a_theme_keeps_the_notice_dismissed()
    {
        _settings.Save(new AppSettings(SavedDataNoticeSeen: true));
        var appearance = new AppearanceViewModel(_settings, (_, _) => { });

        appearance.Modes.Single(m => m.Id == "dark").SelectCommand.Execute(null);

        Assert.Equal(new AppSettings("dark", "behar", SavedDataNoticeSeen: true), _settings.Load());
    }

    [Fact]
    public async Task Deleting_removes_the_connections_their_passwords_and_the_folder_and_closes_BeharDB()
    {
        var (_, data) = Create();

        await data.DeleteCommand.ExecuteAsync(null);

        Assert.StartsWith("Delete all your saved connections, their passwords and your settings?", Assert.Single(_questions));
        Assert.Empty(_manager.GetProfiles());
        Assert.Empty(_secrets.Values);
        Assert.False(Directory.Exists(_folder));
        Assert.Equal(1, _exits);
    }

    [Fact]
    public async Task Saying_no_deletes_nothing()
    {
        var (_, data) = Create();
        _answer = false;

        await data.DeleteCommand.ExecuteAsync(null);

        Assert.Equal(2, _manager.GetProfiles().Count);
        Assert.Equal(2, _secrets.Values.Count);
        Assert.True(Directory.Exists(_folder));
        Assert.Equal(0, _exits);
    }

    [Fact]
    public async Task Keeping_unsaved_changes_in_a_tab_deletes_nothing()
    {
        var (main, data) = Create();
        string script = Path.Combine(Path.GetTempPath(), $"behardb-saved-{Guid.NewGuid():N}.sql");
        File.WriteAllText(script, "select 1;");
        main.SelectedNode = main.Connections[0];
        main.PickSqlFile = () => Task.FromResult<string?>(script);
        await main.OpenSqlFileCommand.ExecuteAsync(null);
        File.Delete(script);
        var tab = Assert.IsType<QueryTabViewModel>(main.SelectedTab);
        tab.SqlText = "select 2;";
        Assert.True(main.HasUnsavedChanges);
        bool first = true;
        main.Confirm = q =>
        {
            _questions.Add(q);
            bool answer = first; // yes to deleting, no to losing the unsaved query
            first = false;
            return Task.FromResult(answer);
        };

        await data.DeleteCommand.ExecuteAsync(null);

        Assert.Equal(2, _questions.Count);
        Assert.StartsWith("Close BeharDB and lose the unsaved changes", _questions[1]);
        Assert.Equal(2, _manager.GetProfiles().Count);
        Assert.True(Directory.Exists(_folder));
        Assert.Equal(0, _exits);
    }
}
