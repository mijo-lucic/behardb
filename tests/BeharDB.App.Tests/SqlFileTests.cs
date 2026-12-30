using System.Text;
using BeharDB.App.Services;
using BeharDB.App.ViewModels;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using BeharDB.Providers.ContractTests;

namespace BeharDB.App.Tests;

/// <summary>Opening and saving SQL files, without a window.</summary>
public sealed class SqlFileTests : IDisposable
{
    private const string Script = "select 'čćž'\r\nfrom t;\n";

    private readonly string _folder = Directory.CreateTempSubdirectory("behardb-sql-").FullName;
    private readonly FakeDatabaseProvider _provider = new();
    private readonly MainViewModel _main;
    private readonly List<string> _questions = [];
    private bool _answer;

    public SqlFileTests()
    {
        var manager = new ConnectionManager(new ProviderRegistry([_provider]), new InMemoryProfileStore(), new InMemorySecretStore());
        manager.Save(new ConnectionProfile { Name = "dev", ProviderId = "fake" });
        manager.Save(new ConnectionProfile { Name = "staging", ProviderId = "fake" });
        _main = new MainViewModel(manager)
        {
            Confirm = question =>
            {
                _questions.Add(question);
                return Task.FromResult(_answer);
            },
        };
        _main.SelectedNode = _main.Connections[0];
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string PathOf(string name) => Path.Combine(_folder, name);

    private string NewFile(string name, string text = Script)
    {
        File.WriteAllText(PathOf(name), text);
        return PathOf(name);
    }

    private async Task<QueryTabViewModel> Open(string path)
    {
        _main.PickSqlFile = () => Task.FromResult<string?>(path);
        await _main.OpenSqlFileCommand.ExecuteAsync(null);
        return Assert.IsType<QueryTabViewModel>(_main.SelectedTab);
    }

    private static Encoding CodePage(int number)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(number, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    // ---- the file ----

    public static TheoryData<string> Encodings => ["utf-8", "utf-8 bom", "utf-16le", "utf-16be", "windows-1250"];

    [Theory]
    [MemberData(nameof(Encodings))]
    public async Task A_file_is_read_and_written_back_byte_for_byte(string name)
    {
        Encoding encoding = name switch
        {
            "utf-8" => new UTF8Encoding(false),
            "utf-8 bom" => new UTF8Encoding(true),
            "utf-16le" => new UnicodeEncoding(false, true),
            "utf-16be" => new UnicodeEncoding(true, true),
            _ => CodePage(1250),
        };
        byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes(Script)];
        File.WriteAllBytes(PathOf("a.sql"), bytes);

        var file = await SqlFile.ReadAsync(PathOf("a.sql"), CodePage(1250));
        await SqlFile.WriteAsync(PathOf("b.sql"), file.Text, file.Encoding);

        Assert.Equal(Script, file.Text);
        Assert.Equal(name == "windows-1250", file.IsCodePage);
        Assert.Equal(bytes, File.ReadAllBytes(PathOf("b.sql")));
    }

    [Fact]
    public async Task Characters_the_code_page_lacks_make_it_utf8()
    {
        var file = await SqlFile.WriteAsync(PathOf("a.sql"), "select '日本'", CodePage(1250));

        Assert.False(file.IsCodePage);
        Assert.Equal("select '日本'", File.ReadAllText(PathOf("a.sql")));
    }

    [Fact]
    public async Task An_empty_file_opens()
    {
        Assert.Equal("", (await SqlFile.ReadAsync(NewFile("a.sql", ""))).Text);
    }

    [Fact]
    public async Task A_file_that_another_program_writes_to_opens()
    {
        string path = NewFile("a.sql");
        using var other = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

        Assert.Equal(Script, (await SqlFile.ReadAsync(path)).Text);
    }

    [Fact]
    public async Task Only_a_file_over_the_limit_is_too_large()
    {
        File.WriteAllBytes(PathOf("fits.sql"), Enumerable.Repeat((byte)' ', SqlFile.MaxBytes).ToArray());
        File.WriteAllBytes(PathOf("large.sql"), Enumerable.Repeat((byte)' ', SqlFile.MaxBytes + 1).ToArray());

        Assert.Equal(SqlFile.MaxBytes, (await SqlFile.ReadAsync(PathOf("fits.sql"))).Text.Length);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => SqlFile.ReadAsync(PathOf("large.sql")));
        Assert.Contains("10 MB", error.Message);
    }

    // ---- opening ----

    [Fact]
    public async Task Opening_shows_the_script_in_a_tab_of_the_selected_connection_without_running_it()
    {
        string path = NewFile("report.sql");

        var tab = await Open(path);

        Assert.Equal(("report.sql", Script, path), (tab.Title, tab.SqlText, tab.FilePath));
        Assert.Equal(path, tab.TitleTip);
        Assert.Equal("dev", tab.ConnectionName);
        Assert.False(tab.HasUnsavedChanges);
        Assert.False(tab.SaveCommand.CanExecute(null));
        Assert.Equal("Opened report.sql.", _main.StatusText);
        Assert.Equal(0, _provider.OpenCount);
        Assert.Empty(_provider.Executed);
    }

    [Fact]
    public async Task Opening_needs_a_connection_and_a_picked_file()
    {
        _main.PickSqlFile = () => Task.FromResult<string?>(null);
        await _main.OpenSqlFileCommand.ExecuteAsync(null);
        Assert.Empty(_main.Tabs);

        _main.SelectedNode = null;
        Assert.False(_main.OpenSqlFileCommand.CanExecute(null));
    }

    [Fact]
    public async Task An_open_file_is_selected_again_with_its_edits_but_opens_anew_on_another_connection()
    {
        string path = NewFile("report.sql");
        var first = await Open(path);
        first.SqlText = "edited";
        _main.NewQueryCommand.Execute(null);

        Assert.Same(first, await Open(path.ToUpperInvariant()));
        Assert.Equal("edited", first.SqlText);

        _main.SelectedNode = _main.Connections[1];
        var second = await Open(path);
        Assert.NotSame(first, second);
        Assert.Equal(("staging", Script), (second.ConnectionName, second.SqlText));
    }

    [Theory]
    [InlineData("missing.sql", "Could not open missing.sql")]
    [InlineData("archive.sql", "not a text file")]
    public async Task A_file_that_cannot_be_opened_is_reported_and_opens_no_tab(string name, string message)
    {
        File.WriteAllBytes(PathOf("archive.sql"), [.. "PGDMP"u8, 0, 1, 2]);
        _main.PickSqlFile = () => Task.FromResult<string?>(PathOf(name));

        await _main.OpenSqlFileCommand.ExecuteAsync(null);

        Assert.Empty(_main.Tabs);
        Assert.Contains(message, _main.StatusText);
    }

    // ---- saving ----

    [Fact]
    public async Task Saving_writes_the_file_and_clears_the_unsaved_mark()
    {
        string path = NewFile("report.sql");
        var tab = await Open(path);

        tab.SqlText = "select 2";
        Assert.True(tab.HasUnsavedChanges);
        await tab.SaveCommand.ExecuteAsync(null);

        Assert.Equal("select 2", File.ReadAllText(path));
        Assert.False(tab.HasUnsavedChanges);
        Assert.Empty(_questions);

        tab.SqlText = "select 3"; // the time of our own save is not a change by someone else
        await tab.SaveCommand.ExecuteAsync(null);
        Assert.Equal("select 3", File.ReadAllText(path));
        Assert.Empty(_questions);
    }

    [Fact]
    public async Task Typing_the_saved_text_again_leaves_nothing_to_save()
    {
        var tab = await Open(NewFile("report.sql"));

        tab.SqlText += "x";
        tab.SqlText = Script;

        Assert.False(tab.HasUnsavedChanges);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_file_changed_by_another_program_is_overwritten_only_after_a_yes(bool answer)
    {
        string path = NewFile("report.sql");
        var tab = await Open(path);
        tab.SqlText = "mine";
        File.WriteAllText(path, "theirs");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        _answer = answer;

        await tab.SaveCommand.ExecuteAsync(null);

        Assert.Contains("Another program", Assert.Single(_questions));
        Assert.Equal(answer ? "mine" : "theirs", File.ReadAllText(path));
        Assert.Equal(!answer, tab.HasUnsavedChanges);
    }

    [Fact]
    public async Task A_failed_save_keeps_the_changes_and_says_why()
    {
        string path = NewFile("report.sql");
        var tab = await Open(path);
        tab.SqlText = "mine";

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await tab.SaveCommand.ExecuteAsync(null);
        }

        Assert.True(tab.HasUnsavedChanges);
        Assert.StartsWith("Could not save report.sql", tab.StatusText);
        Assert.Equal(Script, File.ReadAllText(path));
    }

    [Fact]
    public async Task A_new_query_asks_for_a_name_and_then_belongs_to_that_file()
    {
        _main.NewQueryCommand.Execute(null);
        var tab = (QueryTabViewModel)_main.SelectedTab!;
        Assert.False(tab.SaveCommand.CanExecute(null)); // nothing typed yet
        tab.SqlText = "select 1";
        Assert.False(tab.HasUnsavedChanges);

        _main.PickSaveSqlFile = _ => Task.FromResult<string?>(null);
        await tab.SaveCommand.ExecuteAsync(null);
        Assert.Null(tab.FilePath);

        string? suggested = null;
        _main.PickSaveSqlFile = name =>
        {
            suggested = name;
            return Task.FromResult<string?>(PathOf("new.sql"));
        };
        await tab.SaveCommand.ExecuteAsync(null);

        Assert.Equal("dev 1.sql", suggested);
        Assert.Equal(("new.sql", PathOf("new.sql")), (tab.Title, tab.TitleTip));
        Assert.Equal("select 1"u8.ToArray(), File.ReadAllBytes(PathOf("new.sql")));
        tab.SqlText = "select 2";
        Assert.True(tab.HasUnsavedChanges);
    }

    // ---- closing ----

    [Fact]
    public async Task Closing_a_changed_file_asks_first()
    {
        var tab = await Open(NewFile("report.sql"));
        tab.SqlText = "edited";

        tab.CloseCommand.Execute(null);
        Assert.Same(tab, Assert.Single(_main.Tabs));
        Assert.False(await _main.ConfirmExitAsync());
        Assert.All(_questions, q => Assert.Contains("report.sql", q));
        Assert.Equal(2, _questions.Count);

        _answer = true;
        tab.CloseCommand.Execute(null);
        Assert.Empty(_main.Tabs);
    }

    [Fact]
    public async Task Closing_an_unchanged_file_or_a_query_without_a_file_does_not_ask()
    {
        await Open(NewFile("report.sql"));
        _main.SelectedTab!.CloseCommand.Execute(null);
        _main.NewQueryCommand.Execute(null);
        ((QueryTabViewModel)_main.SelectedTab!).SqlText = "select 1";
        _main.SelectedTab!.CloseCommand.Execute(null);

        Assert.Empty(_main.Tabs);
        Assert.Empty(_questions);
    }
}
