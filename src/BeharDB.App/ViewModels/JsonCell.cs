using System;
using System.Text.Json;
using BeharDB.Providers.Abstractions;

namespace BeharDB.App.ViewModels;

internal static class JsonCell
{
    internal sealed record Problem(string Message, int Line = 1, int ByteIndex = 0);

    public static bool IsJson(ColumnInfo column) =>
        column.DataTypeName.Equals("json", StringComparison.OrdinalIgnoreCase)
        || column.DataTypeName.Equals("jsonb", StringComparison.OrdinalIgnoreCase);

    /// <summary>Both cell editors must accept a single JSON value, including a scalar or JSON null.</summary>
    public static Problem? Validate(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new("Enter a JSON value. Empty text is not valid JSON.");
        }
        try
        {
            // Validation does not reformat the value or impose the pretty printer's depth limit.
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = int.MaxValue });
            return null;
        }
        catch (JsonException error)
        {
            // The parser appends zero-based coordinates. Present them once, starting at one.
            string reason = error.Message.Contains("trailing comma", StringComparison.OrdinalIgnoreCase)
                ? "Remove the trailing comma." : error.Message.Split(" LineNumber:", 2)[0];
            return error is { LineNumber: { } line, BytePositionInLine: { } position }
                ? new($"Invalid JSON at line {line + 1}, byte {position + 1}. {reason}", (int)line + 1, (int)position)
                : new($"Invalid JSON. {reason}");
        }
        catch (ArgumentException)
        {
            return new("Invalid JSON. The text contains an invalid Unicode character.");
        }
    }
}
