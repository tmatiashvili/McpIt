using System;
using System.Globalization;
using System.Threading;

namespace McpIt;

// Timeout handling shared by HttpClientMcpEndpointInvoker and the default
// IMcpEndpointInvoker.InvokeToolAsync: the per-tool limit from [McpTool(TimeoutSeconds)] (#27) and the
// messages the agent gets when a loopback call is abandoned (#19).
internal static class LoopbackTimeout
{
    private const string RetryRisk =
        "The endpoint may still complete it: check its effect before retrying a call that changes data.";

    // CancellationTokenSource.CancelAfter accepts at most int.MaxValue milliseconds (about 24.8 days);
    // anything longer is treated as no per-tool limit.
    private static readonly TimeSpan MaxLimit = TimeSpan.FromMilliseconds(int.MaxValue - 1);

    /// <summary>The tool's usable per-tool limit, or null when it sets none (unset, zero, negative or infinite).</summary>
    internal static TimeSpan? Of(McpToolOutputShape? output) =>
        output?.Timeout is { } t && t > TimeSpan.Zero && t <= MaxLimit ? t : null;

    /// <summary>
    /// A token source linked to <paramref name="cancellationToken"/> that also cancels after
    /// <paramref name="limit"/>, or null when there is no limit.
    /// </summary>
    internal static CancellationTokenSource? Start(TimeSpan? limit, CancellationToken cancellationToken)
    {
        if (limit is not { } t)
            return null;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(t);
        return cts;
    }

    internal static string ToolLimitMessage(string httpMethod, string path, TimeSpan limit) =>
        $"The endpoint call {httpMethod} /{path} did not answer within {Format(limit)} " +
        "(the tool's [McpTool(TimeoutSeconds)] limit) and was abandoned. " + RetryRisk;

    internal static string ClientLimitMessage(string httpMethod, string path, TimeSpan clientTimeout, TimeSpan? toolLimit)
    {
        // A per-tool limit above the HttpClient timeout never fires; say so, since it is the likely surprise.
        var capped = toolLimit is { } t && t > clientTimeout
            ? $", which caps the tool's {Format(t)} [McpTool(TimeoutSeconds)] limit; set it to at least that or Timeout.InfiniteTimeSpan"
            : string.Empty;
        return $"The endpoint call {httpMethod} /{path} did not answer within {Format(clientTimeout)} " +
            $"(McpEndpointsOptions.Timeout{capped}) and was abandoned. " + RetryRisk;
    }

    internal static string Format(TimeSpan t)
    {
        var inv = CultureInfo.InvariantCulture;
        if (t.TotalSeconds < 1)
            return ((int)t.TotalMilliseconds).ToString(inv) + " ms";
        if (t.TotalMinutes >= 1 && t.Seconds == 0 && t.Milliseconds == 0)
            return ((long)t.TotalMinutes).ToString(inv) + " min";
        return t.TotalSeconds.ToString("0.###", inv) + " s";
    }
}
