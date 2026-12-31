using System;
using System.Globalization;
using System.Text.RegularExpressions;
using BeharDB.Providers.Abstractions;

namespace BeharDB.App.ViewModels;

/// <summary>Keep the clock reading separate from its zone so the machine's time zone never enters an edit.</summary>
internal sealed record TimestampValue(DateTime? Value, string Zone)
{
    public static bool Supports(ColumnInfo column) =>
        (column.ClrType == typeof(DateTime) || column.ClrType == typeof(DateTimeOffset))
        && column.DataTypeName.StartsWith("timestamp", StringComparison.OrdinalIgnoreCase);

    public static TimestampValue? Read(ColumnInfo column, object? value)
    {
        bool zoned = column.ClrType == typeof(DateTimeOffset)
            || column.DataTypeName.StartsWith("timestamptz", StringComparison.OrdinalIgnoreCase)
            || column.DataTypeName.EndsWith(" with time zone", StringComparison.OrdinalIgnoreCase);
        switch (value)
        {
            case null or DBNull or DefaultValue or "infinity" or "-infinity":
                return new(null, zoned ? "+00" : "");
            case DateTime date:
                return new(date, zoned || date.Kind == DateTimeKind.Utc ? "+00" : "");
            case DateTimeOffset date:
                return new(date.DateTime, date.ToString("zzz", CultureInfo.InvariantCulture));
            case string text:
                // A pending edit can include a non-UTC offset or a named PostgreSQL zone.
                var match = Regex.Match(text.Trim(),
                    @"^(?<clock>\d{4}-\d{2}-\d{2}[ T]\d{2}:\d{2}(?::\d{2}(?:\.\d{1,7})?)?)(?<zone> ?(?:[Zz]|[+-]\d{2}(?::?\d{2})?)| [A-Za-z][A-Za-z0-9_+./-]*)?$");
                if (match.Success && DateTime.TryParseExact(match.Groups["clock"].Value.Replace('T', ' '),
                    ["yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy-MM-dd HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var clock))
                {
                    return new(clock, match.Groups["zone"].Value);
                }
                return null;
            default:
                return null;
        }
    }

    public string Format(DateTime day, TimeSpan time)
    {
        // The time picker edits whole seconds. Retain any fraction supplied by the database.
        long fraction = (Value?.Ticks ?? 0) % TimeSpan.TicksPerSecond;
        var timestamp = day.Date.Add(time).AddTicks(fraction);
        return timestamp.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture) + Zone;
    }
}
