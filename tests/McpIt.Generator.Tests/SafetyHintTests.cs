using Microsoft.CodeAnalysis;

namespace McpIt.Generator.Tests;

public class SafetyHintTests
{
    private static string Wrap(string method) => $$"""
        using McpIt;
        using Microsoft.AspNetCore.Mvc;
        namespace Demo;
        public record CreateOrderRequest(string Sku, int Qty);
        [Route("orders")]
        public class OrdersController : ControllerBase { {{method}} }
        """;

    [Fact]
    public void Get_tool_emits_readonly_hint_and_does_not_warn_destructive()
    {
        var src = Wrap("""
            /// <summary>Gets an order.</summary>
            [HttpGet("{id}")]
            [McpTool]
            public string Get(int id) => "ok";
            """);
        var result = GeneratorTestHarness.Run(src);

        Assert.Contains("ReadOnly = true", result.AllGeneratedSource);
        Assert.Contains("Destructive = false", result.AllGeneratedSource);
        Assert.Contains("Idempotent = true", result.AllGeneratedSource);
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "MCPGEN002");
    }

    [Fact]
    public void Post_tool_emits_destructive_hint_and_warns()
    {
        var src = Wrap("""
            /// <summary>Creates an order.</summary>
            [HttpPost]
            [McpTool]
            public string Create([FromBody] CreateOrderRequest request) => "ok";
            """);
        var result = GeneratorTestHarness.Run(src);

        Assert.Contains("ReadOnly = false", result.AllGeneratedSource);
        Assert.Contains("Destructive = true", result.AllGeneratedSource);
        Assert.Contains(result.Diagnostics, d => d.Id == "MCPGEN002");
    }

    [Fact]
    public void Delete_tool_warns_destructive()
    {
        var src = Wrap("""
            /// <summary>Deletes an order.</summary>
            [HttpDelete("{id}")]
            [McpTool]
            public string Delete(int id) => "ok";
            """);
        var result = GeneratorTestHarness.Run(src);

        Assert.Contains("Destructive = true", result.AllGeneratedSource);
        Assert.Contains(result.Diagnostics, d => d.Id == "MCPGEN002");
    }

    [Fact]
    public void Destructive_tool_with_allow_does_not_warn()
    {
        var src = Wrap("""
            /// <summary>Creates an order.</summary>
            [HttpPost]
            [McpTool(AllowDestructive = true)]
            public string Create([FromBody] CreateOrderRequest request) => "ok";
            """);
        var result = GeneratorTestHarness.Run(src);

        Assert.Contains("Destructive = true", result.AllGeneratedSource);
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "MCPGEN002");
    }

    [Fact]
    public void Safety_hints_compile_clean()
    {
        var src = Wrap("""
            /// <summary>Creates an order.</summary>
            [HttpPost]
            [McpTool(AllowDestructive = true)]
            public string Create([FromBody] CreateOrderRequest request) => "ok";
            """);
        var result = GeneratorTestHarness.Run(src);
        var errors = result.CompilationDiagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Generated code did not compile cleanly:\n" + string.Join("\n", errors.Select(e => e.ToString())));
    }
    // ------------------------------------------------------------------ #36 explicit safety hints

    private static string Hints(bool readOnly, bool destructive, bool idempotent, bool openWorld = false) =>
        $"ReadOnly = {(readOnly ? "true" : "false")}, Destructive = {(destructive ? "true" : "false")}, " +
        $"Idempotent = {(idempotent ? "true" : "false")}, OpenWorld = {(openWorld ? "true" : "false")}";

    private static void AssertCompiles(GeneratorResult result)
    {
        var errors = result.CompilationDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(e => e.ToString())));
    }

    [Fact]
    public void Post_with_ReadOnly_is_readonly_not_destructive_idempotent_and_does_not_warn()
    {
        var result = GeneratorTestHarness.Run(Wrap("""
            /// <summary>Searches orders with a large filter body.</summary>
            [HttpPost("search")]
            [McpTool(ReadOnly = true)]
            public string Search([FromBody] CreateOrderRequest request) => "ok";
            """));

        AssertCompiles(result);
        Assert.Contains(Hints(true, false, true), result.AllGeneratedSource);
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "MCPGEN002");
    }

    [Fact]
    public void ReadOnly_with_explicit_Idempotent_false_keeps_idempotent_false()
    {
        var result = GeneratorTestHarness.Run(Wrap("""
            /// <summary>Previews a price quote for an order.</summary>
            [HttpPost("quote")]
            [McpTool(ReadOnly = true, Idempotent = false)]
            public string Quote([FromBody] CreateOrderRequest request) => "ok";
            """));

        AssertCompiles(result);
        Assert.Contains(Hints(true, false, false), result.AllGeneratedSource);
    }

    [Fact]
    public void ReadOnly_false_on_get_clears_readonly_and_keeps_verb_destructive_and_idempotent()
    {
        var result = GeneratorTestHarness.Run(Wrap("""
            /// <summary>Gets an order and records a view.</summary>
            [HttpGet("{id}")]
            [McpTool(ReadOnly = false)]
            public string Get(int id) => "ok";
            """));

        Assert.Contains(Hints(false, false, true), result.AllGeneratedSource);
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "MCPGEN002");
    }

    [Fact]
    public void Post_with_Destructive_false_is_a_non_destructive_write_and_does_not_warn()
    {
        var result = GeneratorTestHarness.Run(Wrap("""
            /// <summary>Creates a draft order.</summary>
            [HttpPost("drafts")]
            [McpTool(Destructive = false)]
            public string CreateDraft([FromBody] CreateOrderRequest request) => "ok";
            """));

        AssertCompiles(result);
        Assert.Contains(Hints(false, false, false), result.AllGeneratedSource);
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "MCPGEN002");
    }

    [Fact]
    public void Get_with_Destructive_true_is_destructive_not_readonly_and_warns()
    {
        var result = GeneratorTestHarness.Run(Wrap("""
            /// <summary>Gets an order and purges it from the cache.</summary>
            [HttpGet("{id}")]
            [McpTool(Destructive = true)]
            public string Get(int id) => "ok";
            """));

        Assert.Contains(Hints(false, true, true), result.AllGeneratedSource);
        Assert.Contains(result.Diagnostics, d => d.Id == "MCPGEN002");
    }

    [Fact]
    public void Get_with_Destructive_true_and_AllowDestructive_does_not_warn()
    {
        var result = GeneratorTestHarness.Run(Wrap("""
            /// <summary>Gets an order and purges it from the cache.</summary>
            [HttpGet("{id}")]
            [McpTool(Destructive = true, AllowDestructive = true)]
            public string Get(int id) => "ok";
            """));

        Assert.Contains(Hints(false, true, true), result.AllGeneratedSource);
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "MCPGEN002");
    }

    [Fact]
    public void Explicit_Idempotent_true_on_post_is_emitted()
    {
        var result = GeneratorTestHarness.Run(Wrap("""
            /// <summary>Upserts an order by its client key.</summary>
            [HttpPost("upsert")]
            [McpTool(Idempotent = true, AllowDestructive = true)]
            public string Upsert([FromBody] CreateOrderRequest request) => "ok";
            """));

        Assert.Contains(Hints(false, true, true), result.AllGeneratedSource);
    }

    [Fact]
    public void Explicit_OpenWorld_true_is_emitted()
    {
        var result = GeneratorTestHarness.Run(Wrap("""
            /// <summary>Looks up live rates at an external supplier.</summary>
            [HttpGet("rates")]
            [McpTool(OpenWorld = true)]
            public string Rates() => "ok";
            """));

        AssertCompiles(result);
        Assert.Contains(Hints(true, false, true, openWorld: true), result.AllGeneratedSource);
    }
}
