using McpIt.IntegrationTests.CollectionBinding;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace McpIt.IntegrationTests;

// (#32) Unattributed collection and object parameters reach the endpoint for every kind of
// endpoint, through the SDK client, the generated tool and a real loopback request on Kestrel.
// The endpoints are in CollectionBindingEndpoints.cs. Where ASP.NET Core binds each case:
//
//   kind                      | GET                              | POST
//   [ApiController]           | body (all collections, objects)  | body
//   controller, no [ApiCtrl]  | query (collections, object props)| query
//   minimal API (group/lambda)| query (arrays); List/object fail | body (arrays, List, objects)
//                             | at startup                       |
//   minimal API IEnumerable<T>: from DI on every method (not covered here).
public sealed class CollectionBindingTests : IAsyncLifetime
{
    private const string G1 = "3f25e3c4-0c1b-4d6e-9a51-7f1e2d3c3301";
    private const string G2 = "00000000-0000-0000-0000-000000000002";

    private WebApplication? _app;
    private McpClient? _client;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddControllers().AddApplicationPart(typeof(CollectionBindingTests).Assembly);
        builder.Services.AddMcpServer()
            .WithHttpTransport(o => o.Stateless = true)
            .WithToolsFromAssembly(typeof(CollectionBindingTests).Assembly);
        builder.Services.AddMcpEndpoints();

        _app = builder.Build();
        _app.MapControllers();
        CbHandlers.Map(_app);
        _app.MapMcp("/mcp");
        await _app.StartAsync();

        _client = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(new Uri(_app.Urls.First()), "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
        }));
    }

    public async Task DisposeAsync()
    {
        if (_client is not null) await _client.DisposeAsync();
        if (_app is not null) await _app.DisposeAsync();
    }

    private async Task<string> Call(string tool, Dictionary<string, object?> args)
    {
        var result = await _client!.CallToolAsync(tool, args);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        Assert.True(result.IsError != true, $"{tool}: {text}");
        return text;
    }

    private static (object Value, string Echo) Sample(string type) => type switch
    {
        "strArr" => (new[] { "a", "b" }, "a,b"),
        "guidArr" => (new[] { G1, G2 }, $"{G1},{G2}"),
        _ => (new[] { 1, 2 }, "1,2"),
    };

    public static TheoryData<string> Tools()
    {
        var data = new TheoryData<string>();
        string[] types = ["intArr", "list", "enumerable", "strArr", "guidArr", "nullableArr"];
        foreach (var kind in new[] { "api", "plain" })
        foreach (var verb in new[] { "get", "post" })
        foreach (var type in types)
            data.Add($"cb_{kind}_{verb}_{type}");
        foreach (var kind in new[] { "group", "lambda" })
        {
            foreach (var type in new[] { "intArr", "strArr", "guidArr", "nullableArr" })
                data.Add($"cb_{kind}_get_{type}");
            foreach (var type in new[] { "intArr", "list", "strArr", "guidArr", "nullableArr" })
                data.Add($"cb_{kind}_post_{type}");
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Tools))]
    public async Task Unattributed_collection_reaches_the_endpoint(string tool)
    {
        var (value, echo) = Sample(tool.Substring(tool.LastIndexOf('_') + 1));
        Assert.Equal(echo, await Call(tool, new() { ["ids"] = value }));
    }

    [Theory]
    [InlineData("cb_api_get_nullableArr")]
    [InlineData("cb_api_post_nullableArr")]
    [InlineData("cb_plain_get_nullableArr")]
    [InlineData("cb_plain_post_nullableArr")]
    [InlineData("cb_group_get_nullableArr")]
    [InlineData("cb_group_post_nullableArr")]
    [InlineData("cb_lambda_get_nullableArr")]
    [InlineData("cb_lambda_post_nullableArr")]
    public async Task Nullable_collection_may_be_left_out(string tool)
    {
        var tools = await _client!.ListToolsAsync();
        var schema = Assert.Single(tools, t => t.Name == tool).ProtocolTool.InputSchema;
        Assert.False(schema.TryGetProperty("required", out var required) &&
            required.EnumerateArray().Any(e => e.GetString() == "ids"));

        // MVC and minimal APIs give a nullable collection null or an empty one when nothing is sent.
        Assert.Contains(await Call(tool, new()), new[] { "null", "" });
    }

    [Theory]
    [InlineData("cb_api_get_object")]
    [InlineData("cb_api_post_object")]
    [InlineData("cb_plain_get_object")]
    [InlineData("cb_plain_post_object")]
    [InlineData("cb_group_post_object")]
    [InlineData("cb_lambda_post_object")]
    public async Task Unattributed_object_reaches_the_endpoint(string tool)
    {
        Assert.Equal("x:3", await Call(tool, new()
        {
            ["filter"] = new Dictionary<string, object?> { ["name"] = "x", ["page"] = 3 },
        }));
    }
}
