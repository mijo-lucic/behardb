using System.Runtime.CompilerServices;
using BeharDB.Providers.Abstractions;

namespace BeharDB.Core;

/// <summary>One event of a running script, tagged with the statement it belongs to.</summary>
/// <param name="Index">Zero-based position of the statement in the script.</param>
public sealed record ScriptEvent(int Index, SqlStatement Statement, QueryEvent Event);

public static class QueryRunner
{
    /// <summary>
    /// Splits a script with the engine's dialect and runs the statements in order on one
    /// session, streaming their events. The script stops at the first failed statement.
    /// </summary>
    public static async IAsyncEnumerable<ScriptEvent> RunScriptAsync(
        IDbSession session,
        ISqlDialect dialect,
        string script,
        ExecuteOptions? options = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var statements = dialect.SplitStatements(script);
        for (int i = 0; i < statements.Count; i++)
        {
            bool failed = false;
            await foreach (var e in session.Queries.ExecuteAsync(statements[i], options, ct))
            {
                failed |= e is QueryFailed;
                yield return new ScriptEvent(i, statements[i], e);
            }

            if (failed)
            {
                yield break;
            }
        }
    }
}
