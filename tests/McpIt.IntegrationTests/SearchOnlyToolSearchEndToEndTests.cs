using System.Collections.Concurrent;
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

// Search-only mode (#21) over a real MCP server (Streamable HTTP, in-memory TestServer) and the
// SDK's own client: tools/list shrinks to the meta-tools, pinned tools and tools outside the
// catalog, search_tools returns input schemas, and every catalog tool stays callable, both by
// name and through call_tool, with the server's call-tool filters seeing the real tool.
public sealed class SearchOnlyToolSearchEndToEndTests : IAsyncLifetime
{
    private static readonly McpToolDescriptor[] Catalog =
    [
        new("listOrders") { Title = "List Orders", Description = "Lists orders, newest first.", HttpMethod = "GET", Route = "/api/orders", Parameters = ["status"], ReadOnly = true },
        new("getOrder") { Title = "Get Order", Description = "Gets one order.", HttpMethod = "GET", Route = "/api/orders/{id}", Parameters = ["id"], ReadOnly = true },
        new("cancelOrder") { Title = "Cancel Order", Description = "Cancels an order that has not shipped.", HttpMethod = "POST", Route = "/api/orders/{id}/cancel", Parameters = ["id", "reason"], Destructive = true },
        new("refundInvoice") { Title = "Refund Invoice", Description = "Refunds a paid invoice.", HttpMethod = "POST", Route = "/api/invoices/{id}/refund", Parameters = ["id"], Destructive = true },
        // [McpTool(AlwaysListed = true)] in generated code (#28).
        new("getProfile") { Title = "Get Profile", Description = "Gets the caller profile.", HttpMethod = "GET", Route = "/api/profile", ReadOnly = true, AlwaysListed = true },
    ];

    private const string IdSchema = """{"type":"object","properties":{"id":{"type":"integer"},"reason":{"type":"string"}},"required":["id"]}""";

    private readonly ConcurrentQueue<string> _filterSaw = new();
    private WebApplication? _app;
    private McpClient? _client;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();

        // Stand-ins for the generated tools, plus one hand-written tool outside the catalog.
        foreach (var d in Catalog)
            builder.Services.AddSingleton<McpServerTool>(new EchoTool(d.Name, IdSchema));
        builder.Services.AddSingleton<McpServerTool>(new EchoTool("ping", """{"type":"object"}"""));

        builder.Services.AddMcpServer()
            .WithHttpTransport(o => o.Stateless = true)
            .WithRequestFilters(f => f.AddCallToolFilter(next => (ctx, ct) =>
            {
                _filterSaw.Enqueue(ctx.Params?.Name ?? "?");
                return next(ctx, ct);
            }))
            .WithToolSearch(Catalog, o =>
            {
                o.Mode = ToolSearchMode.SearchOnly;
                o.AlwaysListed.Add("listOrders");
                o.EnableCallTool = true;
            });

        _app = builder.Build();
        _app.MapMcp("/mcp");
        await _app.StartAsync();

        var http = _app.GetTestClient();
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(http.BaseAddress!, "/mcp"),
                TransportMode = HttpTransportMode.StreamableHttp,
            },
            http,
            loggerFactory: null,
            ownsHttpClient: false);

        _client = await McpClient.CreateAsync(transport);
    }

    public async Task DisposeAsync()
    {
        if (_client is not null) await _client.DisposeAsync();
        if (_app is not null) await _app.DisposeAsync();
    }

    [Fact]
    public async Task Tools_list_shrinks_to_meta_tools_pinned_tools_and_tools_outside_the_catalog()
    {
        var names = (await _client!.ListToolsAsync()).Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

        Assert.Equal(["call_tool", "getProfile", "listOrders", "ping", "search_tools"], names);
    }

    [Fact]
    public async Task Search_results_carry_the_input_schema_and_the_found_tool_can_be_called_by_name()
    {
        var search = await _client!.CallToolAsync(
            "search_tools", new Dictionary<string, object?> { ["query"] = "cancel my order" });

        using var doc = JsonDocument.Parse(TextOf(search));
        var first = doc.RootElement.GetProperty("results")[0];
        Assert.Equal("cancelOrder", first.GetProperty("name").GetString());
        Assert.Equal("integer", first.GetProperty("inputSchema").GetProperty("properties").GetProperty("id").GetProperty("type").GetString());

        // cancelOrder is not in tools/list, but tools/call still accepts it.
        var result = await _client.CallToolAsync(
            "cancelOrder", new Dictionary<string, object?> { ["id"] = 42, ["reason"] = "duplicate" });

        Assert.NotEqual(true, result.IsError);
        Assert.Equal("""cancelOrder {"id":42,"reason":"duplicate"}""", TextOf(result));
    }

    [Fact]
    public async Task Call_tool_dispatches_through_the_server_pipeline()
    {
        var result = await _client!.CallToolAsync(
            "call_tool",
            new Dictionary<string, object?>
            {
                ["name"] = "refundInvoice",
                ["arguments"] = new Dictionary<string, object?> { ["id"] = 7 },
            });

        Assert.NotEqual(true, result.IsError);
        Assert.Equal("""refundInvoice {"id":7}""", TextOf(result));
        // The user's call-tool filter ran for the real tool, not for the call_tool wrapper.
        Assert.Contains("refundInvoice", _filterSaw);
        Assert.DoesNotContain("call_tool", _filterSaw);
    }

    [Fact]
    public async Task Call_tool_accepts_arguments_as_a_json_string()
    {
        var result = await _client!.CallToolAsync(
            "call_tool",
            new Dictionary<string, object?> { ["name"] = "getOrder", ["arguments"] = """{"id":3}""" });

        Assert.Equal("""getOrder {"id":3}""", TextOf(result));
    }

    [Theory]
    [InlineData("nope")]
    [InlineData("call_tool")]
    [InlineData("")]
    public async Task Call_tool_with_an_unknown_or_meta_tool_name_is_a_tool_error(string name)
    {
        var result = await _client!.CallToolAsync(
            "call_tool", new Dictionary<string, object?> { ["name"] = name });

        Assert.True(result.IsError);
        Assert.Contains("search_tools", TextOf(result));
    }

    private static string TextOf(CallToolResult result) =>
        Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    // Echoes its own name and the arguments it received, so the tests can see which tool ran.
    private sealed class EchoTool(string name, string schema) : McpServerTool
    {
        public override Tool ProtocolTool { get; } = new()
        {
            Name = name,
            InputSchema = JsonDocument.Parse(schema).RootElement.Clone(),
        };

        public override IReadOnlyList<object> Metadata { get; } = [];

        public override ValueTask<CallToolResult> InvokeAsync(
            RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
        {
            var args = request.Params?.Arguments is { } a
                ? JsonSerializer.Serialize(a.ToDictionary(kv => kv.Key, kv => kv.Value))
                : "{}";
            return new(new CallToolResult { Content = [new TextContentBlock { Text = $"{name} {args}" }] });
        }
    }
}
