using System.Text.Json;
using McpIt;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpIt.IntegrationTests;

// Dynamic tool search mode (#29) over a real stateful Streamable HTTP server (in-memory
// TestServer) and the SDK's own client: tools/list starts small, search_tools adds the found
// tools to that session's list and sends notifications/tools/list_changed, the set is bounded
// per session, other sessions are unaffected, and the state goes away with the session.
public sealed class DynamicToolSearchEndToEndTests : IAsyncLifetime
{
    private static readonly McpToolDescriptor[] Catalog =
    [
        new("listOrders") { Title = "List Orders", Description = "Lists orders, newest first.", Parameters = ["status"], ReadOnly = true },
        new("getOrder") { Title = "Get Order", Description = "Gets one order.", Parameters = ["id"], ReadOnly = true },
        new("cancelOrder") { Title = "Cancel Order", Description = "Cancels an order that has not shipped.", Parameters = ["id", "reason"], Destructive = true },
        new("refundInvoice") { Title = "Refund Invoice", Description = "Refunds a paid invoice.", Parameters = ["id"], Destructive = true },
        new("listInvoices") { Title = "List Invoices", Description = "Lists unpaid invoices.", ReadOnly = true },
        new("getProfile") { Title = "Get Profile", Description = "Gets the caller profile.", ReadOnly = true, AlwaysListed = true },
    ];

    private WebApplication? _app;
    private HttpClient? _http;
    private readonly List<McpClient> _clients = [];

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();

        foreach (var d in Catalog)
            builder.Services.AddSingleton<McpServerTool>(new EchoTool(d.Name));
        builder.Services.AddSingleton<McpServerTool>(new EchoTool("ping"));

        builder.Services.AddMcpServer()
            .WithHttpTransport(o => o.Stateless = false)   // Dynamic needs sessions; SDK 2.x defaults to stateless
            .WithToolSearch(Catalog, o =>
            {
                o.Mode = ToolSearchMode.Dynamic;
                o.MaxDiscoveredTools = 2;
                o.EnableCallTool = true;
            });

        _app = builder.Build();
        _app.MapMcp("/mcp");
        await _app.StartAsync();
        _http = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        foreach (var c in _clients) await c.DisposeAsync();
        if (_app is not null) await _app.DisposeAsync();
    }

    private async Task<(McpClient Client, ListChangedCounter Changes)> ConnectAsync()
    {
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(_http!.BaseAddress!, "/mcp"),
                TransportMode = HttpTransportMode.StreamableHttp,
            },
            _http,
            loggerFactory: null,
            ownsHttpClient: false);
        var client = await McpClient.CreateAsync(transport);
        _clients.Add(client);

        var changes = new ListChangedCounter();
        client.RegisterNotificationHandler(NotificationMethods.ToolListChangedNotification, (_, _) =>
        {
            changes.Signal();
            return ValueTask.CompletedTask;
        });
        return (client, changes);
    }

    private static async Task<string[]> ListAsync(McpClient client) =>
        (await client.ListToolsAsync()).Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

    private static async Task<string[]> SearchAsync(McpClient client, string query, int? limit = null)
    {
        var args = new Dictionary<string, object?> { ["query"] = query };
        if (limit is not null) args["limit"] = limit;
        var result = await client.CallToolAsync("search_tools", args);
        using var doc = JsonDocument.Parse(Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
        return doc.RootElement.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("name").GetString()!).ToArray();
    }

    private McpToolSearchSessions Sessions =>
        _app!.Services.GetServices<McpServerTool>().OfType<McpToolSearchTool>().Single().Sessions!;

    [Fact]
    public async Task Server_advertises_tools_list_changed()
    {
        var (client, _) = await ConnectAsync();

        Assert.True(client.ServerCapabilities.Tools?.ListChanged);
    }

    [Fact]
    public async Task Found_tools_join_the_sessions_list_after_a_list_changed_notification()
    {
        var (client, changes) = await ConnectAsync();

        Assert.Equal(["call_tool", "getProfile", "ping", "search_tools"], await ListAsync(client));

        var found = await SearchAsync(client, "cancel order", limit: 1);
        Assert.Equal(["cancelOrder"], found);
        await changes.WaitForAsync(1);

        var listed = await client.ListToolsAsync();
        Assert.Equal(["call_tool", "cancelOrder", "getProfile", "ping", "search_tools"],
            listed.Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal));

        // The listed tool is the real one, callable directly.
        var result = await client.CallToolAsync("cancelOrder", new Dictionary<string, object?> { ["id"] = 1 });
        Assert.Equal("cancelOrder", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
    }

    [Fact]
    public async Task Finding_the_same_tool_again_sends_no_notification()
    {
        var (client, changes) = await ConnectAsync();

        await SearchAsync(client, "cancel order", limit: 1);
        await changes.WaitForAsync(1);
        await SearchAsync(client, "cancel order", limit: 1);
        // A later change proves the stream is live; the repeated search must not have counted.
        await SearchAsync(client, "refund invoice", limit: 1);
        await changes.WaitForAsync(2);

        Assert.Equal(2, changes.Count);
    }

    [Fact]
    public async Task The_set_is_bounded_and_the_least_recently_found_tool_leaves()
    {
        var (client, changes) = await ConnectAsync();

        await SearchAsync(client, "cancel order", limit: 1);
        await SearchAsync(client, "refund invoice", limit: 1);
        await SearchAsync(client, "list unpaid invoices", limit: 1);
        await changes.WaitForAsync(3);

        var names = await ListAsync(client);
        Assert.Contains("listInvoices", names);
        Assert.Contains("refundInvoice", names);
        Assert.DoesNotContain("cancelOrder", names);   // MaxDiscoveredTools = 2

        // Evicted from the list, but still callable by name.
        var result = await client.CallToolAsync("cancelOrder", new Dictionary<string, object?> { ["id"] = 1 });
        Assert.NotEqual(true, result.IsError);
    }

    [Fact]
    public async Task Another_session_does_not_see_the_found_tools()
    {
        var (first, changes) = await ConnectAsync();
        var (second, _) = await ConnectAsync();

        await SearchAsync(first, "cancel order", limit: 1);
        await changes.WaitForAsync(1);

        Assert.Contains("cancelOrder", await ListAsync(first));
        Assert.Equal(["call_tool", "getProfile", "ping", "search_tools"], await ListAsync(second));
    }

    [Fact]
    public async Task Session_state_is_dropped_when_the_session_ends()
    {
        var (client, changes) = await ConnectAsync();
        // Tracked from the session's start, not from its first search.
        Assert.Equal(1, Sessions.Count);
        await SearchAsync(client, "cancel order", limit: 1);
        await changes.WaitForAsync(1);
        Assert.Equal(1, Sessions.Count);

        // Disposing the client sends DELETE for the session; the server ends its run loop.
        _clients.Remove(client);
        await client.DisposeAsync();

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (Sessions.Count != 0 && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        Assert.Equal(0, Sessions.Count);
    }

    [Fact]
    public async Task Stateless_http_transport_fails_at_startup()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddMcpServer()
            .WithHttpTransport(o => o.Stateless = true)
            .WithToolSearch(Catalog, o => o.Mode = ToolSearchMode.Dynamic);

        await using var app = builder.Build();
        var ex = await Assert.ThrowsAsync<OptionsValidationException>(async () =>
        {
            app.MapMcp("/mcp");
            await app.StartAsync();
        });
        Assert.Contains("ToolSearchMode.Dynamic", ex.Message);
        Assert.Contains("Stateless", ex.Message);
    }

    private sealed class ListChangedCounter
    {
        private int _count;
        private readonly SemaphoreSlim _signal = new(0);

        public int Count => Volatile.Read(ref _count);

        public void Signal()
        {
            Interlocked.Increment(ref _count);
            _signal.Release();
        }

        public async Task WaitForAsync(int count)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (Count < count)
                await _signal.WaitAsync(cts.Token);
        }
    }

    private sealed class EchoTool(string name) : McpServerTool
    {
        public override Tool ProtocolTool { get; } = new()
        {
            Name = name,
            InputSchema = JsonDocument.Parse("""{"type":"object","properties":{"id":{"type":"integer"}}}""").RootElement.Clone(),
        };

        public override IReadOnlyList<object> Metadata { get; } = [];

        public override ValueTask<CallToolResult> InvokeAsync(
            RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default) =>
            new(new CallToolResult { Content = [new TextContentBlock { Text = name }] });
    }
}
