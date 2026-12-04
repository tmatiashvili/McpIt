using System.Text.Json;
using McpIt.Generated;
using McpIt.IntegrationTests.SafetyHints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace McpIt.IntegrationTests;

// (#36) [McpTool] ReadOnly / Destructive / Idempotent / OpenWorld override the verb-based safety
// hints. Checked through a real Kestrel host and the SDK client (tools/list annotations,
// search_tools, tools/call), and through the generated catalog, llms.txt and the server card.
// The endpoints are in SafetyHintOverrideEndpoints.cs.
public sealed class SafetyHintOverrideTests : IAsyncLifetime
{
    private WebApplication? _app;
    private McpClient? _client;
    private HttpClient? _http;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddControllers().AddApplicationPart(typeof(SafetyHintOverrideTests).Assembly);
        builder.Services.AddMcpServer()
            .WithHttpTransport(o => o.Stateless = true)
            .WithToolsFromAssembly(typeof(SafetyHintOverrideTests).Assembly)
            .WithToolSearch(McpItToolCatalog.Tools);
        builder.Services.AddMcpEndpoints();

        _app = builder.Build();
        _app.MapControllers();
        HintHandlers.Map(_app);
        _app.MapMcp("/mcp");
        _app.MapMcpDiscovery(McpItToolCatalog.Tools, o =>
        {
            o.ServerName = "com.example/hints";
            o.IncludeToolsInServerCardMeta = true;
        });
        await _app.StartAsync();

        var baseUri = new Uri(_app.Urls.First());
        _http = new HttpClient { BaseAddress = baseUri };
        _client = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(baseUri, "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
        }));
    }

    public async Task DisposeAsync()
    {
        if (_client is not null) await _client.DisposeAsync();
        _http?.Dispose();
        if (_app is not null) await _app.DisposeAsync();
    }

    private async Task<ToolAnnotations> Annotations(string tool)
    {
        var tools = await _client!.ListToolsAsync();
        var annotations = Assert.Single(tools, t => t.Name == tool).ProtocolTool.Annotations;
        Assert.NotNull(annotations);
        return annotations!;
    }

    private static string TextOf(CallToolResult result) =>
        Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    [Theory]
    // (readOnly, destructive, idempotent, openWorld)
    [InlineData("hint_post_readOnly", true, false, true, false)]
    [InlineData("hint_post_readOnly_notIdempotent", true, false, false, false)]
    [InlineData("hint_post_notDestructive", false, false, false, false)]
    [InlineData("hint_post_openWorld", false, true, false, true)]
    [InlineData("hint_post_plain", false, true, false, false)]
    [InlineData("hint_cls_preview", true, false, true, false)]
    [InlineData("hint_cls_confirm", false, true, false, false)]
    [InlineData("hint_group_readOnly", true, false, true, false)]
    [InlineData("hint_lambda_readOnly", true, false, true, false)]
    public async Task Tools_list_annotations_follow_the_overrides(
        string tool, bool readOnly, bool destructive, bool idempotent, bool openWorld)
    {
        var a = await Annotations(tool);
        Assert.Equal(readOnly, a.ReadOnlyHint);
        Assert.Equal(destructive, a.DestructiveHint);
        Assert.Equal(idempotent, a.IdempotentHint);
        Assert.Equal(openWorld, a.OpenWorldHint ?? false);
    }

    [Fact]
    public async Task Destructive_true_on_a_get_forces_read_only_false()
    {
        var a = await Annotations("hint_get_destructive");
        Assert.False(a.ReadOnlyHint);
        Assert.True(a.DestructiveHint);
    }

    [Theory]
    [InlineData("hint_post_readOnly", true, false)]
    [InlineData("hint_post_notDestructive", false, false)]
    [InlineData("hint_post_plain", false, true)]
    [InlineData("hint_cls_preview", true, false)]
    [InlineData("hint_cls_confirm", false, true)]
    [InlineData("hint_group_readOnly", true, false)]
    [InlineData("hint_lambda_readOnly", true, false)]
    [InlineData("hint_get_destructive", false, true)]
    public void The_generated_catalog_carries_the_final_flags(string tool, bool readOnly, bool destructive)
    {
        var d = Assert.Single(McpItToolCatalog.Tools, t => t.Name == tool);
        Assert.Equal(readOnly, d.ReadOnly);
        Assert.Equal(destructive, d.Destructive);
    }

    [Fact]
    public async Task Calling_a_read_only_post_tool_still_sends_the_body()
    {
        var result = await _client!.CallToolAsync("hint_post_readOnly", new Dictionary<string, object?>
        {
            ["query"] = new Dictionary<string, object?> { ["text"] = "zan", ["ids"] = new[] { 1, 2 } },
        });
        Assert.True(result.IsError != true, TextOf(result));
        Assert.Equal("found:zan|1,2", TextOf(result));

        var lambda = await _client!.CallToolAsync("hint_lambda_readOnly", new Dictionary<string, object?>
        {
            ["query"] = new Dictionary<string, object?> { ["ids"] = new[] { 7 } },
        });
        Assert.True(lambda.IsError != true, TextOf(lambda));
        Assert.Equal("lookup:7", TextOf(lambda));
    }

    [Fact]
    public async Task Search_tools_reports_the_overridden_post_as_read_only()
    {
        var result = await _client!.CallToolAsync("search_tools", new Dictionary<string, object?>
        {
            ["query"] = "search zanzibar fares",
        });
        Assert.True(result.IsError != true, TextOf(result));
        using var doc = JsonDocument.Parse(TextOf(result));
        var hit = Assert.Single(doc.RootElement.GetProperty("results").EnumerateArray(),
            r => r.GetProperty("name").GetString() == "hint_post_readOnly");
        Assert.True(hit.GetProperty("readOnly").GetBoolean());
        Assert.False(hit.GetProperty("destructive").GetBoolean());
    }

    [Fact]
    public async Task Llms_txt_marks_the_overridden_post_read_only_and_the_plain_post_destructive()
    {
        var text = await _http!.GetStringAsync("/llms.txt");
        var lines = text.Split('\n');
        Assert.EndsWith("[read-only]", Assert.Single(lines, l => l.StartsWith("- [hint_post_readOnly]", StringComparison.Ordinal)));
        Assert.EndsWith("[read-only]", Assert.Single(lines, l => l.StartsWith("- [hint_lambda_readOnly]", StringComparison.Ordinal)));
        Assert.EndsWith("[destructive]", Assert.Single(lines, l => l.StartsWith("- [hint_post_plain]", StringComparison.Ordinal)));
        var draft = Assert.Single(lines, l => l.StartsWith("- [hint_post_notDestructive]", StringComparison.Ordinal));
        Assert.DoesNotContain("[destructive]", draft);
        Assert.DoesNotContain("[read-only]", draft);
    }

    [Fact]
    public async Task Server_card_annotations_come_from_the_final_values()
    {
        using var doc = JsonDocument.Parse(await _http!.GetStringAsync("/mcp/server-card"));
        var tools = doc.RootElement.GetProperty("_meta").GetProperty("io.github.norequest.mcpit/tools").EnumerateArray().ToList();

        JsonElement Hints(string name) =>
            Assert.Single(tools, t => t.GetProperty("name").GetString() == name).GetProperty("annotations");

        Assert.True(Hints("hint_post_readOnly").GetProperty("readOnlyHint").GetBoolean());
        Assert.False(Hints("hint_post_readOnly").GetProperty("destructiveHint").GetBoolean());
        Assert.False(Hints("hint_post_notDestructive").GetProperty("destructiveHint").GetBoolean());
        Assert.True(Hints("hint_post_plain").GetProperty("destructiveHint").GetBoolean());
        Assert.True(Hints("hint_cls_preview").GetProperty("readOnlyHint").GetBoolean());
        Assert.False(Hints("hint_cls_confirm").GetProperty("readOnlyHint").GetBoolean());
    }
}
