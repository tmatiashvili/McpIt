namespace McpIt.Generator.Tests;

/// <summary>
/// An action template starting with "~/" or "/" replaces the controller prefix, as in MVC, in the
/// loopback path, the manifest route and the catalog (issue #14).
/// </summary>
public class RootedActionRouteTests
{
    private const string Usings = """
        #nullable enable
        using System;
        using McpIt;
        using Microsoft.AspNetCore.Mvc;
        namespace Demo;

        """;

    [Theory]
    [InlineData("~/api/extras/availability")]
    [InlineData("/api/extras/availability")]
    public void Rooted_action_route_replaces_the_controller_prefix(string template)
    {
        var runner = GeneratedToolRunner.Compile(Usings + $$"""
            [ApiController]
            [Route("api/orders/{orderId:guid}/extras")]
            public class ExtrasController : ControllerBase
            {
                /// <summary>Whether extras are switched on for the site.</summary>
                [HttpGet("{{template}}")]
                [McpTool]
                public IActionResult Availability() => Ok(new { enabled = true });
            }
            """);

        var call = runner.Call("Demo.Generated.ExtrasController_Availability_Tool");
        Assert.Equal("api/extras/availability", call.Path);
        Assert.Contains("// route: api/extras/availability", runner.Result.AllGeneratedSource);
        // The catalog is built from the same model.
        Assert.Contains("Route = \"api/extras/availability\"", runner.Result.AllGeneratedSource);
    }

    [Fact]
    public void Rooted_action_route_replaces_the_controller_prefix_in_the_manifest()
    {
        var result = ManifestGeneratorTests.RunManifest(Usings + """
            [ApiController]
            [Route("api/orders/{orderId:guid}/extras")]
            public class ExtrasController : ControllerBase
            {
                /// <summary>Whether extras are switched on for the site.</summary>
                [HttpGet("~/api/extras/availability")]
                [McpTool]
                public IActionResult Availability() => Ok();
            }
            """);

        Assert.Contains("api/extras/availability", result.AllGeneratedSource);
        Assert.DoesNotContain("extras/~", result.AllGeneratedSource);
        Assert.DoesNotContain("api/orders", result.AllGeneratedSource);
    }

    [Fact]
    public void Rooted_action_route_with_tokens_still_expands_them()
    {
        var call = GeneratedToolRunner.Compile(Usings + """
            [ApiController]
            [Route("api/orders")]
            public class ExtrasController : ControllerBase
            {
                /// <summary>One extra.</summary>
                [HttpGet("~/api/[controller]/{id:int}")]
                [McpTool]
                public IActionResult Get(int id) => Ok(id);
            }
            """).Call("Demo.Generated.ExtrasController_Get_Tool", new Dictionary<string, object?> { ["id"] = 4 });

        Assert.Equal("api/Extras/4", call.Path);
    }

    [Fact]
    public void Relative_action_route_still_joins_the_controller_prefix()
    {
        var call = GeneratedToolRunner.Compile(Usings + """
            [ApiController]
            [Route("~/api/orders/")]
            public class OrdersController : ControllerBase
            {
                /// <summary>Order count.</summary>
                [HttpGet("count")]
                [McpTool]
                public IActionResult Count() => Ok(0);
            }
            """).Call("Demo.Generated.OrdersController_Count_Tool");

        Assert.Equal("api/orders/count", call.Path);
    }
}
