using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace McpIt;

public static class QueryStringBuilder
{
    /// <summary>Joins non-null "key=value" pairs into a query string, or returns null if none.</summary>
    public static string? Build(string?[] pairs)
    {
        var present = pairs.Where(p => p is not null).ToArray();
        return present.Length == 0 ? null : string.Join("&", present!);
    }

    /// <summary>
    /// One query-string entry for a simple query parameter or a member of a flattened
    /// <c>[FromQuery]</c> / <c>[AsParameters]</c> object, as model binding reads it: null when
    /// <paramref name="value"/> is null, the key repeated once per non-null item for a collection
    /// (<c>ids=1&amp;ids=2</c>; null when it has no items), otherwise <c>key=value</c>. A string is
    /// one value, and a <c>byte[]</c> is one base64 value, as MVC's byte-array binder reads it.
    /// Values use the invariant culture (dates in round-trip "O" format, booleans as
    /// <c>true</c>/<c>false</c>) and are URL-escaped. <paramref name="key"/> must already be escaped.
    /// </summary>
    public static string? Pair(string key, object? value)
    {
        if (value is null) return null;
        if (value is byte[] bytes) return key + "=" + Uri.EscapeDataString(Convert.ToBase64String(bytes));
        if (value is not string && value is IEnumerable items)
        {
            var parts = new List<string>();
            foreach (var item in items)
                if (item is not null) parts.Add(key + "=" + Uri.EscapeDataString(Format(item)));
            return parts.Count == 0 ? null : string.Join("&", parts);
        }
        return key + "=" + Uri.EscapeDataString(Format(value));
    }

    internal static string Format(object value) => value switch
    {
        bool b => b ? "true" : "false",
        DateTime dt => dt.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset dto => dto.ToString("O", CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
    };
}
