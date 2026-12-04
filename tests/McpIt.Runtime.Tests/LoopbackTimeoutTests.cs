using System;
using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;

namespace McpIt.Runtime.Tests;

// #19: the loopback HttpClient used HttpClient's fixed 100 s timeout, a timeout reached the agent as
// "An error occurred invoking", and apps could not reach the client to add resilience handlers.
public class LoopbackTimeoutTests
{
    private sealed class SlowHandler : HttpMessageHandler
    {
        public bool WasCancelled;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                WasCancelled = true;
                throw;
            }
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private static HttpClientMcpEndpointInvoker Invoker(HttpClient http) =>
        new(http, new HttpContextAccessor(), new McpEndpointsOptions { BaseAddress = new Uri("http://localhost/") });

    private static HttpClient LoopbackClient(IServiceProvider provider) =>
        provider.GetRequiredService<IHttpClientFactory>().CreateClient(McpEndpointsOptions.HttpClientName);

    [Fact]
    public void Default_timeout_is_HttpClients_100_seconds()
    {
        var services = new ServiceCollection();
        services.AddMcpEndpoints();
        using var provider = services.BuildServiceProvider();

        Assert.Equal(TimeSpan.FromSeconds(100), LoopbackClient(provider).Timeout);
    }

    [Fact]
    public void Timeout_option_sets_the_loopback_client_timeout()
    {
        var services = new ServiceCollection();
        services.AddMcpEndpoints(o => o.Timeout = TimeSpan.FromMinutes(5));
        using var provider = services.BuildServiceProvider();

        Assert.Equal(TimeSpan.FromMinutes(5), LoopbackClient(provider).Timeout);
    }

    [Fact]
    public void Timeout_option_accepts_infinite()
    {
        var services = new ServiceCollection();
        services.AddMcpEndpoints(o => o.Timeout = Timeout.InfiniteTimeSpan);
        using var provider = services.BuildServiceProvider();

        Assert.Equal(Timeout.InfiniteTimeSpan, LoopbackClient(provider).Timeout);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Timeout_option_rejects_zero_and_negative_values(int seconds)
    {
        var services = new ServiceCollection();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            services.AddMcpEndpoints(o => o.Timeout = TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void The_typed_client_is_registered_under_the_documented_name()
    {
        // Apps can configure the loopback client by name (resilience handlers, primary handler, ...).
        var services = new ServiceCollection();
        services.AddMcpEndpoints();
        services.AddHttpClient(McpEndpointsOptions.HttpClientName)
            .ConfigureHttpClient(c => c.DefaultRequestHeaders.Add("X-Configured", "yes"));
        using var provider = services.BuildServiceProvider();

        // The typed invoker is built from the same named client.
        var invoker = provider.GetRequiredService<IMcpEndpointInvoker>();
        Assert.IsType<HttpClientMcpEndpointInvoker>(invoker);
        Assert.True(LoopbackClient(provider).DefaultRequestHeaders.Contains("X-Configured"));
    }

    [Fact]
    public void AddMcpEndpoints_overload_exposes_the_loopback_IHttpClientBuilder()
    {
        var services = new ServiceCollection();
        IHttpClientBuilder? seen = null;
        services.AddMcpEndpoints(o => o.Timeout = TimeSpan.FromSeconds(30), builder =>
        {
            seen = builder;
            builder.ConfigureHttpClient(c => c.DefaultRequestHeaders.Add("X-Resilience", "on"));
        });
        using var provider = services.BuildServiceProvider();

        Assert.NotNull(seen);
        Assert.Equal(McpEndpointsOptions.HttpClientName, seen!.Name);
        var client = LoopbackClient(provider);
        Assert.True(client.DefaultRequestHeaders.Contains("X-Resilience"));
        Assert.Equal(TimeSpan.FromSeconds(30), client.Timeout);
    }

    [Fact]
    public async Task A_timeout_reaches_the_agent_as_an_McpException_with_the_limit_and_the_retry_risk()
    {
        var http = new HttpClient(new SlowHandler()) { Timeout = TimeSpan.FromMilliseconds(50) };

        var ex = await Assert.ThrowsAsync<McpException>(() =>
            Invoker(http).InvokeAsync("POST", "bookings", null, null, CancellationToken.None));

        Assert.Contains("POST /bookings", ex.Message);
        Assert.Contains("50 ms", ex.Message);
        Assert.Contains("may still", ex.Message);
        Assert.IsAssignableFrom<OperationCanceledException>(ex.InnerException);
    }

    [Fact]
    public async Task Cancelling_the_MCP_request_cancels_the_loopback_call()
    {
        // The generated tool passes the MCP request's CancellationToken (cancelled by
        // notifications/cancelled) to the invoker; it must cancel the HTTP call and surface as a
        // cancellation, not as a timeout error.
        var handler = new SlowHandler();
        var http = new HttpClient(handler);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Invoker(http).InvokeAsync("GET", "orders/1", null, null, cts.Token));

        Assert.True(handler.WasCancelled);
    }
}
