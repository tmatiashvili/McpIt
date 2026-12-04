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

    // ------------------------------------------------------------------ MCPGEN007 / MCPGEN008 (#33)

    [Theory]
    [InlineData("[ApiController]")]
    [InlineData("")]
    public void No_MCPGEN007_for_a_form_collection_reader(string attribute)
    {
        var result = GeneratorTestHarness.Run(ParseableParameterTests.Controller(attribute, """
            /// <summary>Imports orders from a form.</summary>
            [HttpPost("a")] [McpTool(AllowDestructive = true)] public string P(Microsoft.AspNetCore.Http.IFormCollection form) => "";
            """));
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "MCPGEN007");
    }

    [Fact]
    public void MCPGEN007_still_fires_for_a_controller_post_without_a_body()
    {
        var result = GeneratorTestHarness.Run(ParseableParameterTests.Controller("[ApiController]", """
            /// <summary>Imports orders.</summary>
            [HttpPost("a")] [McpTool(AllowDestructive = true)] public string P(RecId id) => "";
            """));
        Assert.Contains(result.Diagnostics, d => d.Id == "MCPGEN007");
    }

    [Theory]
    [InlineData("Microsoft.AspNetCore.Http.HttpRequest request", true)]
    [InlineData("Microsoft.AspNetCore.Http.HttpContext context", true)]
    [InlineData("System.IO.Stream body", true)]
    [InlineData("int x", false)]
    [InlineData("RecId id", false)]
    public void Minimal_api_MCPGEN007_only_when_the_handler_can_read_the_body(string parameter, bool expected)
    {
        var result = GeneratorTestHarness.Run(ParseableParameterTests.Minimal(
            $$"""
            /// <summary>Imports orders.</summary>
            [McpTool(AllowDestructive = true)] public static string Import({{parameter}}) => "";
            """,
            """app.MapPost("/orders", Handlers.Import);"""));
        Assert.Equal(expected, result.Diagnostics.Any(d => d.Id == "MCPGEN007"));
    }

    [Theory]
    [InlineData("Get", "Dto dto")]
    [InlineData("Get", "ImmutableDto dto")]
    public void Minimal_api_get_model_class_keeps_MCPGEN008_with_the_service_hint(string verb, string parameter)
    {
        var result = GeneratorTestHarness.Run(ParseableParameterTests.Minimal(
            $$"""
            /// <summary>Finds orders.</summary>
            [McpTool] public static string Find({{parameter}}) => "";
            """,
            $$"""app.Map{{verb}}("/orders", Handlers.Find);"""));
        var message = Assert.Single(result.Diagnostics, d => d.Id == "MCPGEN008").GetMessage();
        Assert.Contains("registered service", message);
        Assert.Contains("[FromServices]", message);
    }
    // ------------------------------------------------------------------ MCPGEN009 (#36)

    private static string WithClassAttr(string classAttr, string method) => $$"""
        using McpIt;
        using Microsoft.AspNetCore.Mvc;
        namespace Demo;
        [Route("orders")]
        {{classAttr}}
        public class OrdersController : ControllerBase { {{method}} }
        """;

    [Theory]
    [InlineData("ReadOnly = true, AllowDestructive = true", "AllowDestructive")]
    [InlineData("ReadOnly = true, Destructive = true", "Destructive = true")]
    public void MCPGEN009_when_action_attribute_combines_ReadOnly_with_destructive(string args, string mentioned)
    {
        var result = GeneratorTestHarness.Run(Wrap($$"""
            /// <summary>Searches orders with a large filter body.</summary>
            [HttpPost("search")]
            [McpTool({{args}})]
            public string Search(int id) => "ok";
            """));

        var d = Assert.Single(result.Diagnostics, x => x.Id == "MCPGEN009");
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("'search'", d.GetMessage());
        Assert.Contains(mentioned, d.GetMessage());
        Assert.Equal("Input.cs", d.Location.GetLineSpan().Path);
        // The build already fails on MCPGEN009; no redundant MCPGEN002 next to it.
        Assert.DoesNotContain(result.Diagnostics, x => x.Id == "MCPGEN002");
    }

    [Theory]
    [InlineData("[McpTool(ReadOnly = true, AllowDestructive = true)]")]
    [InlineData("[McpTool(ReadOnly = true, Destructive = true)]")]
    public void MCPGEN009_when_class_attribute_combines_ReadOnly_with_destructive(string classAttr)
    {
        var result = GeneratorTestHarness.Run(WithClassAttr(classAttr, """
            /// <summary>Searches orders with a large filter body.</summary>
            [HttpPost("search")]
            [McpTool]
            public string Search(int id) => "ok";
            """));

        Assert.Contains(result.Diagnostics, x => x.Id == "MCPGEN009" && x.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void No_MCPGEN009_for_class_AllowDestructive_and_action_ReadOnly()
    {
        var result = GeneratorTestHarness.Run(WithClassAttr("[McpTool(AllowDestructive = true)]", """
            /// <summary>Searches orders with a large filter body.</summary>
            [HttpPost("search")]
            [McpTool(ReadOnly = true)]
            public string Search(int id) => "ok";
            """));

        Assert.DoesNotContain(result.Diagnostics, x => x.Id == "MCPGEN009");
        Assert.DoesNotContain(result.Diagnostics, x => x.Id == "MCPGEN002");
        Assert.Contains("ReadOnly = true, Destructive = false, Idempotent = true", result.AllGeneratedSource);
    }

    [Fact]
    public void No_MCPGEN009_for_ReadOnly_false_with_AllowDestructive()
    {
        var result = GeneratorTestHarness.Run(Wrap("""
            /// <summary>Creates an order from the given id.</summary>
            [HttpPost]
            [McpTool(ReadOnly = false, AllowDestructive = true, Destructive = true)]
            public string Create(int id) => "ok";
            """));

        Assert.DoesNotContain(result.Diagnostics, x => x.Id == "MCPGEN009");
    }
}
