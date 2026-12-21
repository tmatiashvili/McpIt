using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol;

namespace McpIt.Runtime.Tests;

public class EndpointMetricsTests
{
    private sealed class Handler(string outcome) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return outcome switch
            {
                "timeout" => throw new OperationCanceledException(),
                "error" => throw new HttpRequestException("transport failure"),
                "http_error" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)),
                _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))
            };
        }
    }

    [Theory]
    [InlineData("success", 200, "get", "GET")]
    [InlineData("http_error", 404, "POST", "POST")]
    [InlineData("timeout", null, "PUT", "PUT")]
    [InlineData("canceled", null, "PATCH", "PATCH")]
    [InlineData("error", null, "private-verb", "_OTHER")]
    public async Task Each_dispatch_records_one_call_and_duration_with_bounded_tags(
        string outcome, int? status, string method, string expectedMethod)
    {
        // Scope listener callbacks to this trace so other test classes can invoke endpoints concurrently.
        using var parent = new Activity("endpoint-metrics-test").Start();
        Activity? span = null;
        using var activities = new ActivityListener
        {
            ShouldListenTo = source => source.Name == McpItTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = a => { if (a.Parent == parent) span = a; }
        };
        ActivitySource.AddActivityListener(activities);

        var measurements = new List<(string Name, double Value, Dictionary<string, object?> Tags)>();
        using var meter = new MeterListener();
        meter.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == McpItTelemetry.MeterName &&
                instrument.Name is "mcpit.endpoint.calls" or "mcpit.endpoint.duration")
                listener.EnableMeasurementEvents(instrument);
        };
        void Save(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            if (Activity.Current?.Parent == parent)
                measurements.Add((instrument.Name, value, tags.ToArray().ToDictionary(t => t.Key, t => t.Value)));
        }
        meter.SetMeasurementEventCallback<long>((i, v, tags, _) => Save(i, v, tags));
        meter.SetMeasurementEventCallback<double>((i, v, tags, _) => Save(i, v, tags));
        meter.Start();

        using var http = new HttpClient(new Handler(outcome));
        var invoker = new HttpClientMcpEndpointInvoker(http, new HttpContextAccessor(),
            new McpEndpointsOptions { BaseAddress = new Uri("http://localhost") });
        var token = new CancellationToken(outcome == "canceled");
        var exception = await Record.ExceptionAsync(() => invoker.SendAsync(method, "private/path", "secret=yes", null, token));

        switch (outcome)
        {
            case "timeout": Assert.IsType<McpException>(exception); break;
            case "canceled": Assert.IsAssignableFrom<OperationCanceledException>(exception); break;
            case "error": Assert.IsType<HttpRequestException>(exception); break;
            default: Assert.Null(exception); break;
        }
        Assert.NotNull(span);
        Assert.Equal(outcome, span.GetTagItem("mcpit.outcome"));
        Assert.Equal(outcome is "timeout" or "http_error" or "error" ? ActivityStatusCode.Error : ActivityStatusCode.Unset, span.Status);
        Assert.Equal(1d, Assert.Single(measurements, m => m.Name == "mcpit.endpoint.calls").Value);
        Assert.True(Assert.Single(measurements, m => m.Name == "mcpit.endpoint.duration").Value >= 0);
        Assert.All(measurements, measurement =>
        {
            Assert.Equal(status.HasValue ? 3 : 2, measurement.Tags.Count);
            Assert.Equal(expectedMethod, measurement.Tags["http.request.method"]);
            Assert.Equal(outcome, measurement.Tags["mcpit.outcome"]);
            if (status.HasValue)
                Assert.Equal(status.Value, measurement.Tags["http.response.status_code"]);
        });
    }
}
