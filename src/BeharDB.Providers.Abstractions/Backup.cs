namespace BeharDB.Providers.Abstractions;

/// <summary>
/// Optional part of a provider: backs a database up to a file and restores one from it.
/// Engines usually do this with their own client tools, so a provider may need them installed.
/// </summary>
public interface IBackupProvider
{
    /// <summary>The file extension for a format, with the dot, for example ".sql".</summary>
    string FileExtension(BackupFormat format);

    /// <summary>The folder of the client tools that would be used when none is given, or null when none are found.</summary>
    string? FindToolsDirectory();

    /// <summary>
    /// Writes a backup of the profile's database to the request's file. On failure or cancellation
    /// the file is removed, so a half-written backup is never left behind.
    /// </summary>
    /// <param name="progress">Lines the tool reports while it works.</param>
    /// <exception cref="BackupException">The tools are missing or unsuitable, or the backup failed.</exception>
    Task BackupAsync(ConnectionProfile profile, BackupRequest request, IProgress<string>? progress = null, CancellationToken ct = default);

    /// <summary>
    /// The schemas of the profile's database that a backup can hold, in name order, without the
    /// engine's own. Empty when the engine has no schemas to choose from.
    /// </summary>
    Task<IReadOnlyList<BackupSchema>> ListSchemasAsync(ConnectionProfile profile, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<BackupSchema>>([]);

    /// <summary>Restores a backup file into a database on the profile's server.</summary>
    /// <returns>How many statements failed; the rest is restored.</returns>
    /// <exception cref="BackupException">The tools are missing or unsuitable, or the restore could not run.</exception>
    Task<RestoreResult> RestoreAsync(ConnectionProfile profile, RestoreRequest request, IProgress<string>? progress = null, CancellationToken ct = default);
}

public enum BackupFormat
{
    /// <summary>A SQL script, readable and restorable with the engine's SQL shell.</summary>
    PlainSql,

    /// <summary>The engine's own compressed archive, restorable selectively.</summary>
    Archive,
}

/// <param name="FilePath">Where to write the backup. An existing file is replaced.</param>
public sealed record BackupRequest(string FilePath, BackupFormat Format)
{
    /// <summary>Leave out object owners and privileges, so the backup restores on a server with other users.</summary>
    public bool SkipOwnership { get; init; }

    /// <summary>Folder of the client tools, or null to find them.</summary>
    public string? ToolsDirectory { get; init; }

    /// <summary>The schemas to back up, or null for the whole database.</summary>
    public IReadOnlyList<string>? Schemas { get; init; }
}

/// <param name="Name">The schema's name.</param>
/// <param name="CanRead">Whether the user may use the schema. A backup that holds one they may not use fails.</param>
public sealed record BackupSchema(string Name, bool CanRead);

/// <param name="FilePath">The backup to restore; its format is read from the file.</param>
/// <param name="Database">The database to restore into, on the profile's server. It is created when it does not exist.</param>
public sealed record RestoreRequest(string FilePath, string Database)
{
    /// <summary>
    /// Delete the database with everything in it, if it exists, and create it empty before restoring,
    /// so the backup is restored as it was rather than on top of what is there. Whoever is connected
    /// to it is disconnected.
    /// </summary>
    public bool ReplaceDatabase { get; init; }

    /// <summary>Leave out object owners and privileges. Has no effect on a SQL script, which has them written in.</summary>
    public bool SkipOwnership { get; init; }

    /// <summary>Folder of the client tools, or null to find them.</summary>
    public string? ToolsDirectory { get; init; }
}

/// <param name="ErrorCount">Statements that failed and were skipped.</param>
/// <param name="FirstError">The first of those errors, as the tool reported it.</param>
public sealed record RestoreResult(int ErrorCount, string? FirstError);

/// <summary>A backup or restore that could not run or did not finish; the message says why.</summary>
public sealed class BackupException(string message) : Exception(message);
