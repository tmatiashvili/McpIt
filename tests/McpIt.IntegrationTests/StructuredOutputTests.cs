using System.Text.Json;
using McpIt;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace McpIt.IntegrationTests;

// Issue #22 end to end: the SDK client lists the outputSchema of a generated tool with a typed
// result and receives the endpoint's JSON as structuredContent, through a real loopback call.
public sealed class StructuredOutputTests : IAsyncLifetime
{
    private WebApplication? _app;
    private McpClient? _client;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddControllers()
            .AddApplicationPart(typeof(StructuredOutputTests).Assembly);
        builder.Services.AddMcpServer()
            .WithHttpTransport(o => o.Stateless = true)
            .WithToolsFromAssembly(typeof(StructuredOutputTests).Assembly);
        builder.Services.AddMcpEndpoints();

        _app = builder.Build();
        _app.MapControllers();
        _app.MapMcp("/mcp");
        await _app.StartAsync();

        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(new Uri(_app.Urls.First()), "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
        });
        _client = await McpClient.CreateAsync(transport);
    }

    public async Task DisposeAsync()
    {
        if (_client is not null) await _client.DisposeAsync();
        if (_app is not null) await _app.DisposeAsync();
    }

    private async Task<Tool> ListedTool(string name)
    {
        var tools = await _client!.ListToolsAsync();
        return Assert.Single(tools, t => t.Name == name).ProtocolTool;
    }

    private static string TextOf(CallToolResult result) =>
        Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    [Fact]
    public async Task A_typed_result_is_listed_as_the_output_schema()
    {
        var tool = await ListedTool("structured_getOrder");

        var schema = Assert.NotNull(tool.OutputSchema);
        Assert.Equal("object", schema.GetProperty("type").GetString());
        var props = schema.GetProperty("properties");
        Assert.True(props.TryGetProperty("id", out _), schema.ToString());
        Assert.True(props.TryGetProperty("status", out _), schema.ToString());
        Assert.True(props.TryGetProperty("total", out _), schema.ToString());
    }

    [Fact]
    public async Task The_json_answer_is_returned_as_structured_content_and_text()
    {
        var result = await _client!.CallToolAsync("structured_getOrder", new Dictionary<string, object?> { ["id"] = 7 });

        Assert.NotEqual(true, result.IsError);
        var structured = Assert.NotNull(result.StructuredContent);
        Assert.Equal(7, structured.GetProperty("id").GetInt32());
        Assert.Equal("paid", structured.GetProperty("status").GetString());
        Assert.Equal(12.5m, structured.GetProperty("total").GetDecimal());

        // The text block carries the same JSON for clients that ignore structuredContent.
        using var text = JsonDocument.Parse(TextOf(result));
        Assert.Equal(7, text.RootElement.GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task An_error_answer_has_no_structured_content()
    {
        var result = await _client!.CallToolAsync("structured_getOrder", new Dictionary<string, object?> { ["id"] = 0 });

        Assert.True(result.IsError);
        Assert.Null(result.StructuredContent);
        Assert.StartsWith("HTTP 404", TextOf(result));
    }

    [Fact]
    public async Task A_collection_is_listed_and_returned_wrapped_in_a_result_property()
    {
        var tool = await ListedTool("structured_listOrders");
        var schema = Assert.NotNull(tool.OutputSchema);
        Assert.Equal("object", schema.GetProperty("type").GetString());
        Assert.Contains("array", schema.GetProperty("properties").GetProperty("result").GetProperty("type").ToString());

        var result = await _client!.CallToolAsync("structured_listOrders");

        var structured = Assert.NotNull(result.StructuredContent);
        var items = structured.GetProperty("result");
        Assert.Equal(2, items.GetArrayLength());
        Assert.Equal(2, items[1].GetProperty("id").GetInt32());
    }

    // SDK 2.x lists a bare array schema to 2026-07-28+ clients (SEP-2106) and an object schema to
    // older ones; McpCollectionResult<T> keeps the listed schema and the answer the same object on both.
    [Theory]
    [InlineData(null)]
    [InlineData("2025-11-25")]
    [InlineData("2025-06-18")]
    public async Task A_collection_schema_matches_the_answer_on_every_protocol_version(string? protocolVersion)
    {
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(new Uri(_app!.Urls.First()), "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
        });
        await using var client = await McpClient.CreateAsync(transport, new McpClientOptions { ProtocolVersion = protocolVersion });

        var tool = Assert.Single(await client.ListToolsAsync(), t => t.Name == "structured_listOrders").ProtocolTool;
        var schema = Assert.NotNull(tool.OutputSchema);
        Assert.Equal("object", schema.GetProperty("type").GetString());
        Assert.False(schema.TryGetProperty("anyOf", out _));
        Assert.Contains("array", schema.GetProperty("properties").GetProperty("result").GetProperty("type").ToString());

        var result = await client.CallToolAsync("structured_listOrders");
        Assert.Equal(2, Assert.NotNull(result.StructuredContent).GetProperty("result").GetArrayLength());
    }

    [Fact]
    public async Task ProducesResponseType_gives_an_untyped_action_an_output_schema()
    {
        var tool = await ListedTool("structured_untyped");
        Assert.NotNull(tool.OutputSchema);

        var result = await _client!.CallToolAsync("structured_untyped", new Dictionary<string, object?> { ["id"] = 4 });

        Assert.Equal(4, Assert.NotNull(result.StructuredContent).GetProperty("id").GetInt32());
    }

    [Theory]
    [InlineData("structured_optOut")]
    [InlineData("structured_shaped")]
    public async Task Opted_out_and_shaped_tools_have_no_output_schema_or_structured_content(string name)
    {
        var tool = await ListedTool(name);
        Assert.Null(tool.OutputSchema);

        var result = await _client!.CallToolAsync(name, new Dictionary<string, object?> { ["id"] = 3 });

        Assert.NotEqual(true, result.IsError);
        Assert.Null(result.StructuredContent);
        Assert.Contains("\"id\":3", TextOf(result));
    }
}
