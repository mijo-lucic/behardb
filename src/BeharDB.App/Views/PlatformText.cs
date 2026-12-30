using System;

namespace BeharDB.App.Views;

/// <summary>Texts that name a place or a program the way this system does.</summary>
public static class PlatformText
{
    public static string PgDumpFolderHint { get; } =
        OperatingSystem.IsWindows() ? @"Folder of pg_dump.exe, for example C:\Program Files\PostgreSQL\18\bin"
        : OperatingSystem.IsMacOS() ? "Folder of pg_dump, for example /opt/homebrew/opt/libpq/bin"
        : "Folder of pg_dump, for example /usr/lib/postgresql/18/bin";

    public static string PgRestoreFolderHint { get; } =
        OperatingSystem.IsWindows() ? "Folder of pg_restore.exe and psql.exe" : "Folder of pg_restore and psql";
}
