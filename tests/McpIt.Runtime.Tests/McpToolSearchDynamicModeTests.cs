using McpIt;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpIt.Runtime.Tests;

// Dynamic tool search mode (#29): options, validation, the bounded per-session sets, the
// tools/list filter and the server wiring. The notification and the per-session lists over a
// real stateful server are covered in McpIt.IntegrationTests/DynamicToolSearchEndToEndTests.
public class McpToolSearchDynamicModeTests
{
    private static readonly McpToolDescriptor[] Catalog =
    [
        new("listOrders") { Description = "Lists orders.", AlwaysListed = true },
        new("getOrder") { Description = "Gets one order." },
        new("cancelOrder") { Description = "Cancels an order." },
        new("refundInvoice") { Description = "Refunds an invoice." },
    ];

    private static readonly Func<string, bool> AllRegistered = _ => true;

    [Fact]
    public void MaxDiscoveredTools_defaults_to_20()
    {
        Assert.Equal(20, new McpToolSearchOptions().MaxDiscoveredTools);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(McpToolSearchOptions.MaxDiscoveredToolsCap + 1)]
    public void MaxDiscoveredTools_out_of_range_throws_in_dynamic_mode_only(int max)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection().AddMcpServer()
            .WithToolSearch(Catalog, o => { o.Mode = ToolSearchMode.Dynamic; o.MaxDiscoveredTools = max; }));

        new ServiceCollection().AddMcpServer()
            .WithToolSearch(Catalog, o => { o.Mode = ToolSearchMode.SearchOnly; o.MaxDiscoveredTools = max; });
    }

    [Fact]
    public void Sessions_keep_the_most_recently_found_tools_up_to_the_bound()
    {
        var sessions = new McpToolSearchSessions(new HashSet<string>(["a", "b", "c", "d"]), maxPerSession: 2);

        Assert.True(sessions.Discover("s1", ["a"], AllRegistered));
        Assert.True(sessions.Discover("s1", ["b"], AllRegistered));
        // Found again: no change, but "a" becomes the most recent.
        Assert.False(sessions.Discover("s1", ["a"], AllRegistered));
        // "c" evicts "b", the least recently found.
        Assert.True(sessions.Discover("s1", ["c"], AllRegistered));
        Assert.Equal(["a", "c"], sessions.Snapshot("s1")!.Order());

        // One search returning more than the bound keeps its best matches (listed first).
        Assert.True(sessions.Discover("s2", ["d", "c", "b", "a"], AllRegistered));
        Assert.Equal(["c", "d"], sessions.Snapshot("s2")!.Order());
    }

    [Fact]
    public void Sessions_only_take_hidden_registered_catalog_tools()
    {
        var sessions = new McpToolSearchSessions(new HashSet<string>(["a", "b"]), maxPerSession: 5);

        Assert.False(sessions.Discover("s", ["pinned", "unknown"], AllRegistered));
        Assert.False(sessions.Discover("s", ["a"], name => name != "a"));
        Assert.Null(sessions.Snapshot("s"));

        Assert.True(sessions.Discover("s", ["a", "b"], AllRegistered));
        Assert.Equal(1, sessions.Count);
    }

    [Fact]
    public void Sessions_are_independent_and_removed_on_end()
    {
        var sessions = new McpToolSearchSessions(new HashSet<string>(["a", "b"]), maxPerSession: 5);
        sessions.Discover("s1", ["a"], AllRegistered);
        sessions.Discover("s2", ["b"], AllRegistered);
        sessions.Discover(null, ["b"], AllRegistered);

        Assert.Equal(["a"], sessions.Snapshot("s1")!);
        Assert.Equal(["b"], sessions.Snapshot("s2")!);
        Assert.Equal(["b"], sessions.Snapshot(null)!);

        sessions.Remove("s1");
        Assert.Null(sessions.Snapshot("s1"));
        Assert.Equal(2, sessions.Count);
    }

    [Fact]
    public async Task Tools_list_adds_the_sessions_found_tools_to_the_pinned_ones()
    {
        // The helper's server has no session id (like stdio), so its key is "".
        var names = await McpToolSearchModeTests.ListedNames(Catalog, o => o.Mode = ToolSearchMode.Dynamic,
            sessions => sessions!.Discover(null, ["cancelOrder"], AllRegistered));

        Assert.Equal(["cancelOrder", "listOrders", "ping", "search_tools"], names);
    }

    [Fact]
    public async Task Tools_list_before_any_search_matches_search_only_mode()
    {
        var dynamic = await McpToolSearchModeTests.ListedNames(Catalog, o => o.Mode = ToolSearchMode.Dynamic);
        var searchOnly = await McpToolSearchModeTests.ListedNames(Catalog, o => o.Mode = ToolSearchMode.SearchOnly);

        Assert.Equal(searchOnly, dynamic);
        Assert.Equal(["listOrders", "ping", "search_tools"], dynamic);
    }

    [Fact]
    public void Dynamic_mode_advertises_tools_list_changed()
    {
        var services = new ServiceCollection();
        services.AddMcpServer().WithToolSearch(Catalog, o => o.Mode = ToolSearchMode.Dynamic);
        using var p = services.BuildServiceProvider();

        Assert.True(p.GetRequiredService<IOptions<McpServerOptions>>().Value.Capabilities?.Tools?.ListChanged);
    }

    [Fact]
    public void Dynamic_mode_with_a_stateless_http_transport_fails_with_a_clear_message()
    {
        var services = new ServiceCollection();
        services.AddMcpServer()
            .WithHttpTransport(o => o.Stateless = true)
            .WithToolSearch(Catalog, o => o.Mode = ToolSearchMode.Dynamic);
        using var p = services.BuildServiceProvider();

        var ex = Assert.Throws<OptionsValidationException>(
            () => p.GetRequiredService<IOptions<HttpServerTransportOptions>>().Value);
        Assert.Contains("ToolSearchMode.Dynamic", ex.Message);
        Assert.Contains("Stateless", ex.Message);
        Assert.Contains("SearchOnly", ex.Message);
    }

    [Fact]
    public void Search_only_mode_with_a_stateless_http_transport_is_fine()
    {
        var services = new ServiceCollection();
        services.AddMcpServer()
            .WithHttpTransport(o => o.Stateless = true)
            .WithToolSearch(Catalog, o => o.Mode = ToolSearchMode.SearchOnly);
        using var p = services.BuildServiceProvider();

        Assert.True(p.GetRequiredService<IOptions<HttpServerTransportOptions>>().Value.Stateless);
    }

    [Fact]
    public async Task Session_state_is_dropped_when_the_session_run_loop_ends_and_the_app_handler_still_runs()
    {
        var appHandlerRan = false;
        var services = new ServiceCollection();
        services.AddMcpServer()
#pragma warning disable MCPEXP002 // experimental SDK API, used here as an app would
            .WithHttpTransport(o => o.RunSessionHandler = (_, _, _) => { appHandlerRan = true; return Task.CompletedTask; })
#pragma warning restore MCPEXP002
            .WithToolSearch(Catalog, o => o.Mode = ToolSearchMode.Dynamic);
        await using var p = services.BuildServiceProvider();

        var sessions = p.GetServices<McpServerTool>().OfType<McpToolSearchTool>().Single().Sessions!;
        sessions.Discover(null, ["getOrder"], AllRegistered);
        Assert.Equal(1, sessions.Count);

        var options = p.GetRequiredService<IOptions<McpServerOptions>>().Value;
        await using var server = McpServer.Create(new StreamServerTransport(Stream.Null, Stream.Null), options, serviceProvider: p);
#pragma warning disable MCPEXP002
        var run = p.GetRequiredService<IOptions<HttpServerTransportOptions>>().Value.RunSessionHandler!;
#pragma warning restore MCPEXP002
        await run(new Microsoft.AspNetCore.Http.DefaultHttpContext(), server, CancellationToken.None);

        Assert.True(appHandlerRan);
        Assert.Equal(0, sessions.Count);
    }

    [Fact]
    public void Dynamic_description_tells_the_model_found_tools_join_the_list()
    {
        var description = new McpToolSearchTool(
            new McpToolIndex(Catalog),
            new McpToolSearchOptions { Mode = ToolSearchMode.Dynamic, EnableCallTool = true }).ProtocolTool.Description;

        Assert.Contains("added to your tool list", description);
        Assert.Contains("list_changed", description);
        Assert.Contains("inputSchema", description);
        Assert.Contains("call_tool", description);
    }

    [Fact]
    public void Other_modes_have_no_session_state()
    {
        foreach (var mode in new[] { ToolSearchMode.ListAll, ToolSearchMode.SearchOnly })
        {
            var services = new ServiceCollection();
            services.AddMcpServer().WithToolSearch(Catalog, o => o.Mode = mode);
            using var p = services.BuildServiceProvider();
            Assert.Null(p.GetServices<McpServerTool>().OfType<McpToolSearchTool>().Single().Sessions);
        }
    }
}
