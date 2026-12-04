using McpIt;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace McpIt.IntegrationTests;

// Real loopback calls for the generator's route and query binding. The McpIt generator runs over
// this test project (see the Analyzer reference in the .csproj), so the controllers in
// LoopbackBindingControllers.cs become MCP tools. A Kestrel app on a free loopback port hosts both
// the controllers and the MCP endpoint, and the SDK's own MCP client calls the tools, so
// tools/call goes through the SDK argument binding, the generated tool and a real HTTP request.
public sealed class LoopbackBindingTests : IAsyncLifetime
{
    private WebApplication? _app;
    private McpClient? _client;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddControllers()
            .AddApplicationPart(typeof(LoopbackBindingTests).Assembly);
        builder.Services.AddMcpServer()
            .WithHttpTransport(o => o.Stateless = true)
            .WithToolsFromAssembly(typeof(LoopbackBindingTests).Assembly);
        // (#30) A test resolver that serves only test://files/<name>; anything else is not allowed.
        builder.Services.AddMcpEndpoints(o => o.FileResolver = (uri, context, _) =>
            ValueTask.FromResult(uri.Scheme == "test" && uri.Host == "files"
                ? new McpResolvedFile(System.Text.Encoding.UTF8.GetBytes("resolved " + uri.AbsolutePath.TrimStart('/')))
                {
                    ContentType = "text/plain", FileName = uri.AbsolutePath.TrimStart('/'),
                }
                : null));

        _app = builder.Build();
        _app.MapControllers();
        _app.MapGet("/binding/shops/{shopId:int}/stock", Binding.BindingHandlers.Stock);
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

    private async Task<string> Call(string tool, Dictionary<string, object?> args)
    {
        var result = await _client!.CallToolAsync(tool, args);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        Assert.True(result.IsError != true, text);
        return text;
    }

    // ------------------------------------------------------------------ #13 route constraints

    [Fact]
    public async Task Constrained_action_route_parameter_reaches_the_endpoint()
    {
        Assert.Equal("item:5", await Call("binding_getItem", new() { ["id"] = 5 }));
    }

    [Fact]
    public async Task Constrained_controller_route_parameter_reaches_the_endpoint()
    {
        const string id = "3f25e3c4-0c1b-4d6e-9a51-7f1e2d3c3301";
        Assert.Equal("order:" + id, await Call("binding_orderLineContext", new() { ["orderId"] = id }));
    }

    [Fact]
    public async Task Catch_all_route_parameter_keeps_its_segments()
    {
        Assert.Equal("file:docs/read me.txt", await Call("binding_getFile", new() { ["path"] = "docs/read me.txt" }));
    }

    // ------------------------------------------------------------------ #15 [FromQuery] objects

    [Fact]
    public async Task From_query_object_is_sent_as_query_pairs_not_a_body()
    {
        var result = await Call("binding_dateOptions", new()
        {
            ["request"] = new Dictionary<string, object?>
            {
                ["isFrom"] = true, ["countryCode"] = "TR", ["year"] = 2027, ["month"] = 5,
                ["days"] = new[] { 1, 15 }, ["cabin"] = "business",
            },
        });

        Assert.Equal("isFrom=True;country=TR;year=2027;month=5;days=1,15;cabin=business;body=0", result);
    }

    [Fact]
    public async Task From_query_object_may_be_left_out()
    {
        Assert.Equal("isFrom=False;country=-;year=0;month=0;days=;cabin=-;body=0",
            await Call("binding_dateOptions", new()));
    }

    [Fact]
    public async Task As_parameters_argument_fills_route_and_query()
    {
        Assert.Equal("shop=7;q=milk;page=2", await Call("binding_stock", new()
        {
            ["request"] = new Dictionary<string, object?> { ["shopId"] = 7, ["q"] = "milk", ["page"] = 2 },
        }));
    }

    // ------------------------------------------------------------------ #16 optional parameters

    [Fact]
    public async Task Optional_parameters_are_not_required_and_calls_without_them_work()
    {
        var tools = await _client!.ListToolsAsync();
        var schema = Assert.Single(tools, t => t.Name == "binding_countries").ProtocolTool.InputSchema;
        var required = schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).OrderBy(x => x).ToArray();
        Assert.Equal(["onlyHotels", "salesMode"], required);

        Assert.Equal(
            "onlyHotels=True;salesMode=b2c;city=-;country=[];page=1;raw=?onlyHotels=true&salesMode=b2c",
            await Call("binding_countries", new() { ["onlyHotels"] = true, ["salesMode"] = "b2c" }));

        Assert.Equal(
            "onlyHotels=False;salesMode=b2b;city=3f25e3c4-0c1b-4d6e-9a51-7f1e2d3c3301;country=[TR];page=2;" +
            "raw=?onlyHotels=false&salesMode=b2b&departureCityId=3f25e3c4-0c1b-4d6e-9a51-7f1e2d3c3301&countryCode=TR&page=2",
            await Call("binding_countries", new()
            {
                ["onlyHotels"] = false, ["salesMode"] = "b2b", ["page"] = 2,
                ["departureCityId"] = "3f25e3c4-0c1b-4d6e-9a51-7f1e2d3c3301", ["countryCode"] = "TR",
            }));
    }

    // ------------------------------------------------------------------ #25 simple query values

    [Fact]
    public async Task Issue_repro_int_array_query_parameter_binds_every_item()
    {
        Assert.Equal("ids=1,2;tags=a b|c&d;open=True;since=2027-05-01T13:45:30.0000000+04:00;raw=" +
            "?ids=1&ids=2&tag=a%20b&tag=c%26d&open=true&since=2027-05-01T13%3A45%3A30.0000000%2B04%3A00",
            await Call("binding_ordersByIds", new()
            {
                ["ids"] = new[] { 1, 2 }, ["tags"] = new[] { "a b", "c&d" }, ["open"] = true,
                ["since"] = "2027-05-01T13:45:30+04:00",
            }));

        // Optional collections left out send nothing.
        Assert.Equal("ids=7;tags=;open=-;since=-;raw=?ids=7", await Call("binding_ordersByIds", new() { ["ids"] = new[] { 7 } }));
    }

    [Fact]
    public async Task Catch_all_route_parameter_cannot_climb_out_of_the_route()
    {
        var result = await _client!.CallToolAsync("binding_getFile", new Dictionary<string, object?> { ["path"] = "../../items/5" });

        Assert.True(result.IsError);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        Assert.Contains("route parameter 'path'", text);
    }

    // ------------------------------------------------------------------ #23 file uploads

    private static Dictionary<string, object?> FileArg(string name, string text, string? contentType = null)
    {
        var arg = new Dictionary<string, object?>
        {
            ["fileName"] = name, ["contentBase64"] = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text)),
        };
        if (contentType is not null) arg["contentType"] = contentType;
        return arg;
    }

    [Fact]
    public async Task File_argument_is_uploaded_as_multipart_form_data()
    {
        var tools = await _client!.ListToolsAsync();
        var schema = Assert.Single(tools, t => t.Name == "binding_uploadFile").ProtocolTool.InputSchema.GetRawText();
        Assert.Contains("contentBase64", schema);
        Assert.DoesNotContain("contentDisposition", schema);

        Assert.Equal(
            "folder=inbox;note=urgent;form=True;file=file:report.txt:text/plain:hello upload",
            await Call("binding_uploadFile", new()
            {
                ["folder"] = "inbox", ["note"] = "urgent", ["file"] = FileArg("report.txt", "hello upload", "text/plain"),
            }));
    }

    [Fact]
    public async Task File_collection_is_uploaded_as_repeated_parts()
    {
        Assert.Equal(
            "files:a.txt:application/octet-stream:first|files:b.csv:text/csv:x,y",
            await Call("binding_uploadFiles", new()
            {
                ["files"] = new[] { FileArg("a.txt", "first"), FileArg("b.csv", "x,y", "text/csv") },
            }));
    }

    [Fact]
    public async Task Issue_example_FromForm_model_with_a_file_reaches_the_controller()
    {
        const string orderId = "3f25e3c4-0c1b-4d6e-9a51-7f1e2d3c3301";
        Assert.Equal(
            $"order={orderId};title=Invoice;file=File:invoice.pdf:application/pdf:%PDF-1.7",
            await Call("binding_attachDocument", new()
            {
                ["request"] = new Dictionary<string, object?>
                {
                    ["orderId"] = orderId, ["title"] = "Invoice",
                    ["file"] = FileArg("invoice.pdf", "%PDF-1.7", "application/pdf"),
                },
            }));

        // Without a file the other fields still bind.
        Assert.Equal($"order={orderId};title=-;file=none", await Call("binding_attachDocument", new()
        {
            ["request"] = new Dictionary<string, object?> { ["orderId"] = orderId },
        }));
    }

    // ------------------------------------------------------------------ #30 resource URIs, nesting, collections

    [Fact]
    public async Task Resource_uri_upload_is_read_by_the_resolver_and_reaches_the_endpoint()
    {
        Assert.Equal(
            "folder=inbox;note=-;form=True;file=file:report.txt:text/plain:resolved report.txt",
            await Call("binding_uploadFile", new()
            {
                ["folder"] = "inbox",
                ["file"] = new Dictionary<string, object?> { ["fileName"] = "", ["resourceUri"] = "test://files/report.txt" },
            }));

        // A URI the resolver does not serve is refused, and the endpoint is not called.
        var result = await _client!.CallToolAsync("binding_uploadFile", new Dictionary<string, object?>
        {
            ["folder"] = "inbox",
            ["file"] = new Dictionary<string, object?> { ["fileName"] = "x", ["resourceUri"] = "http://169.254.169.254/latest" },
        });
        Assert.True(result.IsError);
        Assert.Contains("not found or is not allowed", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
    }

    [Fact]
    public async Task File_in_a_nested_object_is_bound_by_MVC()
    {
        Assert.Equal(
            "title=Dent;caption=front;file=Attachment.File:front.jpg:pixels",
            await Call("binding_fileClaim", new()
            {
                ["request"] = new Dictionary<string, object?>
                {
                    ["title"] = "Dent",
                    ["attachment"] = new Dictionary<string, object?>
                    {
                        ["caption"] = "front", ["file"] = FileArg("front.jpg", "pixels", "image/jpeg"),
                    },
                },
            }));
    }

    [Fact]
    public async Task Collections_of_objects_are_bound_by_MVC_from_indexed_names()
    {
        Assert.Equal(
            "batch=7;items=[a=Items[0].File:a.txt:first|b=none|c=Items[2].File:c.txt:resolved x];lines=[A-1x2|B-2x1]",
            await Call("binding_uploadBatch", new()
            {
                ["request"] = new Dictionary<string, object?>
                {
                    ["batch"] = 7,
                    ["items"] = new object[]
                    {
                        new Dictionary<string, object?> { ["name"] = "a", ["file"] = FileArg("a.txt", "first") },
                        new Dictionary<string, object?> { ["name"] = "b" },
                        new Dictionary<string, object?>
                        {
                            ["name"] = "c",
                            ["file"] = new Dictionary<string, object?> { ["fileName"] = "c.txt", ["resourceUri"] = "test://files/x" },
                        },
                    },
                    ["lines"] = new object[]
                    {
                        new Dictionary<string, object?> { ["sku"] = "A-1", ["qty"] = 2 },
                        new Dictionary<string, object?> { ["sku"] = "B-2", ["qty"] = 1 },
                    },
                },
            }));
    }

    [Fact]
    public async Task Invalid_base64_is_a_tool_error()
    {
        var result = await _client!.CallToolAsync("binding_uploadFile", new Dictionary<string, object?>
        {
            ["folder"] = "inbox",
            ["file"] = new Dictionary<string, object?> { ["fileName"] = "a.txt", ["contentBase64"] = "%%%not-base64" },
        });

        Assert.True(result.IsError);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        Assert.Contains("not valid base64", text);
    }
}
