using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace McpIt;

internal readonly struct SearchTelemetry
{
    private static readonly Counter<long> Calls = McpItTelemetry.Meter.CreateCounter<long>("mcpit.search.calls", "{call}", "Tool search calls.");
    private static readonly Histogram<double> Duration = McpItTelemetry.Meter.CreateHistogram<double>("mcpit.search.duration", "s", "Tool search duration.");
    private static readonly Histogram<long> Matches = McpItTelemetry.Meter.CreateHistogram<long>("mcpit.search.matches", "{match}", "Matches returned per successful search.");

    private readonly long _start;
    private readonly Activity? _activity;
    private readonly string _mode;

    internal SearchTelemetry(ToolSearchMode mode)
    {
        _start = Calls.Enabled || Duration.Enabled || Matches.Enabled ? Stopwatch.GetTimestamp() : 0;
        _mode = mode switch
        {
            ToolSearchMode.Dynamic => "dynamic",
            ToolSearchMode.SearchOnly => "search_only",
            _ => "list_all"
        };
        _activity = McpItActivitySource.Source.StartActivity("mcpit.search");
        _activity?.SetTag("mcpit.search.mode", _mode);
    }

    internal void Finish(string outcome, int count)
    {
        using var activity = _activity;
        activity?.SetTag("mcpit.outcome", outcome);
        if (outcome == "error") activity?.SetStatus(ActivityStatusCode.Error);

        if (_start == 0) return;
        var seconds = Stopwatch.GetElapsedTime(_start).TotalSeconds;
        var tags = new TagList { { "mcpit.search.mode", _mode }, { "mcpit.outcome", outcome } };
        Calls.Add(1, tags);
        Duration.Record(seconds, tags);
        if (outcome == "success") Matches.Record(count, tags);
    }
}
