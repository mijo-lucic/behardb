using BeharDB.App.Services;

namespace BeharDB.App.Tests;

/// <summary>What uninstalling on Windows does with the saved connections, their passwords and the settings.</summary>
public sealed class UninstallCleanupTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "behardb-uninstall-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _questions = [];
    private readonly List<string> _messages = [];

    public UninstallCleanupTests()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "connections.json"), "[]");
        File.WriteAllText(Path.Combine(_folder, "secrets.json"), "{}");
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private bool Run(bool answer) => UninstallCleanup.Run(_folder, q =>
    {
        _questions.Add(q);
        return answer;
    }, _messages.Add);

    [Fact]
    public void Yes_deletes_the_connections_their_passwords_and_the_settings()
    {
        Assert.True(Run(answer: true));

        Assert.False(Directory.Exists(_folder));
        var question = Assert.Single(_questions);
        Assert.Contains(_folder, question);
        Assert.Contains("saved connections, their passwords and your settings", question);
        Assert.Empty(_messages);
    }

    [Fact]
    public void No_or_no_answer_keeps_them_for_a_later_installation()
    {
        Assert.False(Run(answer: false));

        Assert.True(File.Exists(Path.Combine(_folder, "connections.json")));
        Assert.Contains("No keeps them", Assert.Single(_questions));
    }

    [Fact]
    public void Nothing_is_asked_when_there_is_nothing_saved()
    {
        Directory.Delete(_folder, recursive: true);
        Assert.False(Run(answer: true));

        Directory.CreateDirectory(_folder);
        Assert.False(Run(answer: true));

        Assert.Empty(_questions);
    }

    [Fact]
    public void A_folder_that_cannot_be_deleted_is_named_so_it_can_be_deleted_by_hand()
    {
        using var locked = new FileStream(Path.Combine(_folder, "secrets.json"), FileMode.Open, FileAccess.Read, FileShare.None);
        if (!OperatingSystem.IsWindows())
        {
            return; // Only Windows refuses to delete an open file.
        }

        Assert.False(Run(answer: true));

        var message = Assert.Single(_messages);
        Assert.StartsWith("BeharDB could not delete all of its data:", message);
        Assert.EndsWith(_folder, message);
    }
}
