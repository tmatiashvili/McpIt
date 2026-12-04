using System;
using System.Net;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace McpIt.Runtime.Tests;

// #27: [McpTool(TimeoutSeconds = n)] reaches the invoker as McpToolOutputShape.Timeout and limits
// that one loopback call; McpEndpointsOptions.Timeout (the HttpClient timeout) stays the upper bound.
public class ToolTimeoutTests
{
    // Answers after Delay (infinite by default), honouring cancellation.
    private sealed class DelayedHandler(TimeSpan delay) : HttpMessageHandler
    {
        public bool WasCancelled;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(delay, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                WasCancelled = true;
                throw;
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("done") };
        }
    }

    private static HttpClientMcpEndpointInvoker Invoker(HttpClient http) =>
        new(http, new HttpContextAccessor(), new McpEndpointsOptions { BaseAddress = new Uri("http://localhost/") });

    private static McpToolOutputShape Limit(TimeSpan timeout) => new(null, null, null) { Timeout = timeout };

    private static string TextOf(CallToolResult result) =>
        Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    [Fact]
    public void Shape_has_no_timeout_by_default()
    {
        Assert.Null(new McpToolOutputShape(null, null, null).Timeout);
        Assert.Null(new McpToolOutputShape(null, null, null, McpStructuredContent.Object).Timeout);
    }

    [Fact]
    public async Task The_per_tool_timeout_abandons_the_call_with_an_McpException_naming_the_tool_limit()
    {
        var handler = new DelayedHandler(Timeout.InfiniteTimeSpan);
        var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };

        var ex = await Assert.ThrowsAsync<McpException>(() => Invoker(http).InvokeToolAsync(
            "POST", "bookings", null, null, null, Limit(TimeSpan.FromMilliseconds(100)), CancellationToken.None));

        Assert.Contains("POST /bookings", ex.Message);
        Assert.Contains("100 ms", ex.Message);
        Assert.Contains("[McpTool(TimeoutSeconds)]", ex.Message);
        Assert.Contains("may still complete", ex.Message);
        Assert.IsAssignableFrom<OperationCanceledException>(ex.InnerException);
        Assert.True(handler.WasCancelled);
    }

    [Fact]
    public async Task The_per_tool_timeout_applies_below_the_HttpClient_timeout()
    {
        var http = new HttpClient(new DelayedHandler(Timeout.InfiniteTimeSpan)) { Timeout = TimeSpan.FromSeconds(30) };

        var ex = await Assert.ThrowsAsync<McpException>(() => Invoker(http).InvokeToolAsync(
            "GET", "reports/1", null, null, null, Limit(TimeSpan.FromMilliseconds(100)), CancellationToken.None));

        Assert.Contains("100 ms", ex.Message);
        Assert.Contains("[McpTool(TimeoutSeconds)]", ex.Message);
    }

    [Fact]
    public async Task The_per_tool_timeout_also_limits_upload_tools()
    {
        // #27 x #30: multipart (McpFormBody) calls go through SendFormAsync, which must pass the
        // tool's limit on like the JSON path does.
        var handler = new DelayedHandler(Timeout.InfiniteTimeSpan);
        var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var form = new McpFormBody()
            .AddField("Title", "scan")
            .AddFile("File", new McpFileArgument { FileName = "a.txt", ContentBase64 = "aGk=" });

        var ex = await Assert.ThrowsAsync<McpException>(() => Invoker(http).InvokeToolAsync(
            "POST", "documents", null, form, typeof(McpFormBody), Limit(TimeSpan.FromMilliseconds(100)), CancellationToken.None));

        Assert.Contains("POST /documents", ex.Message);
        Assert.Contains("[McpTool(TimeoutSeconds)]", ex.Message);
        Assert.True(handler.WasCancelled);
    }

    [Fact]
    public async Task A_call_that_answers_within_the_per_tool_timeout_succeeds()
    {
        var http = new HttpClient(new DelayedHandler(TimeSpan.FromMilliseconds(20))) { Timeout = Timeout.InfiniteTimeSpan };

        var result = await Invoker(http).InvokeToolAsync(
            "GET", "reports/1", null, null, null, Limit(TimeSpan.FromSeconds(10)), CancellationToken.None);

        Assert.NotEqual(true, result.IsError);
        Assert.Equal("done", TextOf(result));
    }

    [Fact]
    public async Task Cancelling_the_MCP_request_still_cancels_instead_of_reporting_a_timeout()
    {
        var handler = new DelayedHandler(Timeout.InfiniteTimeSpan);
        var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Invoker(http).InvokeToolAsync(
            "GET", "reports/1", null, null, null, Limit(TimeSpan.FromSeconds(30)), cts.Token));

        Assert.IsNotType<McpException>(ex);
        Assert.True(handler.WasCancelled);
    }

    [Fact]
    public async Task A_per_tool_timeout_above_the_HttpClient_timeout_is_capped_by_it()
    {
        var http = new HttpClient(new DelayedHandler(Timeout.InfiniteTimeSpan)) { Timeout = TimeSpan.FromMilliseconds(100) };

        var ex = await Assert.ThrowsAsync<McpException>(() => Invoker(http).InvokeToolAsync(
            "POST", "bookings", null, null, null, Limit(TimeSpan.FromSeconds(300)), CancellationToken.None));

        // The HttpClient limit fired: the message names it and says it capped the tool's longer limit.
        Assert.Contains("100 ms", ex.Message);
        Assert.Contains("McpEndpointsOptions.Timeout", ex.Message);
        Assert.Contains("5 min", ex.Message);
        Assert.Contains("may still complete", ex.Message);
    }

    [Fact]
    public async Task Without_a_per_tool_timeout_the_HttpClient_message_is_unchanged()
    {
        var http = new HttpClient(new DelayedHandler(Timeout.InfiniteTimeSpan)) { Timeout = TimeSpan.FromMilliseconds(50) };

        var ex = await Assert.ThrowsAsync<McpException>(() => Invoker(http).InvokeToolAsync(
            "POST", "bookings", null, null, null, null, CancellationToken.None));

        Assert.Contains("did not answer within 50 ms (McpEndpointsOptions.Timeout)", ex.Message);
        Assert.DoesNotContain("TimeoutSeconds", ex.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1000)]
    public async Task A_zero_negative_or_infinite_shape_timeout_sets_no_limit(int milliseconds)
    {
        var http = new HttpClient(new DelayedHandler(TimeSpan.FromMilliseconds(30))) { Timeout = Timeout.InfiniteTimeSpan };
        var timeout = milliseconds == -1000 ? Timeout.InfiniteTimeSpan : TimeSpan.FromMilliseconds(milliseconds);

        var result = await Invoker(http).InvokeToolAsync(
            "GET", "reports/1", null, null, null, Limit(timeout), CancellationToken.None);

        Assert.Equal("done", TextOf(result));
    }

    // ------------------------------------------------------------------ default interface implementation

    // A custom invoker written against the string member only: InvokeToolAsync is the default
    // interface implementation, which applies the per-tool timeout around InvokeAsync.
    private sealed class CustomInvoker(TimeSpan delay) : IMcpEndpointInvoker
    {
        public bool WasCancelled;

        public async Task<string> InvokeAsync(string httpMethod, string relativePath, string? queryString,
            string? jsonBody, CancellationToken cancellationToken = default)
        {
            try
            {
                await Task.Delay(delay, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                WasCancelled = true;
                throw;
            }
            return "custom";
        }
    }

#pragma warning disable IL2026, IL3050 // default body path; no body is sent here
    private static Task<CallToolResult> CallDefault(IMcpEndpointInvoker invoker, McpToolOutputShape? shape, CancellationToken ct) =>
        invoker.InvokeToolAsync("POST", "bookings", null, null, null, shape, ct);
#pragma warning restore IL2026, IL3050

    [Fact]
    public async Task The_default_implementation_honours_the_per_tool_timeout()
    {
        var invoker = new CustomInvoker(Timeout.InfiniteTimeSpan);

        var ex = await Assert.ThrowsAsync<McpException>(() =>
            CallDefault(invoker, Limit(TimeSpan.FromMilliseconds(100)), CancellationToken.None));

        Assert.Contains("POST /bookings", ex.Message);
        Assert.Contains("100 ms", ex.Message);
        Assert.Contains("[McpTool(TimeoutSeconds)]", ex.Message);
        Assert.True(invoker.WasCancelled);
    }

    [Fact]
    public async Task The_default_implementation_propagates_caller_cancellation()
    {
        var invoker = new CustomInvoker(Timeout.InfiniteTimeSpan);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CallDefault(invoker, Limit(TimeSpan.FromSeconds(30)), cts.Token));

        Assert.IsNotType<McpException>(ex);
    }

    [Fact]
    public async Task The_default_implementation_returns_answers_within_the_limit()
    {
        var result = await CallDefault(
            new CustomInvoker(TimeSpan.FromMilliseconds(10)), Limit(TimeSpan.FromSeconds(10)), CancellationToken.None);

        Assert.Equal("custom", TextOf(result));
    }
}
