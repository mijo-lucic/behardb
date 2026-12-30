using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BeharDB.App.Services;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BeharDB.App.ViewModels;

/// <summary>
/// What the backup and restore dialogs share: the client tools folder, a status line fed by
/// the tool's output, and a run that the cancel button or closing the window stops.
/// </summary>
public abstract partial class ToolDialogViewModel : ViewModelBase
{
    private CancellationTokenSource? _run;

    protected ToolDialogViewModel(ConnectionManager manager, ConnectionProfile profile)
    {
        Manager = manager;
        Profile = profile;
        ToolsDirectory = manager.GetBackupProvider(profile)?.FindToolsDirectory() ?? "";
        StatusText = ToolsDirectory.Length == 0
            ? "PostgreSQL command line tools (pg_dump) were not found. Install them, or enter the folder that holds them."
            : "";
        IsError = ToolsDirectory.Length == 0;
    }

    protected ConnectionManager Manager { get; }

    public ConnectionProfile Profile { get; }

    /// <summary>The database of the connection, as the dialog shows it.</summary>
    public string ConnectionText => $"{Profile.Name}: {Profile.Database ?? "postgres"} on {Profile.Host ?? "localhost"}";

    [ObservableProperty]
    public partial string ToolsDirectory { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; }

    [ObservableProperty]
    public partial bool IsError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyPropertyChangedFor(nameof(CancelText))]
    public partial bool IsBusy { get; set; }

    public bool IsIdle => !IsBusy;

    public string CancelText => IsBusy ? "Stop" : "Close";

    /// <summary>Set by the parent view: asks a yes/no question.</summary>
    public Func<string, Task<bool>>? Confirm { get; set; }

    /// <summary>Raised with a line for the status bar, or null when nothing was done.</summary>
    public event Action<string?>? CloseRequested;

    protected string? Tools => string.IsNullOrWhiteSpace(ToolsDirectory) ? null : ToolsDirectory.Trim();

    /// <summary>Stops a running backup or restore, or closes the dialog when none is running.</summary>
    [RelayCommand]
    private void Cancel()
    {
        if (IsBusy)
        {
            StopRun();
        }
        else
        {
            CloseRequested?.Invoke(null);
        }
    }

    /// <summary>Stops a running backup or restore, for example when the window is closed.</summary>
    public void StopRun() => _run?.Cancel();

    protected void Close(string message) => CloseRequested?.Invoke(message);

    /// <summary>Runs the tool with progress shown in the status line. Returns false when it failed or was stopped.</summary>
    protected async Task<bool> RunAsync(string startText, Func<IProgress<string>, CancellationToken, Task> run)
    {
        using var cts = new CancellationTokenSource();
        _run = cts;
        IsBusy = true;
        Report(startText, isError: false);
        // Created here, on the UI thread, so reports arrive on it.
        var progress = new Progress<string>(line => { if (IsBusy) { StatusText = line; } });
        try
        {
            await run(progress, cts.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            Report("Stopped.", isError: false);
        }
        catch (Exception ex)
        {
            Report(ex.Message, isError: true);
        }
        finally
        {
            IsBusy = false;
            _run = null;
        }
        return false;
    }

    protected void Report(string text, bool isError)
    {
        StatusText = text;
        IsError = isError;
    }
}

public sealed record BackupFormatOption(BackupFormat Format, string Label);

/// <summary>A schema in the backup dialog's list. A schema the user may not use starts unchecked.</summary>
public sealed partial class BackupSchemaOption : ObservableObject
{
    public BackupSchemaOption(BackupSchema schema)
    {
        Name = schema.Name;
        CanRead = schema.CanRead;
        IsSelected = schema.CanRead;
    }

    public string Name { get; }

    public bool CanRead { get; }

    public string Label => CanRead ? Name : $"{Name} (no access)";

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>Backs up the database of one connection to a file the user names.</summary>
public sealed partial class BackupDialogViewModel : ToolDialogViewModel
{
    private readonly IBackupProvider? _backup;

    public BackupDialogViewModel(ConnectionManager manager, ConnectionProfile profile, DateTime? now = null)
        : base(manager, profile)
    {
        _backup = manager.GetBackupProvider(profile);
        Formats =
        [
            new(BackupFormat.PlainSql, "SQL script (.sql)"),
            new(BackupFormat.Archive, "Compressed archive (.backup)"),
        ];
        SelectedFormat = Formats[0];
        Folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        FileName = DefaultFileName(profile, now ?? DateTime.Now) + Extension(SelectedFormat.Format);
        SchemasText = "";
    }

    /// <summary>The schemas to choose from; empty until read, and for an engine without schemas.</summary>
    public ObservableCollection<BackupSchemaOption> Schemas { get; } = [];

    public bool HasSchemas => Schemas.Count > 0;

    /// <summary>Whether the schema row has anything to show: the list, or a line about it.</summary>
    public bool ShowsSchemas => HasSchemas || SchemasText.Length > 0;

    partial void OnSchemasTextChanged(string value) => OnPropertyChanged(nameof(ShowsSchemas));

    /// <summary>A line under the schemas: that they are being read, or why some are unchecked.</summary>
    [ObservableProperty]
    public partial string SchemasText { get; set; }

    /// <summary>Reads the schemas of the database. Without them the whole database is backed up.</summary>
    public async Task LoadSchemasAsync()
    {
        if (_backup is null)
        {
            return;
        }
        SchemasText = "Reading the schemas…";
        try
        {
            foreach (var schema in await Manager.ListBackupSchemasAsync(Profile))
            {
                Schemas.Add(new BackupSchemaOption(schema));
            }
            SchemasText = Schemas.Any(s => !s.CanRead)
                ? "Schemas you have no access to are left out, since the backup would fail on them."
                : "";
        }
        catch (Exception ex)
        {
            SchemasText = $"Could not read the schemas, so the whole database is backed up. {ex.Message}";
        }
        OnPropertyChanged(nameof(HasSchemas));
        OnPropertyChanged(nameof(ShowsSchemas));
    }

    [RelayCommand]
    private void SelectAllSchemas()
    {
        foreach (var schema in Schemas)
        {
            schema.IsSelected = true;
        }
    }

    [RelayCommand]
    private void SelectNoSchemas()
    {
        foreach (var schema in Schemas)
        {
            schema.IsSelected = false;
        }
    }

    public IReadOnlyList<BackupFormatOption> Formats { get; }

    [ObservableProperty]
    public partial BackupFormatOption SelectedFormat { get; set; }

    [ObservableProperty]
    public partial string Folder { get; set; }

    [ObservableProperty]
    public partial string FileName { get; set; }

    [ObservableProperty]
    public partial bool SkipOwnership { get; set; }

    /// <summary>Set by the view: lets the user pick a folder, or returns null.</summary>
    public Func<Task<string?>>? PickFolder { get; set; }

    /// <summary>
    /// "dump-{database}-{where}-{yyyyMMddHHmm}", without characters a file name cannot hold. "Where" tells backups
    /// of one database on several servers apart. It is the name of the connection, without the words that the
    /// database's name already holds: "Shop Staging" on the database "shop" gives "Staging". When that does not
    /// name an environment and the connection is marked with one, it is the environment instead, as "PROD"; never both.
    /// </summary>
    public static string DefaultFileName(ConnectionProfile profile, DateTime now)
    {
        string database = profile.Database ?? "postgres";
        var databaseWords = Words(database);
        var connectionWords = Words(profile.Name).Where(w => !databaseWords.Contains(w, StringComparer.OrdinalIgnoreCase)).ToList();
        var environment = ConnectionEnvironment.Find(profile.Environment);
        string where = environment.Id is not null && !connectionWords.Any(ConnectionEnvironment.IsEnvironmentWord)
            ? environment.Code
            : string.Join('-', connectionWords);

        string name = where.Length == 0 ? $"dump-{database}-{now:yyyyMMddHHmm}" : $"dump-{database}-{where}-{now:yyyyMMddHHmm}";
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    private static string[] Words(string text) => NonWord().Split(text).Where(w => w.Length > 0).ToArray();

    [System.Text.RegularExpressions.GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial System.Text.RegularExpressions.Regex NonWord();

    private string Extension(BackupFormat format) => _backup?.FileExtension(format) ?? "";

    partial void OnSelectedFormatChanged(BackupFormatOption oldValue, BackupFormatOption newValue)
    {
        // Keep the name, change only an extension that was the one of the old format.
        if (oldValue is null || FileName is null)
        {
            return;
        }
        string old = Extension(oldValue.Format);
        if (old.Length > 0 && FileName.EndsWith(old, StringComparison.OrdinalIgnoreCase))
        {
            FileName = FileName[..^old.Length] + Extension(newValue.Format);
        }
    }

    /// <summary>The full path of the backup, or null with a message when the fields are not usable.</summary>
    public string? BuildPath(out string? error)
    {
        error = null;
        string folder = Folder?.Trim() ?? "";
        string name = FileName?.Trim() ?? "";
        if (folder.Length == 0)
        {
            error = "Choose a folder for the backup.";
        }
        else if (!Directory.Exists(folder))
        {
            error = $"The folder {folder} does not exist.";
        }
        else if (name.Length == 0)
        {
            error = "Give the backup file a name.";
        }
        else if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            // Windows refuses more characters than macOS and Linux, which refuse only /.
            error = OperatingSystem.IsWindows()
                ? "The file name holds characters that a file name cannot have, such as \\ / : * ? \" < > |."
                : "The file name holds characters that a file name cannot have, such as /.";
        }
        else
        {
            return Path.Combine(folder, name);
        }
        return null;
    }

    [RelayCommand]
    private async Task BrowseFolderAsync()
    {
        if (PickFolder is not null && await PickFolder() is { } folder)
        {
            Folder = folder;
        }
    }

    [RelayCommand]
    private async Task BackupAsync()
    {
        if (IsBusy)
        {
            return;
        }
        if (BuildPath(out string? error) is not { } path)
        {
            Report(error!, isError: true);
            return;
        }
        if (File.Exists(path) && Confirm is not null && !await Confirm($"{path} already exists. Replace it?"))
        {
            return;
        }

        // Every schema checked is the whole database, with what lies outside schemas, such as extensions.
        List<string>? schemas = null;
        if (Schemas.Any(s => !s.IsSelected))
        {
            schemas = Schemas.Where(s => s.IsSelected).Select(s => s.Name).ToList();
            if (schemas.Count == 0)
            {
                Report("Choose at least one schema to back up.", isError: true);
                return;
            }
        }

        var request = new BackupRequest(path, SelectedFormat.Format)
        {
            SkipOwnership = SkipOwnership,
            ToolsDirectory = Tools,
            Schemas = schemas,
        };
        if (await RunAsync($"Backing up {Profile.Database ?? "postgres"}…", (progress, ct) => Manager.BackupAsync(Profile, request, progress, ct)))
        {
            Close($"Backup of {Profile.Name} saved to {path} ({FormatSize(new FileInfo(path).Length)}).");
        }
    }

    internal static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.##} GB",
    };
}

/// <summary>Restores a backup file into a database on the server of one connection.</summary>
public sealed partial class RestoreDialogViewModel : ToolDialogViewModel
{
    public RestoreDialogViewModel(ConnectionManager manager, ConnectionProfile profile)
        : base(manager, profile)
    {
        FilePath = "";
        Database = profile.Database ?? "postgres";
        SkipOwnership = true;
    }

    [ObservableProperty]
    public partial string FilePath { get; set; }

    /// <summary>The database to restore into. It may differ from the connection's, and is created when it does not exist.</summary>
    [ObservableProperty]
    public partial string Database { get; set; }

    [ObservableProperty]
    public partial bool SkipOwnership { get; set; }

    /// <summary>Delete the database and create it empty before restoring, so the backup replaces what is there.</summary>
    [ObservableProperty]
    public partial bool ReplaceDatabase { get; set; }

    /// <summary>True once a restore that replaces the database has started: connections to it are then gone.</summary>
    public bool ReplacedDatabase { get; private set; }

    /// <summary>Set by the view: lets the user pick a backup file, or returns null.</summary>
    public Func<Task<string?>>? PickFile { get; set; }

    [RelayCommand]
    private async Task BrowseFileAsync()
    {
        if (PickFile is not null && await PickFile() is { } file)
        {
            FilePath = file;
        }
    }

    [RelayCommand]
    private async Task RestoreAsync()
    {
        if (IsBusy)
        {
            return;
        }

        string path = FilePath?.Trim() ?? "";
        string database = Database?.Trim() ?? "";
        if (path.Length == 0)
        {
            Report("Choose the backup file to restore.", isError: true);
            return;
        }
        if (!File.Exists(path))
        {
            Report($"The file {path} does not exist.", isError: true);
            return;
        }
        if (database.Length == 0)
        {
            Report("Enter the database to restore into.", isError: true);
            return;
        }
        string question = ReplaceDatabase
            ? $"Delete the database \"{database}\" on {Profile.Host ?? "localhost"} with everything in it, create it empty " +
              $"and restore {Path.GetFileName(path)} into it? Whoever is connected to it is disconnected. This cannot be undone."
            : $"Restore {Path.GetFileName(path)} into the database \"{database}\" on {Profile.Host ?? "localhost"}? " +
              "If it does not exist, it is created. Otherwise the backup's objects and rows are added to it, and objects that already exist there fail.";
        if (Confirm is not null && !await Confirm(question))
        {
            return;
        }

        var request = new RestoreRequest(path, database)
        {
            ReplaceDatabase = ReplaceDatabase,
            SkipOwnership = SkipOwnership,
            ToolsDirectory = Tools,
        };
        ReplacedDatabase |= ReplaceDatabase;
        RestoreResult? result = null;
        bool ok = await RunAsync($"Restoring into {database}…", async (progress, ct) =>
            result = await Manager.RestoreAsync(Profile, request, progress, ct));
        if (!ok || result is null)
        {
            return;
        }

        if (result.ErrorCount == 0)
        {
            Close($"Restored {Path.GetFileName(path)} into {database}.");
        }
        else
        {
            // Stay open, so the errors can be read.
            Report($"Restored into {database} with {result.ErrorCount} error(s). The first: {result.FirstError}", isError: true);
        }
    }
}
