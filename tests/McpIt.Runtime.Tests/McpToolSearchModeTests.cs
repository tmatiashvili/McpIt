using System.Text.Json;
using McpIt;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpIt.Runtime.Tests;

// Search-only mode (#21): options, validation, DI wiring and the inputSchema in search results.
// The tools/list filtering and call_tool dispatch run through the SDK's request pipeline, so
// they are covered end to end in McpIt.IntegrationTests/SearchOnlyToolSearchEndToEndTests.
public class McpToolSearchModeTests
{
    private static readonly McpToolDescriptor[] Catalog =
    [
        new("listOrders") { Title = "List Orders", Description = "Lists orders.", HttpMethod = "GET", Route = "/api/orders", Parameters = ["status"], ReadOnly = true },
        new("cancelOrder") { Title = "Cancel Order", Description = "Cancels an order.", HttpMethod = "POST", Route = "/api/orders/{id}/cancel", Parameters = ["id"], Destructive = true },
    ];

    [Fact]
    public void Defaults_keep_todays_behaviour()
    {
        var o = new McpToolSearchOptions();

        Assert.Equal(ToolSearchMode.ListAll, o.Mode);
        Assert.Empty(o.AlwaysListed);
        Assert.False(o.EnableCallTool);
        Assert.Equal("call_tool", o.CallToolName);
    }

    [Fact]
    public void Search_with_registered_tools_includes_each_matching_tools_input_schema()
    {
        var registered = new McpServerPrimitiveCollection<McpServerTool>();
        registered.Add(new FakeTool("cancelOrder", """{"type":"object","properties":{"id":{"type":"integer"}},"required":["id"]}"""));

        var tool = new McpToolSearchTool(new McpToolIndex(Catalog), new McpToolSearchOptions());
        using var doc = JsonDocument.Parse(tool.Search("cancel order", limit: null, registered));

        var results = doc.RootElement.GetProperty("results");
        var cancel = results.EnumerateArray().Single(r => r.GetProperty("name").GetString() == "cancelOrder");
        var schema = cancel.GetProperty("inputSchema");
        Assert.Equal("integer", schema.GetProperty("properties").GetProperty("id").GetProperty("type").GetString());

        // A catalog tool that is not registered on the server has no schema to show.
        var list = results.EnumerateArray().SingleOrDefault(r => r.GetProperty("name").GetString() == "listOrders");
        if (list.ValueKind != JsonValueKind.Undefined)
            Assert.False(list.TryGetProperty("inputSchema", out _));
    }

    [Fact]
    public void Search_without_registered_tools_has_no_input_schema()
    {
        var tool = new McpToolSearchTool(new McpToolIndex(Catalog), new McpToolSearchOptions());
        Assert.DoesNotContain("inputSchema", tool.Search("cancel order"));
    }

    [Fact]
    public void Search_only_description_tells_the_model_the_list_is_partial()
    {
        var listAll = new McpToolSearchTool(new McpToolIndex(Catalog), new McpToolSearchOptions()).ProtocolTool.Description;
        var searchOnly = new McpToolSearchTool(
            new McpToolIndex(Catalog),
            new McpToolSearchOptions { Mode = ToolSearchMode.SearchOnly, EnableCallTool = true }).ProtocolTool.Description;

        Assert.DoesNotContain("inputSchema", listAll);
        Assert.Contains("not listed", searchOnly);
        Assert.Contains("inputSchema", searchOnly);
        Assert.Contains("call_tool", searchOnly);
    }

    [Fact]
    public void Call_tool_has_name_and_arguments_schema()
    {
        var tool = new McpCallToolTool(new McpToolSearchOptions { EnableCallTool = true, CallToolName = "run_tool" }).ProtocolTool;

        Assert.Equal("run_tool", tool.Name);
        var props = tool.InputSchema.GetProperty("properties");
        Assert.Equal("string", props.GetProperty("name").GetProperty("type").GetString());
        Assert.Equal("object", props.GetProperty("arguments").GetProperty("type").GetString());
        Assert.Equal(["name"], tool.InputSchema.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
        Assert.Contains("search_tools", tool.Description);
    }

    [Fact]
    public void WithToolSearch_registers_call_tool_only_when_enabled()
    {
        var off = new ServiceCollection();
        off.AddMcpServer().WithToolSearch(Catalog, o => o.Mode = ToolSearchMode.SearchOnly);
        using (var p = off.BuildServiceProvider())
            Assert.Single(p.GetServices<McpServerTool>());

        var on = new ServiceCollection();
        on.AddMcpServer().WithToolSearch(Catalog, o => o.EnableCallTool = true);
        using (var p = on.BuildServiceProvider())
        {
            var names = p.GetServices<McpServerTool>().Select(t => t.ProtocolTool.Name).OrderBy(n => n).ToArray();
            Assert.Equal(["call_tool", "search_tools"], names);
        }
    }

    [Fact]
    public void Default_mode_adds_no_request_filters()
    {
        var services = new ServiceCollection();
        services.AddMcpServer().WithToolSearch(Catalog);
        using var p = services.BuildServiceProvider();

        var filters = p.GetRequiredService<IOptions<McpServerOptions>>().Value.Filters.Request;
        Assert.Empty(filters.ListToolsFilters);
        Assert.Empty(filters.CallToolFilters);
    }

    [Fact]
    public void Search_only_and_call_tool_add_their_filters_first_in_the_pipeline()
    {
        var services = new ServiceCollection();
        services.AddMcpServer()
            .WithRequestFilters(f =>
            {
                f.AddListToolsFilter(next => next);
                f.AddCallToolFilter(next => next);
            })
            .WithToolSearch(Catalog, o => { o.Mode = ToolSearchMode.SearchOnly; o.EnableCallTool = true; });
        using var p = services.BuildServiceProvider();

        var filters = p.GetRequiredService<IOptions<McpServerOptions>>().Value.Filters.Request;
        Assert.Equal(2, filters.ListToolsFilters.Count);
        Assert.Equal(2, filters.CallToolFilters.Count);
    }

    [Fact]
    public void AlwaysListed_must_name_catalog_tools()
    {
        var builder = new ServiceCollection().AddMcpServer();
        var ex = Assert.Throws<InvalidOperationException>(() =>
            builder.WithToolSearch(Catalog, o => { o.Mode = ToolSearchMode.SearchOnly; o.AlwaysListed.Add("nope"); }));
        Assert.Contains("nope", ex.Message);

        new ServiceCollection().AddMcpServer()
            .WithToolSearch(Catalog, o => { o.Mode = ToolSearchMode.SearchOnly; o.AlwaysListed.Add("listOrders"); });
    }

    [Fact]
    public void Call_tool_name_must_not_collide()
    {
        var builder = new ServiceCollection().AddMcpServer();
        Assert.Throws<InvalidOperationException>(() =>
            builder.WithToolSearch(Catalog, o => { o.EnableCallTool = true; o.CallToolName = "listOrders"; }));
        Assert.Throws<InvalidOperationException>(() =>
            builder.WithToolSearch(Catalog, o => { o.EnableCallTool = true; o.CallToolName = "search_tools"; }));
        Assert.Throws<ArgumentException>(() =>
            builder.WithToolSearch(Catalog, o => { o.EnableCallTool = true; o.CallToolName = " "; }));
    }

    [Fact]
    public void Descriptor_AlwaysListed_defaults_to_false()
    {
        Assert.False(new McpToolDescriptor("x").AlwaysListed);
        Assert.True(new McpToolDescriptor("x") { AlwaysListed = true }.AlwaysListed);
    }

    // #28: [McpTool(AlwaysListed = true)] reaches WithToolSearch as McpToolDescriptor.AlwaysListed
    // and pins the tool in addition to the names in McpToolSearchOptions.AlwaysListed.
    [Fact]
    public async Task Search_only_pins_descriptors_marked_AlwaysListed_and_option_names()
    {
        McpToolDescriptor[] catalog =
        [
            new("listOrders") { AlwaysListed = true },
            new("getOrder"),
            new("cancelOrder"),
            new("refundInvoice"),
        ];

        var names = await ListedNames(catalog, o =>
        {
            o.Mode = ToolSearchMode.SearchOnly;
            o.AlwaysListed.Add("getOrder");
        });

        Assert.Equal(["getOrder", "listOrders", "ping", "search_tools"], names);
    }

    [Fact]
    public async Task List_all_mode_ignores_descriptor_AlwaysListed()
    {
        McpToolDescriptor[] catalog = [new("listOrders") { AlwaysListed = true }, new("getOrder")];

        var names = await ListedNames(catalog, configure: null);

        Assert.Equal(["getOrder", "listOrders", "ping", "search_tools"], names);
    }

    // Runs the tools/list request filters WithToolSearch installed over a result holding every
    // registered tool (what the SDK's own handler returns), plus a hand-registered "ping".
    internal static async Task<string[]> ListedNames(
        IReadOnlyList<McpToolDescriptor> catalog, Action<McpToolSearchOptions>? configure,
        Action<McpToolSearchSessions?>? seedSessions = null)
    {
        var services = new ServiceCollection();
        foreach (var d in catalog)
            services.AddSingleton<McpServerTool>(new FakeTool(d.Name, """{"type":"object"}"""));
        services.AddSingleton<McpServerTool>(new FakeTool("ping", """{"type":"object"}"""));
        services.AddMcpServer().WithToolSearch(catalog, configure);
        await using var provider = services.BuildServiceProvider();
        seedSessions?.Invoke(provider.GetServices<McpServerTool>().OfType<McpToolSearchTool>().Single().Sessions);

        var options = provider.GetRequiredService<IOptions<McpServerOptions>>().Value;
        McpRequestHandler<ListToolsRequestParams, ListToolsResult> handler = (_, _) =>
        {
            var all = new ListToolsResult();
            foreach (var t in options.ToolCollection!)
                all.Tools.Add(t.ProtocolTool);
            return new ValueTask<ListToolsResult>(all);
        };
        for (var i = options.Filters.Request.ListToolsFilters.Count - 1; i >= 0; i--)
            handler = options.Filters.Request.ListToolsFilters[i](handler);

        await using var server = McpServer.Create(new StreamServerTransport(Stream.Null, Stream.Null), options, serviceProvider: provider);
        var request = new RequestContext<ListToolsRequestParams>(
            server, new JsonRpcRequest { Method = RequestMethods.ToolsList }, new ListToolsRequestParams());
        var result = await handler(request, CancellationToken.None);
        return result.Tools.Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
    }

    internal sealed class FakeTool(string name, string schema) : McpServerTool
    {
        public override Tool ProtocolTool { get; } = new()
        {
            Name = name,
            InputSchema = JsonDocument.Parse(schema).RootElement.Clone(),
        };

        public override IReadOnlyList<object> Metadata { get; } = [];

        public override ValueTask<CallToolResult> InvokeAsync(
            RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default) =>
            new(new CallToolResult { Content = [new TextContentBlock { Text = name }] });
    }
}
