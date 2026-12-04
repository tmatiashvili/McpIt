using System.Text.Json;
using McpIt;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpIt.IntegrationTests;

// call_tool registered by hand, without WithToolSearch's rewrite filter, must fail closed:
// dispatching to the target from InvokeAsync would skip the call-tool filters (authorization,
// scope gates) that a direct tools/call of the target runs through.
public sealed class CallToolWithoutFilterTests
{
    [Fact]
    public async Task Hand_registered_call_tool_does_not_invoke_the_target()
    {
        var invoked = 0;
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<McpServerTool>(new CountingTool("refundInvoice", () => invoked++));
        builder.Services.AddSingleton<McpServerTool>(new McpCallToolTool(new McpToolSearchOptions { EnableCallTool = true }));
        builder.Services.AddMcpServer()
            .WithHttpTransport(o => o.Stateless = true)
            // A gate that would deny the target: it must never be bypassed.
            .WithRequestFilters(f => f.AddCallToolFilter(next => (ctx, ct) =>
                ctx.Params?.Name == "refundInvoice"
                    ? new ValueTask<CallToolResult>(new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = "denied" }] })
                    : next(ctx, ct)));

        await using var app = builder.Build();
        app.MapMcp("/mcp");
        await app.StartAsync();

        var http = app.GetTestClient();
        await using var client = await McpClient.CreateAsync(new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, "/mcp"), TransportMode = HttpTransportMode.StreamableHttp },
            http, loggerFactory: null, ownsHttpClient: false));

        var result = await client.CallToolAsync("call_tool", new Dictionary<string, object?> { ["name"] = "refundInvoice" });

        Assert.True(result.IsError);
        Assert.Contains("WithToolSearch", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
        Assert.Equal(0, invoked);
    }

    private sealed class CountingTool(string name, Action onInvoke) : McpServerTool
    {
        public override Tool ProtocolTool { get; } = new()
        {
            Name = name,
            InputSchema = JsonDocument.Parse("""{"type":"object"}""").RootElement.Clone(),
        };

        public override IReadOnlyList<object> Metadata { get; } = [];

        public override ValueTask<CallToolResult> InvokeAsync(
            RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
        {
            onInvoke();
            return new(new CallToolResult { Content = [new TextContentBlock { Text = "refunded" }] });
        }
    }
}
