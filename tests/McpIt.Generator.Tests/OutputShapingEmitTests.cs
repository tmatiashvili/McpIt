using Microsoft.CodeAnalysis;

namespace McpIt.Generator.Tests;

public class OutputShapingEmitTests
{
    private static string Wrap(string method) => $$"""
        using McpIt;
        using Microsoft.AspNetCore.Mvc;
        namespace Demo;
        [Route("orders")]
        public class OrdersController : ControllerBase { {{method}} }
        """;

    [Fact]
    public void Tool_with_output_attribute_passes_the_shape_to_the_invoker()
    {
        var src = Wrap("""
            /// <summary>Gets an order.</summary>
            [HttpGet("{id}")]
            [McpTool]
            [McpToolOutput(Fields = new[]{"id","status"}, MaxLength = 500)]
            public string Get(int id) => "ok";
            """);
        var result = GeneratorTestHarness.Run(src);
        var generated = result.AllGeneratedSource;

        // The invoker shapes successful text answers only; errors and binary content are not shaped.
        Assert.DoesNotContain("OutputShaper", generated);
        Assert.Contains("return invoker.InvokeToolAsync(", generated);
        Assert.Contains("new global::McpIt.McpToolOutputShape(500, new string[] { \"id\", \"status\" }, null)", generated);
    }

    [Fact]
    public void Tool_without_output_attribute_passes_no_shape()
    {
        var src = Wrap("""
            /// <summary>Gets an order.</summary>
            [HttpGet("{id}")]
            [McpTool]
            public string Get(int id) => "ok";
            """);
        var result = GeneratorTestHarness.Run(src);
        var generated = result.AllGeneratedSource;

        Assert.DoesNotContain("async ", generated);
        Assert.DoesNotContain("McpToolOutputShape", generated);
        Assert.Contains("return invoker.InvokeToolAsync(\"GET\", __path, __query, (object?)null, (global::System.Type?)null, null, cancellationToken)", generated);
    }

    [Fact]
    public void Output_shaping_generated_code_compiles_clean()
    {
        var src = Wrap("""
            /// <summary>Gets an order.</summary>
            [HttpGet("{id}")]
            [McpTool]
            [McpToolOutput(Fields = new[]{"id","status"}, MaxLength = 500)]
            public string Get(int id) => "ok";
            """);
        var result = GeneratorTestHarness.Run(src);
        var errors = result.CompilationDiagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Generated code did not compile cleanly:\n" + string.Join("\n", errors.Select(e => e.ToString())));
    }

    [Fact]
    public void Output_attribute_only_maxlength_passes_null_fields()
    {
        var src = Wrap("""
            /// <summary>Gets an order.</summary>
            [HttpGet("{id}")]
            [McpTool]
            [McpToolOutput(MaxLength = 100)]
            public string Get(int id) => "ok";
            """);
        var result = GeneratorTestHarness.Run(src);
        var generated = result.AllGeneratedSource;

        Assert.Contains("new global::McpIt.McpToolOutputShape(100, null, null)", generated);
    }
}
