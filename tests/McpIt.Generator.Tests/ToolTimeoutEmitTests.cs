using Microsoft.CodeAnalysis;

namespace McpIt.Generator.Tests;

// Issue #27: [McpTool(TimeoutSeconds = n)] reaches the invoker through McpToolOutputShape.Timeout.
public class ToolTimeoutEmitTests
{
    private const string Dtos = """
        namespace Demo
        {
            public sealed class Order { public int Id { get; set; } }
        }
        """;

    private static string Controller(string method, string classAttrs = "") => $$"""
        using McpIt;
        using Microsoft.AspNetCore.Mvc;
        namespace Demo
        {
            [Route("bookings")]
            {{classAttrs}}
            public class BookingsController : ControllerBase { {{method}} }
        }
        """ + Dtos;

    private static string Generate(string source)
    {
        var result = GeneratorTestHarness.Run(source);
        var errors = result.CompilationDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0,
            "Generated code did not compile:\n" + string.Join("\n", errors.Select(e => e.ToString())) +
            "\n\n" + result.AllGeneratedSource);
        return result.AllGeneratedSource;
    }

    private static string TimeoutInit(int seconds) =>
        "{ Timeout = global::System.TimeSpan.FromSeconds(" + seconds + ") }";

    [Fact]
    public void Action_TimeoutSeconds_is_carried_by_the_output_shape()
    {
        var generated = Generate(Controller("""
            /// <summary>Gets a booking.</summary>
            [HttpGet("{id}")]
            [McpTool(TimeoutSeconds = 300)]
            public string Get(int id) => "ok";
            """));

        Assert.Contains("new global::McpIt.McpToolOutputShape(null, null, null) " + TimeoutInit(300), generated);
    }

    [Fact]
    public void Without_TimeoutSeconds_no_timeout_is_emitted()
    {
        var generated = Generate(Controller("""
            /// <summary>Gets a booking.</summary>
            [HttpGet("{id}")]
            [McpTool]
            public string Get(int id) => "ok";
            """));

        Assert.DoesNotContain("Timeout =", generated);
        Assert.Contains(", null, cancellationToken)", generated);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Zero_or_negative_TimeoutSeconds_is_ignored(int seconds)
    {
        var generated = Generate(Controller($$"""
            /// <summary>Gets a booking.</summary>
            [HttpGet("{id}")]
            [McpTool(TimeoutSeconds = {{seconds}})]
            public string Get(int id) => "ok";
            """));

        Assert.DoesNotContain("Timeout =", generated);
    }

    [Fact]
    public void Timeout_combines_with_output_shaping()
    {
        var generated = Generate(Controller("""
            /// <summary>Gets a booking.</summary>
            [HttpGet("{id}")]
            [McpTool(TimeoutSeconds = 30)]
            [McpToolOutput(MaxLength = 100)]
            public string Get(int id) => "ok";
            """));

        Assert.Contains("new global::McpIt.McpToolOutputShape(100, null, null) " + TimeoutInit(30), generated);
    }

    [Fact]
    public void Timeout_combines_with_structured_content()
    {
        var generated = Generate(Controller("""
            /// <summary>Gets a booking.</summary>
            [HttpGet("{id}")]
            [McpTool(TimeoutSeconds = 45)]
            public Order Get(int id) => new();
            """));

        Assert.Contains(
            "new global::McpIt.McpToolOutputShape(null, null, null, global::McpIt.McpStructuredContent.Object) " + TimeoutInit(45),
            generated);
    }

    [Fact]
    public void Class_level_TimeoutSeconds_is_a_default_for_its_actions()
    {
        var generated = Generate(Controller("""
            /// <summary>Gets a booking.</summary>
            [HttpGet("{id}")]
            [McpTool]
            public string Get(int id) => "ok";
            """, classAttrs: "[McpTool(TimeoutSeconds = 120)]"));

        Assert.Contains(TimeoutInit(120), generated);
    }

    [Fact]
    public void Action_TimeoutSeconds_wins_over_the_class_default()
    {
        var generated = Generate(Controller("""
            /// <summary>Gets a booking.</summary>
            [HttpGet("{id}")]
            [McpTool(TimeoutSeconds = 600)]
            public string Get(int id) => "ok";

            /// <summary>Lists bookings.</summary>
            [HttpGet]
            [McpTool]
            public string List() => "ok";
            """, classAttrs: "[McpTool(TimeoutSeconds = 120)]"));

        Assert.Contains(TimeoutInit(600), generated);
        Assert.Contains(TimeoutInit(120), generated);
    }

    [Fact]
    public void Minimal_api_method_group_handler_carries_TimeoutSeconds()
    {
        var generated = Generate("""
            using McpIt;
            using Microsoft.AspNetCore.Builder;
            namespace Demo
            {
                public static class Handlers
                {
                    /// <summary>Books a trip with a slow supplier.</summary>
                    [McpTool(TimeoutSeconds = 300, AllowDestructive = true)]
                    public static string Book(int id) => "ok";
                }
                public static class AppHost
                {
                    public static void Register(IEndpointRouteBuilder app) => app.MapPost("/bookings/{id}", Handlers.Book);
                }
            }
            """ + MinimalApiGeneratorTests.Stub);

        Assert.Contains(TimeoutInit(300), generated);
    }

    [Fact]
    public void Minimal_api_lambda_carries_TimeoutSeconds()
    {
        var generated = Generate("""
            using McpIt;
            using Microsoft.AspNetCore.Builder;
            namespace Demo
            {
                public static class AppHost
                {
                    public static void Register(IEndpointRouteBuilder app) =>
                        app.MapGet("/bookings/{id}", [McpTool(TimeoutSeconds = 90)] [System.ComponentModel.Description("Gets a booking.")] (int id) => "ok");
                }
            }
            """ + MinimalApiGeneratorTests.Stub);

        Assert.Contains(TimeoutInit(90), generated);
    }

    [Fact]
    public void Delegate_typed_lambda_carries_TimeoutSeconds_including_const_references()
    {
        // The real Map*(string, Delegate) shape: the generator reads the attribute from syntax.
        var generated = Generate("""
            using McpIt;
            using Microsoft.AspNetCore.Builder;
            namespace Demo
            {
                public class AppHost
                {
                    private const int SupplierTimeout = 240;
                    public void Register(object app) =>
                        app.MapGet("/bookings/{id}", [McpTool(TimeoutSeconds = SupplierTimeout)] [System.ComponentModel.Description("Gets a booking.")] (int id) => "ok");
                }
            }
            namespace Microsoft.AspNetCore.Builder
            {
                public static class TestWebApp
                {
                    public static object MapGet(this object app, string route, System.Delegate handler) => app;
                }
            }
            """);

        Assert.Contains(TimeoutInit(240), generated);
    }

    [Fact]
    public void TimeoutSeconds_does_not_change_the_manifest_hash()
    {
        static string Source(string attr) => $$"""
            using McpIt;
            using Microsoft.AspNetCore.Mvc;
            namespace Demo;
            [Route("bookings")]
            public class BookingsController : ControllerBase
            {
                /// <summary>Gets a booking.</summary>
                [HttpGet("{id}")]
                [McpTool{{attr}}]
                public string Get(int id) => "ok";
            }
            """;

        var without = ManifestGeneratorTests.ExtractAggregateHash(ManifestGeneratorTests.RunManifest(Source("")).AllGeneratedSource);
        var with = ManifestGeneratorTests.ExtractAggregateHash(
            ManifestGeneratorTests.RunManifest(Source("(TimeoutSeconds = 300)")).AllGeneratedSource);

        Assert.Equal(64, without.Length);
        Assert.Equal(without, with);
    }
}
