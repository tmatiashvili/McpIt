namespace McpIt.Generator.Tests;

public class ActionBindingTests
{
    private static string Controller(string actions) => $$"""
        #nullable enable
        using Microsoft.AspNetCore.Mvc;
        using McpIt;
        namespace Demo;
        [ApiController, Route("orders")]
        public class OrdersController : ControllerBase
        {
            {{actions}}
        }
        """;

    private const string Tool = "Demo.Generated.OrdersController_Get_Tool";

    [Fact]
    public void Overloads_have_distinct_types_and_preserve_unrelated_tools()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            [HttpGet("by-code/{code}"), McpTool(Name = "getByCode")]
            public IActionResult Get(string code) => Ok();
            [HttpGet("{id:int}"), McpTool(Name = "getById")]
            public IActionResult Get(int id) => Ok();
            [HttpGet("recent"), McpTool]
            public IActionResult Recent() => Ok();
            """));

        Assert.Equal("orders/42", runner.Call(Tool + "_1", new() { ["id"] = 42 }).Path);
        Assert.Equal("orders/by-code/abc", runner.Call(Tool + "_2", new() { ["code"] = "abc" }).Path);
        Assert.Equal("orders/recent", runner.Call("Demo.Generated.OrdersController_Recent_Tool").Path);
        foreach (var name in new[] { "getByCode", "getById", "recent" })
            Assert.Contains($"McpToolDescriptor(\"{name}\")", runner.Result.AllGeneratedSource);
    }

    [Theory]
    [InlineData("{id:int}", "orders/42", "orders/{id:int}")]
    [InlineData("~/archive/{id:int}", "archive/42", "archive/{id:int}")]
    public void Action_route_and_alias_agree_across_tool_catalog_and_manifest(string template, string path, string route)
    {
        var source = Controller($$"""
            [Route("{{template}}"), HttpGet, McpTool]
            public IActionResult Get([FromRoute(Name = "id")] int orderId) => Ok();
            """);
        var runner = GeneratedToolRunner.Compile(source);
        var call = runner.Call(Tool, new() { ["orderId"] = 42 });
        Assert.Equal(path, call.Path);
        Assert.Null(call.Query);
        Assert.Equal(["orderId"], runner.Required(Tool));
        Assert.Contains($"Route = \"{route}\"", runner.Result.AllGeneratedSource);
        Assert.Contains(route, ManifestGeneratorTests.RunManifest(source).AllGeneratedSource);
    }

    [Fact]
    public void Multiple_templates_report_the_selected_route()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            [HttpGet, Route("a"), Route("b"), McpTool]
            public IActionResult Get() => Ok();
            """));
        var diagnostic = Assert.Single(runner.Result.Diagnostics, d => d.Id == "MCPGEN010");
        Assert.Contains("orders/a", diagnostic.GetMessage());
        Assert.Equal("orders/a", runner.Call(Tool).Path);
    }

    [Fact]
    public void Optional_route_alias_on_a_minimal_api_preserves_the_argument_name()
    {
        var runner = GeneratedToolRunner.Compile("""
            using McpIt;
            using Microsoft.AspNetCore.Mvc;
            namespace Demo;
            public static class Handlers
            {
                [McpTool]
                public static string Get([FromRoute(Name = "id")] int? orderId) => "ok";
            }
            public class AppHost
            {
                public void Register() => this.MapGet("/orders/{id:int?}", Handlers.Get);
                public void MapGet<T>(string pattern, T handler) { }
            }
            """);
        const string tool = "Demo.Generated.MinApi_Handlers_Get_Tool";
        Assert.Empty(runner.Required(tool));
        Assert.Equal("/orders/", runner.Call(tool).Path);
        var call = runner.Call(tool, new() { ["orderId"] = 42 });
        Assert.Equal("/orders/42", call.Path);
        Assert.Null(call.Query);
    }
}
