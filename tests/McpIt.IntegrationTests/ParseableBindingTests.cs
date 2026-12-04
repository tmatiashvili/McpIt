using System.Text.Json;
using McpIt.IntegrationTests.ParseableBinding;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace McpIt.IntegrationTests;

// (#33) Types ASP.NET Core binds from one string through their own parser (static TryParse,
// IParsable<T>, a TypeConverter) are string tool arguments, sent verbatim to the route or query,
// through the SDK client, the generated tool and a real loopback request on Kestrel. The
// endpoints are in ParseableBindingEndpoints.cs. Also: [ModelBinder] interfaces, an explicit
// [FromBody] next to a plain-controller collection of objects, and a minimal-API service class.
public sealed class ParseableBindingTests : IAsyncLifetime
{
    private WebApplication? _app;
    private McpClient? _client;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddControllers().AddApplicationPart(typeof(ParseableBindingTests).Assembly);
        builder.Services.AddMcpServer()
            .WithHttpTransport(o => o.Stateless = true)
            .WithToolsFromAssembly(typeof(ParseableBindingTests).Assembly);
        builder.Services.AddMcpEndpoints();
        builder.Services.AddSingleton<PbClock>();

        _app = builder.Build();
        _app.MapControllers();
        PbHandlers.Map(_app);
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

    private async Task<JsonElement> Property(string tool, string name)
    {
        var tools = await _client!.ListToolsAsync();
        var schema = Assert.Single(tools, t => t.Name == tool).ProtocolTool.InputSchema;
        return schema.GetProperty("properties").GetProperty(name);
    }

    private static string Type(JsonElement property) =>
        property.GetProperty("type") is { ValueKind: JsonValueKind.Array } types
            ? string.Join(",", types.EnumerateArray().Select(t => t.GetString()))
            : property.GetProperty("type").GetString()!;

    [Theory]
    [InlineData("pb_api_recId")]
    [InlineData("pb_api_route")]
    [InlineData("pb_api_explId")]
    [InlineData("pb_api_inherited")]
    [InlineData("pb_plain_recId")]
    [InlineData("pb_plain_route")]
    [InlineData("pb_group_recId")]
    [InlineData("pb_group_explId")]
    [InlineData("pb_lambda_route")]
    [InlineData("pb_lambda_inherited")]
    public async Task A_parseable_value_is_a_string_argument_sent_verbatim(string tool)
    {
        Assert.Equal("string", Type(await Property(tool, "id")));
        Assert.Equal("id5", await Call(tool, new() { ["id"] = "5" }));
    }

    [Theory]
    [InlineData("pb_api_recIds")]
    [InlineData("pb_plain_recIds")]
    [InlineData("pb_group_recIds")]
    public async Task A_collection_of_parseable_values_is_a_string_array(string tool)
    {
        var ids = await Property(tool, "ids");
        Assert.Equal("array", Type(ids));
        Assert.Equal("string", Type(ids.GetProperty("items")));
        Assert.Equal("1,2", await Call(tool, new() { ["ids"] = new[] { "1", "2" } }));
    }

    [Fact]
    public async Task An_optional_parseable_value_left_out_is_not_sent()
    {
        Assert.Equal("string,null", Type(await Property("pb_api_explIdOptional", "id")));
        Assert.Equal("none", await Call("pb_api_explIdOptional", new()));
        Assert.Equal("id8", await Call("pb_api_explIdOptional", new() { ["id"] = "8" }));
    }

    [Fact]
    public async Task A_derived_type_whose_try_parse_returns_the_base_is_sent_as_a_query_value()
    {
        // ASP.NET Core treats it as a one-string value (no JSON body), and its TryParse yields a
        // base instance it cannot assign, so the action gets null: McpIt sends what it reads.
        Assert.Equal("string", Type(await Property("pb_plain_derived", "value")));
        Assert.Equal("null|q=?value=hi", await Call("pb_plain_derived", new() { ["value"] = "hi" }));
    }

    [Fact]
    public async Task Query_object_members_parsed_from_strings_are_strings_in_a_mirror()
    {
        var filter = await Property("pb_api_filter", "filter");
        Assert.Contains("object", Type(filter));
        Assert.Equal("5|q|6|7|q=?Id=5&Q=q&Ex=6", await Call("pb_api_filter", new()
        {
            ["filter"] = new Dictionary<string, object?> { ["id"] = "5", ["q"] = "q", ["ex"] = "6" },
        }));
    }

    [Fact]
    public async Task As_parameters_members_parsed_from_strings_are_strings()
    {
        Assert.Equal("5|q", await Call("pb_group_args", new()
        {
            ["args"] = new Dictionary<string, object?> { ["id"] = "5", ["q"] = "q" },
        }));
    }

    [Theory]
    [InlineData("pb_api_paging", "p4")]
    [InlineData("pb_plain_paging", "p4|q=?p=4")]
    public async Task An_interface_with_a_model_binder_is_a_string_argument(string tool, string expected)
    {
        Assert.Equal("string", Type(await Property(tool, "paging")));
        Assert.Equal(expected, await Call(tool, new() { ["paging"] = "4" }));
    }

    [Fact]
    public async Task Explicit_from_body_is_the_body_next_to_a_plain_controller_collection_of_objects()
    {
        Assert.Equal("d|0", await Call("pb_plain_listAndBody", new()
        {
            ["items"] = new[] { new Dictionary<string, object?> { ["name"] = "i" } },
            ["dto"] = new Dictionary<string, object?> { ["name"] = "d" },
        }));
    }

    [Theory]
    [InlineData("pb_group_service", "x", "x=1|tick|len=none")]
    public async Task A_minimal_api_service_class_is_not_a_tool_argument_and_no_body_is_sent(string tool, string arg, string expected)
    {
        var tools = await _client!.ListToolsAsync();
        var schema = Assert.Single(tools, t => t.Name == tool).ProtocolTool.InputSchema;
        Assert.Equal([arg], schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(expected, await Call(tool, new() { [arg] = 1 }));
    }

    [Fact]
    public async Task Form_model_members_parsed_from_strings_are_string_fields()
    {
        var m = await Property("pb_plain_form", "m");
        Assert.Equal("string,null", Type(m.GetProperty("properties").GetProperty("id")));
        Assert.Equal("3|n|4|5,6|7:r|9", await Call("pb_plain_form", new()
        {
            ["m"] = new Dictionary<string, object?>
            {
                ["id"] = "3",
                ["note"] = "n",
                ["inner"] = new Dictionary<string, object?> { ["ref"] = "4" },
                ["ids"] = new[] { "5", "6" },
                ["rows"] = new[] { new Dictionary<string, object?> { ["rid"] = "7", ["n"] = "r" } },
            },
            ["other"] = "9",
        }));
    }

    [Fact]
    public async Task A_minimal_api_bind_async_type_is_not_a_tool_argument()
    {
        var tools = await _client!.ListToolsAsync();
        var schema = Assert.Single(tools, t => t.Name == "pb_lambda_selfBound").ProtocolTool.InputSchema;
        Assert.Equal(["x"], schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToArray());
        // BindAsync wins over TryParse: the handler gets what BindAsync builds.
        Assert.Equal("x=1|v1000", await Call("pb_lambda_selfBound", new() { ["x"] = 1 }));
        // With [FromQuery] ASP.NET Core uses TryParse, and the value is a string argument.
        Assert.Equal("string", Type(await Property("pb_lambda_selfBoundQuery", "t")));
        Assert.Equal("v4", await Call("pb_lambda_selfBoundQuery", new() { ["t"] = "4" }));
    }

    [Fact]
    public async Task A_minimal_api_post_sends_a_parseable_value_in_the_query()
    {
        Assert.StartsWith("id5|tick|", await Call("pb_group_post_recId", new() { ["id"] = "5" }));
    }
}
