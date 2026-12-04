using Microsoft.CodeAnalysis;

namespace McpIt.Generator.Tests;

public class DiagnosticsTests
{
    private static string Wrap(string method) => $$"""
        using McpIt;
        using Microsoft.AspNetCore.Mvc;
        namespace Demo;
        [Route("orders")]
        public class OrdersController : ControllerBase { {{method}} }
        """;

    [Fact]
    public void Warns_when_marked_action_has_no_description()
    {
        var src = Wrap("""
            [HttpGet("{id}")]
            [McpTool]
            public string Get(int id) => "ok";
            """);
        var result = GeneratorTestHarness.Run(src);
        Assert.Contains(result.Diagnostics, d => d.Id == "MCPGEN001");
    }

    [Fact]
    public void No_warning_when_description_present()
    {
        var src = Wrap("""
            /// <summary>Gets an order.</summary>
            [HttpGet("{id}")]
            [McpTool]
            public string Get(int id) => "ok";
            """);
        var result = GeneratorTestHarness.Run(src);
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "MCPGEN001");
    }

    // ------------------------------------------------------------------ MCPGEN008 (#32)

    private static string ApiController(string method) => $$"""
        using System.Collections.Generic;
        using McpIt;
        using Microsoft.AspNetCore.Mvc;
        namespace Demo;
        public class Filter { public string? Name { get; set; } }
        [ApiController]
        [Route("orders")]
        public class OrdersController : ControllerBase { {{method}} }
        """;

    [Theory]
    [InlineData("[HttpGet] [McpTool] public string Find(int[] ids) => \"ok\";", "ids", "GET")]
    [InlineData("[HttpGet] [McpTool] public string Find(Filter filter) => \"ok\";", "filter", "GET")]
    [InlineData("[HttpDelete] [McpTool(AllowDestructive = true)] public string Remove(List<int> ids) => \"ok\";", "ids", "DELETE")]
    public void Inferred_body_on_get_or_delete_reports_MCPGEN008_as_info(string action, string parameter, string verb)
    {
        var result = GeneratorTestHarness.Run(ApiController("/// <summary>Finds orders by id.</summary>\n" + action));
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Id == "MCPGEN008");
        Assert.Equal(DiagnosticSeverity.Info, diagnostic.Severity);
        Assert.Contains($"'{parameter}'", diagnostic.GetMessage());
        Assert.Contains(verb, diagnostic.GetMessage());
        Assert.Contains("[FromQuery]", diagnostic.GetMessage());
    }

    [Theory]
    [InlineData("[HttpPost] [McpTool(AllowDestructive = true)] public string Find(int[] ids) => \"ok\";")]
    [InlineData("[HttpGet] [McpTool] public string Find([FromQuery] int[] ids) => \"ok\";")]
    [InlineData("[HttpGet] [McpTool] public string Find([FromBody] int[] ids) => \"ok\";")]
    [InlineData("[HttpGet] [McpTool] public string Find(int id, string? q) => \"ok\";")]
    public void No_MCPGEN008_for_a_post_body_an_explicit_attribute_or_simple_values(string action)
    {
        var result = GeneratorTestHarness.Run(ApiController("/// <summary>Finds orders by id.</summary>\n" + action));
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "MCPGEN008");
    }

    [Fact]
    public void No_MCPGEN008_for_a_controller_without_ApiController()
    {
        var result = GeneratorTestHarness.Run(Wrap("""
            /// <summary>Finds orders by id.</summary>
            [HttpGet] [McpTool] public string Find(System.Collections.Generic.List<int> ids) => "ok";
            """));
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "MCPGEN008");
    }

    [Fact]
    public void Minimal_api_get_with_a_list_reports_MCPGEN008()
    {
        var result = GeneratorTestHarness.Run("""
            using McpIt;
            using Microsoft.AspNetCore.Builder;
            namespace Demo
            {
                public static class Handlers
                {
                    /// <summary>Finds orders by id.</summary>
                    [McpTool]
                    public static string Find(System.Collections.Generic.List<int> ids) => "ok";
                    /// <summary>Finds orders by id.</summary>
                    [McpTool]
                    public static string FindArray(int[] ids) => "ok";
                }
                public class AppHost : IEndpointRouteBuilder
                {
                    public void Register(IEndpointRouteBuilder app)
                    {
                        app.MapGet("/orders", Handlers.Find);
                        app.MapGet("/orders/array", Handlers.FindArray);
                    }
                }
            }
            """ + MinimalApiGeneratorTests.Stub);
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Id == "MCPGEN008");
        Assert.Contains("'find'", diagnostic.GetMessage());
    }
}
