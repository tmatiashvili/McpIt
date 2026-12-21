using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace McpIt;

internal static class EndpointMetrics
{
    private static readonly Counter<long> Calls =
        McpItTelemetry.Meter.CreateCounter<long>("mcpit.endpoint.calls", "{call}", "Loopback endpoint calls.");
    private static readonly Histogram<double> Duration =
        McpItTelemetry.Meter.CreateHistogram<double>("mcpit.endpoint.duration", "s", "Loopback endpoint call duration.");

    internal static long Start() => Calls.Enabled || Duration.Enabled ? Stopwatch.GetTimestamp() : 0;

    internal static void Record(long started, string method, int? status, string outcome)
    {
        if (started == 0)
            return;

        var elapsed = Stopwatch.GetElapsedTime(started).TotalSeconds;
        var tags = new TagList
        {
            { "http.request.method", KnownMethod(method) },
            { "mcpit.outcome", outcome }
        };
        if (status.HasValue)
            tags.Add("http.response.status_code", status.Value);
        Calls.Add(1, tags);
        Duration.Record(elapsed, tags);
    }

    // Custom verbs may contain tenant or user data. Keep metric dimensions bounded.
    private static string KnownMethod(string method) => method?.ToUpperInvariant() switch
    {
        string verb and ("GET" or "HEAD" or "POST" or "PUT" or "DELETE" or "CONNECT" or "OPTIONS" or "TRACE" or "PATCH") => verb,
        _ => "_OTHER"
    };
}
