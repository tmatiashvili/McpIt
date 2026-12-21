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
    public void Repeating_an_oversized_search_does_not_signal_transient_evictions()
    {
        string[] names = ["a", "b", "c"];
        var sessions = new McpToolSearchSessions(new HashSet<string>(names), 2);
        Assert.True(sessions.Begin("session"));
        Assert.True(sessions.Discover("session", names, AllRegistered));
        Assert.False(sessions.Discover("session", names, AllRegistered));
        Assert.True(sessions.Snapshot("session")!.SetEquals(["a", "b"]));
    }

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
        sessions.Begin("s1");
        sessions.Begin("s2");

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
        sessions.Begin("s");

        Assert.False(sessions.Discover("s", ["pinned", "unknown"], AllRegistered));
        Assert.False(sessions.Discover("s", ["a"], name => name != "a"));
        Assert.Empty(sessions.Snapshot("s")!);

        Assert.True(sessions.Discover("s", ["a", "b"], AllRegistered));
        Assert.Equal(1, sessions.Count);
    }

    [Fact]
    public void Sessions_are_independent_and_removed_on_end()
    {
        var sessions = new McpToolSearchSessions(new HashSet<string>(["a", "b"]), maxPerSession: 5);
        sessions.Begin("s1");
        sessions.Begin("s2");
        sessions.Discover("s1", ["a"], AllRegistered);
        sessions.Discover("s2", ["b"], AllRegistered);
        sessions.Discover(null, ["b"], AllRegistered);   // id-less (stdio): registered on first use

        Assert.Equal(["a"], sessions.Snapshot("s1")!);
        Assert.Equal(["b"], sessions.Snapshot("s2")!);
        Assert.Equal(["b"], sessions.Snapshot(null)!);
        Assert.Equal(3, sessions.Count);

        sessions.End("s1");
        Assert.Null(sessions.Snapshot("s1"));
        Assert.Equal(2, sessions.Count);
    }

    [Fact]
    public void Discover_for_an_unknown_session_id_is_a_no_op()
    {
        var sessions = new McpToolSearchSessions(new HashSet<string>(["a"]), maxPerSession: 5);

        Assert.False(sessions.Discover("never-started", ["a"], AllRegistered));
        Assert.Null(sessions.Snapshot("never-started"));
        Assert.Equal(0, sessions.Count);
    }

    [Fact]
    public void Discover_after_the_session_ended_creates_no_entry()
    {
        var sessions = new McpToolSearchSessions(new HashSet<string>(["a", "b"]), maxPerSession: 5);
        Assert.True(sessions.Begin("s"));
        Assert.True(sessions.Discover("s", ["a"], AllRegistered));
        sessions.End("s");

        // A search_tools call that completes after the session's run loop ended.
        Assert.False(sessions.Discover("s", ["b"], AllRegistered));
        Assert.Null(sessions.Snapshot("s"));
        Assert.Equal(0, sessions.Count);
    }

    [Fact]
    public void Begin_for_a_tracked_id_is_refused_so_the_first_owner_keeps_its_entry()
    {
        var sessions = new McpToolSearchSessions(new HashSet<string>(["a"]), maxPerSession: 5);
        Assert.True(sessions.Begin("s"));
        Assert.False(sessions.Begin("s"));
        Assert.Equal(1, sessions.Count);
    }

    [Fact]
    public void Over_the_session_cap_new_sessions_get_no_state_and_live_ones_are_kept()
    {
        var sessions = new McpToolSearchSessions(new HashSet<string>(["a"]), maxPerSession: 5, maxSessions: 2);
        Assert.True(sessions.Begin("s1"));
        Assert.True(sessions.Begin("s2"));
        sessions.Discover("s1", ["a"], AllRegistered);

        Assert.False(sessions.Begin("s3"));
        Assert.False(sessions.Discover("s3", ["a"], AllRegistered));
        Assert.Null(sessions.Snapshot("s3"));
        Assert.False(sessions.Discover(null, ["a"], AllRegistered));   // id-less key obeys the cap too
        Assert.Equal(["a"], sessions.Snapshot("s1")!);
        Assert.Equal(2, sessions.Count);

        // A slot frees up when a session ends.
        sessions.End("s2");
        Assert.True(sessions.Begin("s3"));
        Assert.True(sessions.Discover("s3", ["a"], AllRegistered));
    }

    [Fact]
    public void Default_session_cap_is_10000()
    {
        Assert.Equal(10_000, McpToolSearchSessions.MaxTrackedSessions);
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
    public async Task Session_is_tracked_while_its_run_loop_runs_and_the_app_handler_still_runs()
    {
        McpToolSearchSessions? sessions = null;
        int? countDuringRun = null;
        bool? discoveredDuringRun = null;
        var services = new ServiceCollection();
        services.AddMcpServer()
#pragma warning disable MCPEXP002 // experimental SDK API, used here as an app would
            .WithHttpTransport(o => { o.Stateless = false; o.RunSessionHandler = (_, server, _) =>
            {
                countDuringRun = sessions!.Count;
                discoveredDuringRun = sessions.Discover(server.SessionId, ["getOrder"], AllRegistered);
                return Task.CompletedTask;
            }; })
#pragma warning restore MCPEXP002
            .WithToolSearch(Catalog, o => o.Mode = ToolSearchMode.Dynamic);
        await using var p = services.BuildServiceProvider();

        sessions = p.GetServices<McpServerTool>().OfType<McpToolSearchTool>().Single().Sessions!;
        Assert.Equal(0, sessions.Count);

        var options = p.GetRequiredService<IOptions<McpServerOptions>>().Value;
        await using var server = McpServer.Create(new StreamServerTransport(Stream.Null, Stream.Null), options, serviceProvider: p);
#pragma warning disable MCPEXP002
        var run = p.GetRequiredService<IOptions<HttpServerTransportOptions>>().Value.RunSessionHandler!;
#pragma warning restore MCPEXP002
        await run(new Microsoft.AspNetCore.Http.DefaultHttpContext(), server, CancellationToken.None);

        // Registered when the run loop started, so the app's handler (standing in for the
        // session's requests) could add tools; gone once it ended.
        Assert.Equal(1, countDuringRun);
        Assert.True(discoveredDuringRun);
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
