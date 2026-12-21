using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;

namespace McpIt.Runtime.Tests;

public class SearchTelemetryTests
{
    [Theory]
    [InlineData(ToolSearchMode.ListAll, "list_all")]
    [InlineData(ToolSearchMode.SearchOnly, "search_only")]
    [InlineData(ToolSearchMode.Dynamic, "dynamic")]
    public void Search_emits_one_span_and_bounded_metrics(ToolSearchMode mode, string expectedMode)
    {
        using var parent = new Activity("test").Start();
        var spans = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == McpItTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = span =>
            {
                if (span.Parent == parent) spans.Add(span);
            }
        };
        ActivitySource.AddActivityListener(listener);

        var metrics = new List<(string Name, double Value, KeyValuePair<string, object?>[] Tags)>();
        using var meter = new MeterListener();
        meter.InstrumentPublished = (instrument, target) =>
        {
            if (instrument.Meter.Name == McpItTelemetry.MeterName && instrument.Name.StartsWith("mcpit.search.", StringComparison.Ordinal))
                target.EnableMeasurementEvents(instrument);
        };
        void Capture(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags, object? state)
        {
            if (Activity.Current?.Parent == parent)
                metrics.Add((instrument.Name, value, tags.ToArray()));
        }
        meter.SetMeasurementEventCallback<double>(Capture);
        meter.SetMeasurementEventCallback<long>((i, v, t, s) => Capture(i, v, t, s));
        meter.Start();

        var tool = new McpToolSearchTool(new McpToolIndex(McpToolRankerTests.Catalog),
            new McpToolSearchOptions { Mode = mode, ToolName = "private_tool" });
        using var response = JsonDocument.Parse(tool.Search("cancel my order"));
        var count = response.RootElement.GetProperty("results").GetArrayLength();

        var span = Assert.Single(spans);
        Assert.Equal("mcpit.search", span.OperationName);
        Assert.Empty(span.Events);
        Assert.Equal(3, metrics.Count);
        Assert.Equal(1d, metrics.Single(m => m.Name == "mcpit.search.calls").Value);
        Assert.Equal((double)count, metrics.Single(m => m.Name == "mcpit.search.matches").Value);
        Assert.True(metrics.Single(m => m.Name == "mcpit.search.duration").Value >= 0);
        foreach (var tags in metrics.Select(m => m.Tags).Append(span.TagObjects.ToArray()))
        {
            Assert.Equal(2, tags.Length);
            Assert.Equal(expectedMode, tags.Single(t => t.Key == "mcpit.search.mode").Value);
            Assert.Equal("success", tags.Single(t => t.Key == "mcpit.outcome").Value);
        }
    }
}
