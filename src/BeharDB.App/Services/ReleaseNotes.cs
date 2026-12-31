using System;
using System.Collections.Generic;
using System.Linq;
using BeharDB.App.Views;

namespace BeharDB.App.Services;

/// <summary>What one version brought.</summary>
/// <param name="Version">Such as 1.2.0, or null for what is not released yet.</param>
public sealed record ReleaseNote(string? Version, IReadOnlyList<string> Changes)
{
    public string Heading { get; init; } = Version ?? "Next version";
}

/// <summary>
/// The news on the home page. It is part of the app, so it needs no network and always fits the version that runs.
/// Add a line under the null version with each change a user can see, and give that entry its number when it is released.
/// </summary>
public static class ReleaseNotes
{
    /// <summary>The newest first.</summary>
    public static IReadOnlyList<ReleaseNote> All { get; } =
    [
        new(null,
        [
            "See a schema as an ER diagram: right-click it and choose ER diagram. Its tables show their columns and keys, with a line for each foreign key. Drag tables to arrange them, zoom with Ctrl and the mouse wheel, and save the diagram as a picture.",
        ]),
        new("1.6.0",
        [
            "Design tables: right-click a schema to create one, or a table to change its columns, keys, checks, name, schema and owner. You review the SQL before anything happens.",
            "Drop a table from the tree. BeharDB shows what goes with it and what still needs it, and asks for its name first.",
            "When you uninstall BeharDB on Windows, it asks whether to delete your saved connections, their passwords and your settings as well, or keep them for a later installation.",
            "On macOS and Linux, removing the app leaves your saved connections behind, and BeharDB now says so once. Delete saved data in About BeharDB deletes them, passwords included.",
        ]),
        new("1.5.0",
        [
            "Go from a foreign key to the row it refers to: click the arrow in the cell, or press Ctrl+G.",
            "Edit a table's booleans with a check box or Space, and pick a date or timestamp with Alt+Down. Timestamps keep their offset and fractions of a second.",
            "View JSON in a window of its own: press Alt+Down in a JSON cell. In edit mode you can change it there, and BeharDB checks that it is valid JSON before it is saved.",
            "When a connection's name does not say which environment it is, a backup file is named after the environment marked on the connection, such as PROD.",
            "Going back to the tab of a table no longer shows an empty grid after one with fewer columns.",
            "A plug marks a connection in the tree, so it stands apart from the databases under it.",
            "The tree closes a connection it has not used for 15 minutes, and connects again when you need it. Query tabs keep their own connections.",
        ]),
        new("1.4.0",
        [
            "Choose the schemas to back up. Schemas you have no access to start unchecked, so the backup does not fail on them.",
            "A backup file is also named after its connection, so backups of one database from different servers are easy to tell apart.",
            "Put the connections in your own order: right-click one and choose Move up or Move down, or press Alt+Up or Alt+Down.",
            "Right-click in the tree to connect, disconnect, edit or delete a connection, open a query, view data or refresh.",
            "Make a connection read-only in its settings. Its queries can then read, but not change anything.",
            "Mark a connection as Local, Dev, Testing, Staging or Production. A coloured badge shows it in the tree and on every tab.",
        ]),
        new("1.3.0",
        [
            "Open a .sql file with Ctrl+O and save it with Ctrl+S. BeharDB asks before you close a file with unsaved changes.",
            "Selected text in the SQL editor is easy to read in every colour scheme.",
            "Tables are easier to read: compact rows, a calmer selection and numbers aligned to the right.",
            "This home page. Click the blossom in the toolbar to open it.",
            "BeharDB runs on macOS and Linux too. Passwords are kept in the keychain of the Mac, or in the keyring of the Linux desktop.",
        ]),
        new("1.2.0",
        [
            "The SQL editor suggests keywords, tables, columns and functions. Press Ctrl+Space.",
            "Light, dark or the Windows setting, in five colour schemes. Use the palette button at the top right.",
        ]),
        new("1.1.2", ["The arrows in the tree are easier to click."]),
        new("1.1.1", ["A backup of chosen schemas restores into a new database without errors."]),
        new("1.1.0",
        [
            "A connection can list every database of its server. You can create and delete databases there.",
            "Restore can create the database, or replace the one that is there.",
        ]),
    ];

    /// <summary>
    /// The news for the running version. A released build whose entry still has no number shows it under its own.
    /// </summary>
    public static IReadOnlyList<ReleaseNote> For(string currentVersion)
    {
        string? newest = All.FirstOrDefault(n => n.Version is not null)?.Version;
        bool isNewer = Version.TryParse(currentVersion, out var current) && Version.TryParse(newest, out var listed) && current > listed;
        return All
            .Select(n => n.Version is null && isNewer ? n with { Heading = currentVersion } : n)
            .Select(n => n with { Changes = n.Changes.Select(Shortcuts.ForProse).ToList() })
            .ToList();
    }
}
