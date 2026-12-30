using BeharDB.App.ViewModels;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using BeharDB.Providers.ContractTests;

namespace BeharDB.App.Tests;

public sealed class BackupDialogTests : IDisposable
{
    private readonly FakeDatabaseProvider _provider = new();
    private readonly ConnectionManager _manager;
    private readonly ConnectionProfile _profile;
    private readonly string _folder = Directory.CreateTempSubdirectory("behardb-backup-").FullName;

    public BackupDialogTests()
    {
        _manager = new ConnectionManager(new ProviderRegistry([_provider]), new InMemoryProfileStore(), new InMemorySecretStore());
        var profile = new ConnectionProfile { Name = "prod", ProviderId = "fake", Host = "h", Database = "shop", Password = "pw" };
        _manager.Save(profile);
        _profile = _manager.GetProfiles().Single();
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Backup_defaults_to_a_dated_sql_file_in_the_user_folder()
    {
        var dialog = new BackupDialogViewModel(_manager, _profile, new DateTime(2026, 12, 29, 11, 39, 0));

        Assert.Equal("dump-shop-prod-202612291139.sql", dialog.FileName);
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), dialog.Folder);
        Assert.Equal(@"C:\fake\bin", dialog.ToolsDirectory);
        Assert.False(dialog.IsError);
    }

    [Theory]
    [InlineData("Shop Staging", "shop", "dump-shop-Staging-202612291139")]
    [InlineData("Shop Demo EU", "shop", "dump-shop-Demo-EU-202612291139")]
    [InlineData("shop", "shop", "dump-shop-202612291139")]
    [InlineData("Shop DEV", "shop_dev", "dump-shop_dev-202612291139")]
    [InlineData("Local", null, "dump-postgres-Local-202612291139")]
    [InlineData("Shop (dev)", "shop", "dump-shop-dev-202612291139")]
    [InlineData("a/b c", "my/shop", "dump-my_shop-a-b-c-202612291139")]
    public void File_name_tells_the_connection_without_repeating_the_database(string connection, string? database, string expected)
    {
        var profile = new ConnectionProfile { Name = connection, ProviderId = "fake", Database = database };

        Assert.Equal(expected, BackupDialogViewModel.DefaultFileName(profile, new DateTime(2026, 12, 29, 11, 39, 0)));
    }

    [Theory]
    [InlineData("Shop", "production", "dump-shop-PROD-202612291139")] // the name tells nothing more than the database
    [InlineData("Client A", "staging", "dump-shop-STAGE-202612291139")] // nor which environment
    [InlineData("Shop STG", "staging", "dump-shop-STG-202612291139")] // the name says it: not both
    [InlineData("Shop prod", "production", "dump-shop-prod-202612291139")]
    [InlineData("Shop Live EU", "production", "dump-shop-Live-EU-202612291139")]
    [InlineData("Client A", null, "dump-shop-Client-A-202612291139")] // no environment marked
    [InlineData("Client A", "unknown", "dump-shop-Client-A-202612291139")] // one from a newer version
    public void File_name_takes_the_environment_when_the_connection_name_does_not_tell_it(string connection, string? environment, string expected)
    {
        var profile = new ConnectionProfile { Name = connection, ProviderId = "fake", Database = "shop", Environment = environment };

        Assert.Equal(expected, BackupDialogViewModel.DefaultFileName(profile, new DateTime(2026, 12, 29, 11, 39, 0)));
    }

    [Fact]
    public async Task Schemas_without_access_start_unchecked_and_only_the_checked_ones_are_backed_up()
    {
        _provider.BackupSchemas.AddRange([new("sales", true), new("sales_archive", false), new("public", true)]);
        var dialog = new BackupDialogViewModel(_manager, _profile) { Folder = _folder, FileName = "b.sql" };

        await dialog.LoadSchemasAsync();

        Assert.Equal(["sales", "sales_archive (no access)", "public"], dialog.Schemas.Select(s => s.Label));
        Assert.Equal([true, false, true], dialog.Schemas.Select(s => s.IsSelected));
        Assert.Contains("no access", dialog.SchemasText);

        await dialog.BackupCommand.ExecuteAsync(null);
        Assert.Equal(["sales", "public"], Assert.Single(_provider.Backups).Request.Schemas);
    }

    [Fact]
    public async Task Every_schema_checked_backs_up_the_whole_database_and_none_is_refused()
    {
        _provider.BackupSchemas.AddRange([new("app", true), new("public", true)]);
        var dialog = new BackupDialogViewModel(_manager, _profile) { Folder = _folder, FileName = "b.sql" };
        await dialog.LoadSchemasAsync();

        dialog.SelectNoSchemasCommand.Execute(null);
        await dialog.BackupCommand.ExecuteAsync(null);
        Assert.Empty(_provider.Backups);
        Assert.True(dialog.IsError);
        Assert.Contains("at least one schema", dialog.StatusText);

        dialog.SelectAllSchemasCommand.Execute(null);
        await dialog.BackupCommand.ExecuteAsync(null);
        Assert.Null(Assert.Single(_provider.Backups).Request.Schemas);
    }

    [Fact]
    public async Task Schemas_that_cannot_be_read_leave_the_whole_database_to_back_up()
    {
        _provider.FailWith = new InvalidOperationException("no route to host");
        var dialog = new BackupDialogViewModel(_manager, _profile);

        await dialog.LoadSchemasAsync();

        Assert.False(dialog.HasSchemas);
        Assert.True(dialog.ShowsSchemas);
        Assert.Contains("whole database", dialog.SchemasText);
    }

    [Fact]
    public void Changing_the_format_changes_only_the_extension()
    {
        var dialog = new BackupDialogViewModel(_manager, _profile) { FileName = "mine.sql" };

        dialog.SelectedFormat = dialog.Formats.Single(f => f.Format == BackupFormat.Archive);
        Assert.Equal("mine.backup", dialog.FileName);

        dialog.FileName = "mine.dump";
        dialog.SelectedFormat = dialog.Formats.Single(f => f.Format == BackupFormat.PlainSql);
        Assert.Equal("mine.dump", dialog.FileName);
    }

    [Theory]
    [InlineData("", "x.sql", "Choose a folder")]
    [InlineData(@"C:\no\such\folder\behardb", "x.sql", "does not exist")]
    [InlineData(null, "", "Give the backup file a name")]
    [InlineData(null, "a/b.sql", "characters")] // the one character no system allows in a name
    public void Unusable_folder_or_name_is_reported(string? folder, string name, string message)
    {
        var dialog = new BackupDialogViewModel(_manager, _profile) { Folder = folder ?? _folder, FileName = name };

        Assert.Null(dialog.BuildPath(out string? error));
        Assert.Contains(message, error);
    }

    [Fact]
    public async Task Backup_runs_with_the_stored_password_and_closes_with_a_status_line()
    {
        string? closed = null;
        var dialog = new BackupDialogViewModel(_manager, _profile) { Folder = _folder, FileName = "b.backup", SkipOwnership = true };
        dialog.SelectedFormat = dialog.Formats.Single(f => f.Format == BackupFormat.Archive);
        dialog.CloseRequested += m => closed = m;

        await dialog.BackupCommand.ExecuteAsync(null);

        var (profile, request) = Assert.Single(_provider.Backups);
        Assert.Equal("pw", profile.Password);
        Assert.Equal(Path.Combine(_folder, "b.backup"), request.FilePath);
        Assert.Equal(BackupFormat.Archive, request.Format);
        Assert.True(request.SkipOwnership);
        Assert.Equal(@"C:\fake\bin", request.ToolsDirectory);
        Assert.Contains("b.backup", closed);
    }

    [Fact]
    public async Task Existing_file_is_replaced_only_after_asking()
    {
        File.WriteAllText(Path.Combine(_folder, "b.sql"), "old");
        string? question = null;
        var dialog = new BackupDialogViewModel(_manager, _profile)
        {
            Folder = _folder,
            FileName = "b.sql",
            Confirm = q => { question = q; return Task.FromResult(false); },
        };

        await dialog.BackupCommand.ExecuteAsync(null);

        Assert.Contains("already exists", question);
        Assert.Empty(_provider.Backups);
    }

    [Fact]
    public async Task Failed_backup_keeps_the_dialog_open_with_the_error()
    {
        _provider.FailWith = new BackupException("pg_dump 16 cannot back up a PostgreSQL 17 server.");
        bool closed = false;
        var dialog = new BackupDialogViewModel(_manager, _profile) { Folder = _folder };
        dialog.CloseRequested += _ => closed = true;

        await dialog.BackupCommand.ExecuteAsync(null);

        Assert.False(closed);
        Assert.True(dialog.IsError);
        Assert.Contains("cannot back up", dialog.StatusText);
        Assert.False(dialog.IsBusy);
    }

    [Fact]
    public async Task Restore_goes_into_the_typed_database_after_asking()
    {
        string file = Path.Combine(_folder, "b.sql");
        File.WriteAllText(file, "select 1;");
        string? closed = null;
        var dialog = new RestoreDialogViewModel(_manager, _profile)
        {
            FilePath = file,
            Database = "shop_local",
            Confirm = _ => Task.FromResult(true),
        };
        dialog.CloseRequested += m => closed = m;

        Assert.True(dialog.SkipOwnership);
        await dialog.RestoreCommand.ExecuteAsync(null);

        var (profile, request) = Assert.Single(_provider.Restores);
        Assert.Equal("pw", profile.Password);
        Assert.Equal(("shop_local", file), (request.Database, request.FilePath));
        Assert.Contains("shop_local", closed);
    }

    [Fact]
    public async Task Restore_with_errors_stays_open_and_shows_the_first()
    {
        string file = Path.Combine(_folder, "b.sql");
        File.WriteAllText(file, "select 1;");
        _provider.RestoreResult = new RestoreResult(2, "ERROR:  role \"doadmin\" does not exist");
        bool closed = false;
        var dialog = new RestoreDialogViewModel(_manager, _profile) { FilePath = file };
        dialog.CloseRequested += _ => closed = true;

        await dialog.RestoreCommand.ExecuteAsync(null);

        Assert.False(closed);
        Assert.True(dialog.IsError);
        Assert.Contains("2 error(s)", dialog.StatusText);
        Assert.Contains("doadmin", dialog.StatusText);
    }

    [Fact]
    public async Task Restore_needs_an_existing_file()
    {
        var dialog = new RestoreDialogViewModel(_manager, _profile) { FilePath = Path.Combine(_folder, "missing.sql") };

        await dialog.RestoreCommand.ExecuteAsync(null);

        Assert.Empty(_provider.Restores);
        Assert.Contains("does not exist", dialog.StatusText);
    }

    [Fact]
    public async Task Main_window_opens_backup_for_the_connection_of_the_selected_node()
    {
        var main = new MainViewModel(_manager);
        BackupDialogViewModel? shown = null;
        main.ShowBackupDialog = d => { shown = d; return Task.FromResult<string?>("saved"); };

        Assert.False(main.BackupCommand.CanExecute(null));
        main.SelectedNode = main.Connections[0];
        await main.BackupCommand.ExecuteAsync(null);

        Assert.Same(_profile, shown!.Profile);
        Assert.Equal("saved", main.StatusText);
    }
}
