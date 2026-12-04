using System;
using System.Globalization;
using System.Text;
using ModelContextProtocol;

namespace McpIt;

/// <summary>
/// Turns tool arguments into route-template path segments for the loopback call. Generated tools
/// call this; it is public only so generated code in the consuming assembly can reach it.
/// </summary>
/// <remarks>
/// Values that would change which endpoint the loopback request reaches are refused with an
/// <see cref="McpException"/>, whose message the MCP SDK returns to the agent as a tool error.
/// HttpClient normalizes "." and ".." path segments, so an argument such as <c>../../admin</c>
/// would otherwise leave the tool's own route and call another endpoint with any forwarded
/// credentials.
/// </remarks>
public static class RouteValues
{
    /// <summary>
    /// One route value for a normal <c>{name}</c> token: formatted with the invariant culture and
    /// fully URL-escaped, so a '/' becomes <c>%2F</c> and the value stays one segment.
    /// </summary>
    /// <exception cref="McpException">The value is <c>.</c> or <c>..</c>.</exception>
    public static string Segment(string parameterName, object? value)
    {
        var text = Format(value);
        if (IsDotSegment(text)) throw Invalid(parameterName, text);
        return Uri.EscapeDataString(text);
    }

    /// <summary>
    /// A catch-all (<c>{*name}</c> / <c>{**name}</c>) route value: each '/'-separated segment is
    /// URL-escaped on its own and the separators are kept, so <c>a/b/c.txt</c> fills three segments.
    /// </summary>
    /// <exception cref="McpException">
    /// The value has a <c>.</c> or <c>..</c> segment, a backslash, or a percent-encoded dot, slash or
    /// backslash (<c>%2e</c>, <c>%2f</c>, <c>%5c</c>, any case).
    /// </exception>
    public static string CatchAll(string parameterName, object? value)
    {
        var text = Format(value);
        if (text.IndexOf('\\') >= 0 ||
            text.IndexOf("%2e", StringComparison.OrdinalIgnoreCase) >= 0 ||
            text.IndexOf("%2f", StringComparison.OrdinalIgnoreCase) >= 0 ||
            text.IndexOf("%5c", StringComparison.OrdinalIgnoreCase) >= 0)
            throw Invalid(parameterName, text);

        var segments = text.Split('/');
        var sb = new StringBuilder(text.Length + 16);
        for (var i = 0; i < segments.Length; i++)
        {
            if (IsDotSegment(segments[i])) throw Invalid(parameterName, text);
            if (i > 0) sb.Append('/');
            sb.Append(Uri.EscapeDataString(segments[i]));
        }
        return sb.ToString();
    }

    private static string Format(object? value) =>
        Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;

    private static bool IsDotSegment(string segment) => segment is "." or "..";

    private static McpException Invalid(string parameterName, string value) =>
        new($"Invalid value '{value}' for route parameter '{parameterName}': relative path segments " +
            "('.', '..'), backslashes and percent-encoded dots or slashes are not allowed.");
}
