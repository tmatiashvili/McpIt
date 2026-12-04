using System.ComponentModel;
using McpIt;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpIt.IntegrationTests;

// End-to-end checks of what a loopback call returns to an MCP client, on a real Kestrel app with
// the real MCP endpoint. The probe tool forwards to the registered IMcpEndpointInvoker exactly as
// a generated tool does, so these cover the invoker + SDK path that the agent actually sees.
public class LoopbackResultTests
{
    [McpServerToolType]
    public sealed class ProbeTools
    {
        [McpServerTool(Name = "probe"), Description("Calls GET {path} on this app.")]
        public static Task<string> Probe(IMcpEndpointInvoker invoker, string path, CancellationToken cancellationToken = default)
            => invoker.InvokeAsync("GET", path, null, null, cancellationToken);
    }

    private static async Task<(WebApplication App, McpClient Client)> StartAsync(Action<McpEndpointsOptions> configure)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddMcpEndpoints(configure);
        builder.Services.AddMcpServer()
            .WithHttpTransport(o => o.Stateless = true)
            .WithTools<ProbeTools>();

        var app = builder.Build();
        app.MapGet("/slow", async (CancellationToken ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return "late";
        });
        app.MapMcp("/mcp");
        await app.StartAsync();

        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(new Uri(app.Urls.First()), "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
        });
        var client = await McpClient.CreateAsync(transport);
        return (app, client);
    }

    private static async Task<CallToolResult> Probe(McpClient client, string path) =>
        await client.CallToolAsync("probe", new Dictionary<string, object?> { ["path"] = path });

    private static string TextOf(CallToolResult result) =>
        Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    [Fact]
    public async Task A_timed_out_loopback_call_tells_the_agent_it_timed_out_and_may_still_complete()
    {
        var (app, client) = await StartAsync(o => o.Timeout = TimeSpan.FromMilliseconds(300));
        await using var _ = app;
        await using var __ = client;

        var result = await Probe(client, "slow");

        Assert.True(result.IsError);
        var text = TextOf(result);
        Assert.Contains("did not answer within 300 ms", text);
        Assert.Contains("may still complete", text);
    }
}
