using System.Diagnostics;
using System.Text.RegularExpressions;
using BeharDB.Providers.Abstractions;
using Npgsql;

namespace BeharDB.Providers.PostgreSql;

/// <summary>
/// Backup and restore with PostgreSQL's own client tools (pg_dump, pg_restore, psql), found on the
/// machine rather than shipped with BeharDB. The password goes to them in the environment, never
/// on the command line.
/// </summary>
internal static partial class PostgreSqlBackup
{
    /// <summary>The first bytes of a pg_dump archive (custom format).</summary>
    private static ReadOnlySpan<byte> ArchiveMagic => "PGDMP"u8;

    public static string FileExtension(BackupFormat format) => format == BackupFormat.Archive ? ".backup" : ".sql";

    public static string? FindToolsDirectory() => FindTools(null).FirstOrDefault()?.Directory;

    public static async Task BackupAsync(
        ConnectionProfile profile, BackupRequest request, IProgress<string>? progress, CancellationToken ct)
    {
        int serverMajor = await GetServerMajorVersionAsync(profile, ct);
        var tools = ChooseTools(request.ToolsDirectory, serverMajor);
        string database = profile.Database ?? "postgres";

        var args = new List<string>
        {
            "--verbose",
            "--format", request.Format == BackupFormat.Archive ? "custom" : "plain",
        };
        if (request.SkipOwnership)
        {
            args.AddRange(["--no-owner", "--no-privileges"]);
        }
        foreach (string schema in request.Schemas ?? [])
        {
            // Quoted, the pattern is this one name exactly, in its own case, even with * or ? in it.
            args.AddRange(["--schema", $"\"{schema.Replace("\"", "\"\"")}\""]);
        }
        args.AddRange(ConnectionArgs(profile, database));

        // Write next to the target and move it into place only when pg_dump succeeded,
        // so a failed run neither leaves an empty file nor destroys an older backup.
        string partial = request.FilePath + ".partial";
        args.AddRange(["--file", partial]);
        try
        {
            var run = await RunAsync(tools.Executable("pg_dump"), args, profile, progress, ct);
            if (run.ExitCode != 0)
            {
                throw new BackupException(DescribeFailure("pg_dump", run));
            }
            File.Move(partial, request.FilePath, overwrite: true);
        }
        finally
        {
            TryDelete(partial);
        }
    }

    public static async Task<RestoreResult> RestoreAsync(
        ConnectionProfile profile, RestoreRequest request, IProgress<string>? progress, CancellationToken ct)
    {
        if (!File.Exists(request.FilePath))
        {
            throw new BackupException($"The file {request.FilePath} does not exist.");
        }

        // Newer tools read older backups, so the newest found is the best choice.
        var tools = ChooseTools(request.ToolsDirectory, serverMajor: 0);
        bool isArchive = await IsArchiveAsync(request.FilePath, ct);
        try
        {
            bool created = true;
            if (request.ReplaceDatabase)
            {
                await PostgreSqlDatabases.RecreateAsync(profile, request.Database, progress, ct);
            }
            else
            {
                created = await PostgreSqlDatabases.EnsureAsync(profile, request.Database, progress, ct);
            }

            // A backup of chosen schemas (pg_dump --schema, as DBeaver makes) creates the public schema itself.
            // A new database already has one, empty, so it goes: the backup's takes its place, without an error.
            if (created && await CreatesPublicSchemaAsync(tools, request.FilePath, isArchive, profile, ct))
            {
                await PostgreSqlDatabases.DropEmptyPublicSchemaAsync(profile, request.Database, ct);
            }
        }
        catch (InvalidOperationException ex)
        {
            throw new BackupException(ex.Message);
        }

        if (isArchive)
        {
            var args = new List<string> { "--verbose" };
            if (request.SkipOwnership)
            {
                args.AddRange(["--no-owner", "--no-privileges"]);
            }
            args.AddRange(ConnectionArgs(profile, request.Database));
            args.Add(request.FilePath);

            var run = await RunAsync(tools.Executable("pg_restore"), args, profile, progress, ct);
            var errors = run.Lines.Where(l => l.StartsWith("pg_restore: error:", StringComparison.Ordinal)).ToList();
            // Without --exit-on-error pg_restore goes on after a failed statement and exits with 1 at the end.
            if (run.ExitCode != 0 && errors.Count == 0)
            {
                throw new BackupException(DescribeFailure("pg_restore", run));
            }
            if (errors.Count > 0 && errors.All(IsConnectionError))
            {
                throw new BackupException(errors[0]);
            }
            return new RestoreResult(errors.Count, errors.FirstOrDefault());
        }
        else
        {
            var args = new List<string> { "--no-psqlrc", "--quiet" };
            args.AddRange(ConnectionArgs(profile, request.Database));
            args.AddRange(["--file", request.FilePath]);

            var run = await RunAsync(tools.Executable("psql"), args, profile, progress, ct);
            // psql exits with 0 after failed statements, and with 1 or 2 when it could not run the script.
            if (run.ExitCode != 0)
            {
                throw new BackupException(DescribeFailure("psql", run));
            }
            var errors = run.Lines.Where(l => l.Contains("ERROR:", StringComparison.Ordinal)).ToList();
            return new RestoreResult(errors.Count, errors.FirstOrDefault());
        }
    }

    /// <summary>True when the backup has a statement that creates the public schema.</summary>
    private static async Task<bool> CreatesPublicSchemaAsync(
        ToolSet tools, string path, bool isArchive, ConnectionProfile profile, CancellationToken ct)
    {
        if (isArchive)
        {
            // The table of contents only: quick, whatever the size of the archive.
            var entries = new List<string>();
            var list = await RunAsync(tools.Executable("pg_restore"), ["--list", path], profile, progress: null, ct, entries);
            return list.ExitCode == 0 && entries.Any(IsPublicSchemaEntry);
        }

        // A SQL script defines its schemas before any data, so reading stops at the first COPY.
        using var reader = new StreamReader(path);
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line == "CREATE SCHEMA public;")
            {
                return true;
            }
            if (line.StartsWith("COPY ", StringComparison.Ordinal))
            {
                return false;
            }
        }
        return false;
    }

    /// <summary>A line of pg_restore --list for the public schema itself, for example "250; 2615 2200 SCHEMA - public pg_database_owner".</summary>
    internal static bool IsPublicSchemaEntry(string line) => PublicSchemaEntry().IsMatch(line);

    [GeneratedRegex(@"^\d+; \d+ \d+ SCHEMA - public( |$)")]
    private static partial Regex PublicSchemaEntry();

    private static bool IsConnectionError(string line) =>
        line.Contains("connection to server", StringComparison.Ordinal);

    public static async Task<IReadOnlyList<BackupSchema>> ListSchemasAsync(ConnectionProfile profile, CancellationToken ct)
    {
        // The schemas pg_dump backs up when none are named: all but pg_catalog, pg_toast and the like.
        const string sql = """
            select nspname, has_schema_privilege(oid, 'USAGE')
            from pg_namespace
            where nspname !~ '^pg_' and nspname <> 'information_schema'
            order by nspname
            """;
        await using var dataSource = NpgsqlDataSource.Create(PostgreSqlProvider.BuildConnectionString(profile));
        await using var command = dataSource.CreateCommand(sql);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var schemas = new List<BackupSchema>();
        while (await reader.ReadAsync(ct))
        {
            schemas.Add(new BackupSchema(reader.GetString(0), reader.GetBoolean(1)));
        }
        return schemas;
    }

    private static async Task<int> GetServerMajorVersionAsync(ConnectionProfile profile, CancellationToken ct)
    {
        await using var dataSource = NpgsqlDataSource.Create(PostgreSqlProvider.BuildConnectionString(profile));
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        return connection.PostgreSqlVersion.Major;
    }

    private static async Task<bool> IsArchiveAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        var head = new byte[ArchiveMagic.Length];
        int read = await stream.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct);
        return read == head.Length && head.AsSpan().SequenceEqual(ArchiveMagic);
    }

    // ---- finding the tools ----

    internal sealed record ToolSet(string Directory, int Major, string Version)
    {
        public string Executable(string name)
        {
            string path = Path.Combine(Directory, ExeName(name));
            if (!File.Exists(path))
            {
                throw new BackupException($"{ExeName(name)} is missing from {Directory}.");
            }
            return path;
        }
    }

    /// <summary>The tools in the given folder, or found on the machine, newest first.</summary>
    private static ToolSet ChooseTools(string? directory, int serverMajor)
    {
        var found = FindTools(directory);
        if (found.Count == 0)
        {
            throw new BackupException(string.IsNullOrWhiteSpace(directory)
                ? "BeharDB uses PostgreSQL's pg_dump, pg_restore and psql, and could not find them. Install the PostgreSQL command line tools, or enter the folder that holds " + ExeName("pg_dump") + "."
                : $"There is no {ExeName("pg_dump")} in {directory}.");
        }

        var best = found[0];
        if (best.Major < serverMajor)
        {
            throw new BackupException(
                $"pg_dump {best.Version} cannot back up a PostgreSQL {serverMajor} server. Install the PostgreSQL {serverMajor} command line tools or newer.");
        }
        return best;
    }

    internal static IReadOnlyList<ToolSet> FindTools(string? directory)
    {
        IEnumerable<string> candidates = string.IsNullOrWhiteSpace(directory)
            ? CandidateDirectories()
            : [directory.Trim()];

        return candidates
            .Where(d => File.Exists(Path.Combine(d, ExeName("pg_dump"))))
            .Select(d => Path.GetFullPath(d).TrimEnd(Path.DirectorySeparatorChar))
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .Select(d => ReadVersion(d) is { } v ? new ToolSet(d, v.Major, v.Text) : null)
            .OfType<ToolSet>()
            .OrderByDescending(t => t.Major)
            .ToList();
    }

    private static IEnumerable<string> CandidateDirectories()
    {
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (!string.IsNullOrWhiteSpace(dir))
            {
                yield return dir.Trim().Trim('"');
            }
        }

        foreach (string dir in OperatingSystem.IsWindows() ? WindowsDirectories()
                     : OperatingSystem.IsMacOS() ? MacDirectories()
                     : LinuxDirectories())
        {
            yield return dir;
        }
    }

    private static IEnumerable<string> WindowsDirectories()
    {
        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            string root = Environment.GetFolderPath(folder);
            if (root.Length == 0)
            {
                continue;
            }

            foreach (string version in SubDirectories(Path.Combine(root, "PostgreSQL")))
            {
                yield return Path.Combine(version, "bin");
            }
            yield return Path.Combine(root, "pgAdmin 4", "runtime");
        }
    }

    /// <summary>
    /// An app opened from the Finder does not get the PATH of the terminal, so Homebrew,
    /// Postgres.app and the EDB installer are looked for where they install.
    /// </summary>
    private static IEnumerable<string> MacDirectories()
    {
        foreach (string brew in new[] { "/opt/homebrew", "/usr/local" })
        {
            yield return Path.Combine(brew, "bin");
            foreach (string formula in SubDirectories(Path.Combine(brew, "opt"))
                         .Where(d => Path.GetFileName(d) is "libpq" || Path.GetFileName(d).StartsWith("postgresql", StringComparison.Ordinal)))
            {
                yield return Path.Combine(formula, "bin");
            }
        }
        foreach (string version in SubDirectories("/Applications/Postgres.app/Contents/Versions"))
        {
            yield return Path.Combine(version, "bin");
        }
        foreach (string version in SubDirectories("/Library/PostgreSQL"))
        {
            yield return Path.Combine(version, "bin");
        }
    }

    /// <summary>Debian and Ubuntu keep each version apart, as do the PostgreSQL packages for Fedora and RHEL.</summary>
    private static IEnumerable<string> LinuxDirectories()
    {
        foreach (string version in SubDirectories("/usr/lib/postgresql"))
        {
            yield return Path.Combine(version, "bin");
        }
        foreach (string version in SubDirectories("/usr").Where(d => Path.GetFileName(d).StartsWith("pgsql-", StringComparison.Ordinal)))
        {
            yield return Path.Combine(version, "bin");
        }
        yield return "/usr/local/pgsql/bin";
        yield return "/usr/bin";
        yield return "/usr/local/bin";
    }

    private static IEnumerable<string> SubDirectories(string parent)
    {
        try
        {
            return Directory.Exists(parent) ? Directory.EnumerateDirectories(parent).ToList() : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static (int Major, string Text)? ReadVersion(string directory)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(Path.Combine(directory, ExeName("pg_dump")), "--version")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (process is null)
            {
                return null;
            }
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(5000);
            return ParseVersion(output);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Reads "pg_dump (PostgreSQL) 17.2" as (17, "17.2").</summary>
    internal static (int Major, string Text)? ParseVersion(string output)
    {
        var match = VersionPattern().Match(output);
        return match.Success ? (int.Parse(match.Groups[1].Value), match.Value) : null;
    }

    [GeneratedRegex(@"(\d+)(\.\d+)*")]
    private static partial Regex VersionPattern();

    private static string ExeName(string tool) => OperatingSystem.IsWindows() ? tool + ".exe" : tool;

    // ---- running them ----

    internal static List<string> ConnectionArgs(ConnectionProfile profile, string database)
    {
        var args = new List<string>
        {
            "--host", profile.Host ?? "localhost",
            "--port", (profile.Port ?? 5432).ToString(),
        };
        if (!string.IsNullOrEmpty(profile.Username))
        {
            args.AddRange(["--username", profile.Username]);
        }
        // Never ask for a password: there is no console to type it into, so the tool would wait forever.
        args.Add("--no-password");
        args.AddRange(["--dbname", database]);
        return args;
    }

    /// <summary>The environment for the tools: password, application name and SSL mode of the profile.</summary>
    internal static Dictionary<string, string> ToolEnvironment(ConnectionProfile profile)
    {
        var env = new Dictionary<string, string> { ["PGAPPNAME"] = "BeharDB" };
        if (!string.IsNullOrEmpty(profile.Password))
        {
            env["PGPASSWORD"] = profile.Password;
        }

        var builder = new NpgsqlConnectionStringBuilder();
        foreach (var (key, value) in profile.Options)
        {
            builder[key] = value;
        }
        if (profile.Options.Count > 0)
        {
            env["PGSSLMODE"] = builder.SslMode switch
            {
                SslMode.Disable => "disable",
                SslMode.Allow => "allow",
                SslMode.Require => "require",
                SslMode.VerifyCA => "verify-ca",
                SslMode.VerifyFull => "verify-full",
                _ => "prefer",
            };
        }
        return env;
    }

    internal sealed record RunResult(int ExitCode, IReadOnlyList<string> Lines);

    private static async Task<RunResult> RunAsync(
        string executable, IEnumerable<string> args, ConnectionProfile profile, IProgress<string>? progress, CancellationToken ct,
        List<string>? output = null)
    {
        var info = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in args)
        {
            info.ArgumentList.Add(arg);
        }
        foreach (var (key, value) in ToolEnvironment(profile))
        {
            info.Environment[key] = value;
        }

        var lines = new List<string>();
        using var process = new Process { StartInfo = info };
        // The tools report on stderr. stdout must still be read, or a full pipe blocks them.
        process.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data))
            {
                return;
            }
            lock (lines)
            {
                lines.Add(e.Data);
            }
            progress?.Report(e.Data);
        };
        process.OutputDataReceived += (_, e) =>
        {
            if (output is not null && e.Data is not null)
            {
                lock (output)
                {
                    output.Add(e.Data);
                }
            }
        };

        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new BackupException($"Could not start {executable}: {ex.Message}");
        }
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();

        await using (ct.Register(() => Kill(process)))
        {
            await process.WaitForExitAsync(CancellationToken.None);
        }
        ct.ThrowIfCancellationRequested();

        lock (lines)
        {
            return new RunResult(process.ExitCode, lines.ToList());
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }
    }

    /// <summary>The errors a tool reported, or its last line when none is marked as an error.</summary>
    internal static string DescribeFailure(string tool, RunResult run)
    {
        var errors = run.Lines.Where(l => l.Contains("error:", StringComparison.OrdinalIgnoreCase)).Take(3).ToList();
        if (errors.Count > 0)
        {
            return string.Join(Environment.NewLine, errors);
        }
        return run.Lines.Count > 0 ? run.Lines[^1] : $"{tool} failed with exit code {run.ExitCode}.";
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
