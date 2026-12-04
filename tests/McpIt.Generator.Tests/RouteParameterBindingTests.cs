namespace McpIt.Generator.Tests;

/// <summary>
/// Route parameters written with constraints, optional markers, defaults or a catch-all prefix
/// must be substituted in the loopback path, whether the template is on the action or on the
/// controller (issue #13). Action templates starting with "~/" or "/" replace the controller
/// prefix (issue #14).
/// </summary>
public class RouteParameterBindingTests
{
    private const string Usings = """
        #nullable enable
        using System;
        using McpIt;
        using Microsoft.AspNetCore.Mvc;
        namespace Demo;

        """;

    private static RecordedCall CallSingle(string controllerSource, string typeName, Dictionary<string, object?> args) =>
        GeneratedToolRunner.Compile(Usings + controllerSource).Call("Demo.Generated." + typeName, args);

    // ---------------------------------------------------------------- #13: action-level tokens

    [Theory]
    [InlineData("api/items/{id:long}")]
    [InlineData("api/items/{id:int:min(1)}")]
    [InlineData("api/items/{id:long:range(1,9999)}")]
    [InlineData("api/items/{ID}")]
    public void Constrained_action_route_token_is_substituted(string template)
    {
        var call = CallSingle($$"""
            [ApiController]
            public class ItemsController : ControllerBase
            {
                /// <summary>One item.</summary>
                [HttpGet("{{template}}")]
                [McpTool]
                public IActionResult Get(long id) => Ok(id);
            }
            """, "ItemsController_Get_Tool", new() { ["id"] = 5L });

        Assert.Equal("api/items/5", call.Path);
        Assert.Null(call.Query);
        Assert.Null(call.Body);
    }

    [Fact]
    public void Guid_constrained_action_route_token_is_substituted()
    {
        var id = Guid.Parse("3f25e3c4-0c1b-4d6e-9a51-7f1e2d3c3301");
        var call = CallSingle("""
            [ApiController]
            public class OrdersController : ControllerBase
            {
                /// <summary>One order.</summary>
                [HttpGet("api/orders/{orderId:guid}")]
                [McpTool]
                public IActionResult Get(Guid orderId) => Ok(orderId);
            }
            """, "OrdersController_Get_Tool", new() { ["orderId"] = id });

        Assert.Equal("api/orders/" + id, call.Path);
        Assert.Null(call.Query);
        Assert.Null(call.Body);
    }

    [Theory]
    [InlineData("api/files/{**path}")]
    [InlineData("api/files/{*path}")]
    public void Catch_all_action_route_token_keeps_slashes(string template)
    {
        var call = CallSingle($$"""
            [ApiController]
            public class FilesController : ControllerBase
            {
                /// <summary>A file.</summary>
                [HttpGet("{{template}}")]
                [McpTool]
                public IActionResult Get(string path) => Ok(path);
            }
            """, "FilesController_Get_Tool", new() { ["path"] = "docs/a b.txt" });

        Assert.Equal("api/files/docs/a%20b.txt", call.Path);
        Assert.Null(call.Query);
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("a/../../b")]
    [InlineData("..%2Fx")]
    [InlineData("%2e%2e/x")]
    [InlineData("a\\..\\b")]
    public void Catch_all_route_value_with_dot_segments_is_refused(string value)
    {
        var runner = GeneratedToolRunner.Compile(Usings + """
            [ApiController]
            public class FilesController : ControllerBase
            {
                /// <summary>A file.</summary>
                [HttpGet("api/files/{**path}")]
                [McpTool]
                public IActionResult Get(string path) => Ok(path);
            }
            """);

        var ex = Assert.ThrowsAny<Exception>(() =>
            runner.Call("Demo.Generated.FilesController_Get_Tool", new() { ["path"] = value }));
        Assert.IsType<ModelContextProtocol.McpException>(ex.InnerException ?? ex);
        Assert.Equal("api/files/a/b/c.txt",
            runner.Call("Demo.Generated.FilesController_Get_Tool", new() { ["path"] = "a/b/c.txt" }).Path);
    }

    [Theory]
    [InlineData("a/b", "api/items/a%2Fb")]
    [InlineData("../admin", "api/items/..%2Fadmin")]
    public void Normal_route_value_stays_one_escaped_segment(string value, string expected)
    {
        var call = CallSingle("""
            [ApiController]
            public class ItemsController : ControllerBase
            {
                /// <summary>One item.</summary>
                [HttpGet("api/items/{code}")]
                [McpTool]
                public IActionResult Get(string code) => Ok(code);
            }
            """, "ItemsController_Get_Tool", new() { ["code"] = value });

        Assert.Equal(expected, call.Path);
    }

    // ------------------------------------------------------------ #13: controller-level tokens

    [Fact]
    public void Guid_constrained_controller_route_token_is_substituted_not_sent_as_body()
    {
        var id = Guid.Parse("3f25e3c4-0c1b-4d6e-9a51-7f1e2d3c3301");
        var call = CallSingle("""
            [ApiController]
            [Route("api/orders/{orderId:guid}/lines")]
            public class OrderLinesController : ControllerBase
            {
                /// <summary>The lines of one order.</summary>
                [HttpGet("context")]
                [McpTool]
                public IActionResult Context(Guid orderId) => Ok(orderId);
            }
            """, "OrderLinesController_Context_Tool", new() { ["orderId"] = id });

        Assert.Equal("GET", call.Method);
        Assert.Equal($"api/orders/{id}/lines/context", call.Path);
        Assert.Null(call.Query);
        Assert.Null(call.Body);
        Assert.Null(call.BodyType);
    }

    [Theory]
    [InlineData("{shopId:int:min(1)}", 7, "api/shops/7/stock")]
    [InlineData("{shopId}", 7, "api/shops/7/stock")]
    [InlineData("{shopId=3}", 7, "api/shops/7/stock")]
    [InlineData("{shopId:long}", 7, "api/shops/7/stock")]
    public void Constrained_controller_route_token_is_substituted(string token, int value, string expected)
    {
        var call = CallSingle($$"""
            [ApiController]
            [Route("api/shops/{{token}}")]
            public class StockController : ControllerBase
            {
                /// <summary>Stock of one shop.</summary>
                [HttpGet("stock")]
                [McpTool]
                public IActionResult Stock(int shopId) => Ok(shopId);
            }
            """, "StockController_Stock_Tool", new() { ["shopId"] = value });

        Assert.Equal(expected, call.Path);
        Assert.Null(call.Query);
        Assert.Null(call.Body);
    }

    [Fact]
    public void Constrained_route_params_are_marked_route_in_generated_source()
    {
        var result = GeneratorTestHarness.Run(Usings + """
            [ApiController]
            [Route("api/orders/{orderId:guid}/lines")]
            public class OrderLinesController : ControllerBase
            {
                /// <summary>One line.</summary>
                [HttpGet("{lineNo:int:min(1)}")]
                [McpTool]
                public IActionResult Line(Guid orderId, int lineNo) => Ok();
            }
            """);

        Assert.Contains("param orderId -> ParameterSource.Route", result.AllGeneratedSource);
        Assert.Contains("param lineNo -> ParameterSource.Route", result.AllGeneratedSource);
        Assert.DoesNotContain("%7B", result.AllGeneratedSource);
    }

    [Fact]
    public void Manifest_route_keeps_the_declared_template_for_constrained_tokens()
    {
        var result = ManifestGeneratorTests.RunManifest(Usings + """
            [ApiController]
            [Route("api/orders/{orderId:guid}/lines")]
            public class OrderLinesController : ControllerBase
            {
                /// <summary>One line.</summary>
                [HttpGet("{lineNo:int:min(1)}/{**rest}")]
                [McpTool]
                public IActionResult Line(Guid orderId, int lineNo, string rest) => Ok();
            }
            """);

        Assert.Contains("api/orders/{orderId:guid}/lines/{lineNo:int:min(1)}/{**rest}", result.AllGeneratedSource);
    }
}
