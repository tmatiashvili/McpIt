using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace McpIt.IntegrationTests;

// The SDK subscribes to process-wide instruments. Isolate this collection so the exact
// count cannot include a request from a concurrently running integration test.
[CollectionDefinition("OpenTelemetry", DisableParallelization = true)]
public sealed class OpenTelemetryCollection { }

[Collection("OpenTelemetry")]
public sealed class OpenTelemetryTests
{
    [Fact]
    public async Task Loopback_request_exports_a_span_counter_and_duration_histogram()
    {
        using var factory = new WebApplicationFactory<Program>();
        using var http = factory.Server.CreateClient();
        var invoker = new HttpClientMcpEndpointInvoker(http, new HttpContextAccessor(),
            new McpEndpointsOptions { BaseAddress = http.BaseAddress });

        var spans = new List<Activity>();
        var metrics = new List<Metric>();
        using var traces = Sdk.CreateTracerProviderBuilder()
            .AddSource(McpItTelemetry.SourceName)
            .AddInMemoryExporter(spans)
            .Build();
        using var meter = Sdk.CreateMeterProviderBuilder()
            .AddMeter(McpItTelemetry.MeterName)
            .AddInMemoryExporter(metrics)
            .Build();

        await invoker.InvokeAsync("GET", "/orders/1", null, null);
        Assert.True(traces.ForceFlush());
        Assert.True(meter.ForceFlush());

        var span = Assert.Single(spans, s => s.OperationName == "mcpit.endpoint.invoke");
        Assert.Equal(McpItTelemetry.SourceName, span.Source.Name);
        Assert.Equal("GET", span.GetTagItem("http.request.method"));
        Assert.Equal("200", span.GetTagItem("http.response.status_code")?.ToString());
        Assert.Equal("success", span.GetTagItem("mcpit.outcome"));

        var calls = Assert.Single(metrics, m => m.Name == "mcpit.endpoint.calls");
        Assert.Equal(MetricType.LongSum, calls.MetricType);
        var duration = Assert.Single(metrics, m => m.Name == "mcpit.endpoint.duration");
        Assert.Equal(MetricType.Histogram, duration.MetricType);
        Assert.Equal("s", duration.Unit);
        AssertMeasurement(calls);
        AssertMeasurement(duration);
    }

    private static void AssertMeasurement(Metric metric)
    {
        Assert.Equal(McpItTelemetry.MeterName, metric.MeterName);
        var count = 0;
        foreach (ref readonly var point in metric.GetMetricPoints())
        {
            count++;
            var tags = new Dictionary<string, object?>();
            foreach (var tag in point.Tags)
                tags.Add(tag.Key, tag.Value);
            Assert.Equal("GET", tags["http.request.method"]);
            Assert.Equal("200", tags["http.response.status_code"]?.ToString());
            Assert.Equal("success", tags["mcpit.outcome"]);
            if (metric.MetricType == MetricType.LongSum)
                Assert.Equal(1L, point.GetSumLong());
            else
            {
                Assert.Equal(1L, point.GetHistogramCount());
                Assert.True(point.GetHistogramSum() >= 0);
            }
        }
        Assert.Equal(1, count);
    }
}
