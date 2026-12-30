using System;
using System.Collections.Generic;
using System.Linq;

namespace BeharDB.App.Services;

/// <summary>What a connection is used for, shown as a badge so that production is not mistaken for a test database.</summary>
/// <param name="Id">The value kept in the connection profile, or null for no environment.</param>
/// <param name="Code">The short form on the badge.</param>
/// <param name="BrushKey">The badge's colour: a token that is text-safe on the surfaces in every scheme.</param>
public sealed record ConnectionEnvironment(string? Id, string Name, string Code, string BrushKey)
{
    /// <summary>Not marked, as all connections were before there were environments. It has no badge.</summary>
    public static ConnectionEnvironment None { get; } = new(null, "None", "", "BeharTextMutedBrush");

    /// <summary>Every choice in the connection dialog, <see cref="None"/> first.</summary>
    public static IReadOnlyList<ConnectionEnvironment> All { get; } =
    [
        None,
        new("local", "Local", "LOCAL", "BeharTextMutedBrush"),
        new("dev", "Dev", "DEV", "BeharSuccessBrush"),
        new("testing", "Testing", "TEST", "BeharInfoBrush"),
        new("staging", "Staging", "STAGE", "BeharWarningBrush"),
        new("production", "Production", "PROD", "BeharDangerBrush"),
    ];

    /// <summary>
    /// Whether a word names an environment, as "STG" does in a connection named "Shop STG": the ids, names and
    /// codes above, and the short forms people often use.
    /// </summary>
    public static bool IsEnvironmentWord(string word) => EnvironmentWords.Contains(word);

    private static readonly HashSet<string> EnvironmentWords = new(
        All.Where(e => e.Id is not null).SelectMany(e => new[] { e.Id!, e.Name, e.Code })
            .Concat(["localhost", "development", "develop", "tst", "qa", "uat", "stg", "preprod", "prd", "live"]),
        StringComparer.OrdinalIgnoreCase);

    /// <summary>The environment with this id, or <see cref="None"/> for an id that is unknown, for example from a newer version.</summary>
    public static ConnectionEnvironment Find(string? id) =>
        All.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)) ?? None;
}
