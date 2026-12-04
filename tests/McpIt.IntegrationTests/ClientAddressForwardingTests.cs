using McpIt;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace McpIt.IntegrationTests;

// End-to-end check for McpEndpointsOptions.ForwardClientAddress (#10) on a real loopback Kestrel
// app (TestServer has no remote address). "/relay" stands in for the MCP endpoint: it runs a
// loopback call through the registered IMcpEndpointInvoker exactly as a generated tool does.
// "/whoami" stands in for a rate-limited endpoint and reports the client IP it sees after
// UseForwardedHeaders. The outer request simulates a caller behind a reverse proxy by sending
// X-Forwarded-For from loopback, which the default ForwardedHeadersOptions trusts.
public class ClientAddressForwardingTests
{
    private static async Task<(WebApplication App, HttpClient Client)> StartAsync(bool forwardClientAddress)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.Configure<ForwardedHeadersOptions>(o => o.ForwardedHeaders = ForwardedHeaders.XForwardedFor);
        builder.Services.AddMcpEndpoints(o => o.ForwardClientAddress = forwardClientAddress);

        var app = builder.Build();
        app.UseForwardedHeaders();
        app.MapGet("/whoami", (HttpContext ctx) => ctx.Connection.RemoteIpAddress?.ToString() ?? "(none)");
        app.MapGet("/relay", (IMcpEndpointInvoker invoker, CancellationToken ct) =>
            invoker.InvokeAsync("GET", "whoami", null, null, ct));
        await app.StartAsync();

        return (app, new HttpClient { BaseAddress = new Uri(app.Urls.First()) });
    }

    private static async Task<string> RelayFrom(HttpClient client, string clientIp)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/relay");
        request.Headers.Add("X-Forwarded-For", clientIp);
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task Endpoint_sees_the_mcp_caller_ip_when_ForwardClientAddress_is_on()
    {
        var (app, client) = await StartAsync(forwardClientAddress: true);
        await using var _ = app;
        using var __ = client;

        Assert.Equal("203.0.113.7", await RelayFrom(client, "203.0.113.7"));
        Assert.Equal("2001:db8::42", await RelayFrom(client, "2001:db8::42"));
    }

    [Fact]
    public async Task Endpoint_sees_loopback_when_ForwardClientAddress_is_off()
    {
        var (app, client) = await StartAsync(forwardClientAddress: false);
        await using var _ = app;
        using var __ = client;

        Assert.Equal("127.0.0.1", await RelayFrom(client, "203.0.113.7"));
    }
}
