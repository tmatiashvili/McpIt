using System.Reflection;
using McpIt;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;

namespace McpIt.Generator.Tests;

// [McpToolBody(typeof(T))] (#9): actions that read Request.Body themselves declare their body
// type so the tool gets a "body" argument with T's schema, sent as the JSON request body.
// MCPGEN006 fires when it is combined with a real body parameter; MCPGEN007 (Info) hints at it
// for POST/PUT/PATCH tools that send no body.
public class ToolBodyTests
{
    private static string Wrap(string method) => $$"""
        using McpIt;
        using Microsoft.AspNetCore.Mvc;
        namespace Demo;
        public record ImportedOrder(string Customer, decimal Total);
        public record ImportRequest(string Source, ImportedOrder[] Orders);
        [ApiController]
        [Route("orders")]
        public class OrdersController : ControllerBase
        {
            {{method}}
        }
        """;

    private const string ImportAction = """
        /// <summary>Imports a batch of orders from a JSON payload.</summary>
        [HttpPost("import")]
        [McpTool(AllowDestructive = true)]
        [McpToolBody(typeof(ImportRequest), Description = "The orders to import.")]
        public async System.Threading.Tasks.Task<string> Import()
        {
            var dto = await System.Text.Json.JsonSerializer.DeserializeAsync<ImportRequest>(Request.Body);
            return dto?.Source ?? "";
        }
        """;

    private static Diagnostic[] Diags(GeneratorResult r, string id) =>
        r.Diagnostics.Where(d => d.Id == id).ToArray();

    private static void AssertCompilesClean(GeneratorResult result)
    {
        var errors = result.CompilationDiagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Generated code did not compile:\n" + string.Join("\n", errors.Select(e => e.ToString())));
    }

    [Fact]
    public void Adds_a_body_argument_of_the_declared_type()
    {
        var result = GeneratorTestHarness.Run(Wrap(ImportAction));
        var src = result.AllGeneratedSource;

        Assert.Contains("param body -> ParameterSource.Body", src);
        Assert.Contains("global::Demo.ImportRequest body", src);
        Assert.Contains("[global::System.ComponentModel.Description(\"The orders to import.\")]", src);
        AssertCompilesClean(result);
    }

    [Fact]
    public void Emitted_call_sends_the_body_as_the_json_request_body()
    {
        var src = GeneratorTestHarness.Run(Wrap(ImportAction)).AllGeneratedSource;

        // Same invoker call shape as a [FromBody] parameter: the object plus its type.
        Assert.Contains(
            "invoker.InvokeToolAsync(\"POST\", __path, __query, (object?)body, typeof(global::Demo.ImportRequest), null, cancellationToken)",
            src);
    }

    [Fact]
    public void Input_schema_includes_body_with_the_declared_types_properties()
    {
        var (result, output) = GeneratorTestHarness.RunWithCompilation(Wrap(ImportAction));
        AssertCompilesClean(result);

        using var pe = new MemoryStream();
        var emit = output.Emit(pe);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        var assembly = Assembly.Load(pe.ToArray());
        var method = assembly.GetType("Demo.Generated.OrdersController_Import_Tool", throwOnError: true)!
            .GetMethod("Invoke", BindingFlags.Public | BindingFlags.Static)!;

        // The invoker is a DI service, so the SDK keeps it out of the schema (as at run time).
        var services = new ServiceCollection()
            .AddSingleton<IMcpEndpointInvoker>(_ => throw new NotSupportedException())
            .BuildServiceProvider();
        var tool = McpServerTool.Create(method, target: null, new McpServerToolCreateOptions { Services = services });
        var schema = tool.ProtocolTool.InputSchema;

        var properties = schema.GetProperty("properties");
        Assert.Equal(["body"], properties.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Contains("body", schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()));

        var body = properties.GetProperty("body");
        Assert.Equal("The orders to import.", body.GetProperty("description").GetString());
        var bodyProps = body.GetProperty("properties");
        Assert.Equal(["source", "orders"], bodyProps.EnumerateObject().Select(p => p.Name).ToArray());
        var item = bodyProps.GetProperty("orders").GetProperty("items").GetProperty("properties");
        Assert.Equal(["customer", "total"], item.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal("number", item.GetProperty("total").GetProperty("type").GetString());
    }

    [Fact]
    public void No_body_related_diagnostics_for_a_declared_body()
    {
        var result = GeneratorTestHarness.Run(Wrap(ImportAction));

        Assert.Empty(Diags(result, "MCPGEN006"));
        Assert.Empty(Diags(result, "MCPGEN007"));
        Assert.Empty(Diags(result, "MCPGEN005")); // the Description covers the body argument
    }

    [Fact]
    public void Body_without_description_is_reported_as_undescribed()
    {
        var result = GeneratorTestHarness.Run(Wrap("""
            /// <summary>Imports a batch of orders from a JSON payload.</summary>
            [HttpPost("import")]
            [McpTool(AllowDestructive = true)]
            [McpToolBody(typeof(ImportRequest))]
            public string Import() => "ok";
            """));

        var d = Assert.Single(Diags(result, "MCPGEN005"));
        Assert.Contains("body", d.GetMessage());
    }

    [Fact]
    public void Combined_with_FromBody_reports_MCPGEN006_and_keeps_only_the_real_body()
    {
        var result = GeneratorTestHarness.Run(Wrap("""
            /// <summary>Imports a batch of orders from a JSON payload.</summary>
            [HttpPost("import")]
            [McpTool(AllowDestructive = true)]
            [McpToolBody(typeof(ImportRequest))]
            public string Import([FromBody] ImportRequest request) => "ok";
            """));

        var d = Assert.Single(Diags(result, "MCPGEN006"));
        Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
        Assert.Contains("'import'", d.GetMessage());
        Assert.Contains("'request'", d.GetMessage());
        Assert.Equal("Input.cs", d.Location.GetLineSpan().Path);

        var src = result.AllGeneratedSource;
        Assert.Contains("(object?)request", src);
        Assert.DoesNotContain("param body ->", src);
        AssertCompilesClean(result);
    }

    [Fact]
    public void Combined_with_an_implicit_complex_body_parameter_reports_MCPGEN006()
    {
        var result = GeneratorTestHarness.Run(Wrap("""
            /// <summary>Imports a batch of orders from a JSON payload.</summary>
            [HttpPost("import")]
            [McpTool(AllowDestructive = true)]
            [McpToolBody(typeof(ImportRequest))]
            public string Import(ImportRequest request) => "ok";
            """));

        Assert.Single(Diags(result, "MCPGEN006"));
        Assert.DoesNotContain("param body ->", result.AllGeneratedSource);
    }

    [Fact]
    public void Uses_requestBody_when_a_parameter_is_already_named_body()
    {
        var result = GeneratorTestHarness.Run(Wrap("""
            /// <summary>Imports a batch of orders from a JSON payload.</summary>
            [HttpPost("import")]
            [McpTool(AllowDestructive = true)]
            [McpToolBody(typeof(ImportRequest))]
            public string Import([FromQuery] string? body) => "ok";
            """));

        var src = result.AllGeneratedSource;
        Assert.Contains("param body -> ParameterSource.Query", src);
        Assert.Contains("param requestBody -> ParameterSource.Body", src);
        Assert.Contains("(object?)requestBody", src);
        AssertCompilesClean(result);
    }

    [Fact]
    public void MCPGEN007_is_info_for_a_post_without_a_body()
    {
        var result = GeneratorTestHarness.Run(Wrap("""
            /// <summary>Cancels an order that has not shipped yet.</summary>
            [HttpPost("{id}/cancel")]
            [McpTool(AllowDestructive = true)]
            public string Cancel(int id) => "ok";
            """));

        var d = Assert.Single(Diags(result, "MCPGEN007"));
        Assert.Equal(DiagnosticSeverity.Info, d.Severity);
        Assert.Contains("'cancel'", d.GetMessage());
        Assert.Contains("[McpToolBody(typeof(T))]", d.GetMessage());
    }

    [Fact]
    public void MCPGEN007_does_not_fire_for_get_or_for_a_real_body()
    {
        var result = GeneratorTestHarness.Run(Wrap("""
            /// <summary>Gets one order with its line items.</summary>
            [HttpGet("{id}")]
            [McpTool]
            public string Get(int id) => "ok";

            /// <summary>Replaces the orders imported from a source system.</summary>
            [HttpPut("import")]
            [McpTool(AllowDestructive = true)]
            public string Replace([FromBody] ImportRequest request) => "ok";
            """));

        Assert.Empty(Diags(result, "MCPGEN007"));
    }

    // -------------------------------------------------------------------------
    // Minimal APIs
    // -------------------------------------------------------------------------

    private const string GenericStub = """

        namespace Microsoft.AspNetCore.Builder
        {
            public interface IEndpointRouteBuilder { }
            public static class MinimalApiStubExtensions
            {
                public static void MapPost<THandler>(this IEndpointRouteBuilder b, string p, THandler h) { }
            }
        }
        """;

    private const string DelegateStub = """

        namespace Microsoft.AspNetCore.Builder
        {
            public static class TestWebApp
            {
                public static object MapPost(this object app, string route, System.Delegate handler) => app;
            }
        }
        """;

    [Fact]
    public void Minimal_api_method_group_handler_gets_the_body_argument()
    {
        var result = GeneratorTestHarness.Run($$"""
            using McpIt;
            using Microsoft.AspNetCore.Builder;
            namespace Demo
            {
                public record ImportRequest(string Source);
                public static class Handlers
                {
                    /// <summary>Imports a batch of orders from a JSON payload.</summary>
                    [McpTool(AllowDestructive = true)]
                    [McpToolBody(typeof(ImportRequest), Description = "The orders to import.")]
                    public static string Import() => "ok";
                }
                public class AppHost : IEndpointRouteBuilder
                {
                    public void Register(IEndpointRouteBuilder app) => app.MapPost("/import", Handlers.Import);
                }
            }
            {{GenericStub}}
            """);

        var src = result.AllGeneratedSource;
        Assert.Contains("param body -> ParameterSource.Body", src);
        Assert.Contains("(object?)body, typeof(global::Demo.ImportRequest)", src);
        Assert.Empty(Diags(result, "MCPGEN007"));
        AssertCompilesClean(result);
    }

    [Fact]
    public void Minimal_api_lambda_gets_the_body_argument()
    {
        var result = GeneratorTestHarness.Run($$"""
            using McpIt;
            using Microsoft.AspNetCore.Builder;
            namespace Demo
            {
                public record ImportRequest(string Source);
                public class AppHost
                {
                    public void Register(object app)
                    {
                        app.MapPost("/import",
                            [McpTool(Name = "importOrders", AllowDestructive = true)]
                            [McpToolBody(typeof(ImportRequest), Description = "The orders to import.")]
                            [System.ComponentModel.Description("Imports a batch of orders from a JSON payload.")]
                            () => "ok");
                    }
                }
            }
            {{DelegateStub}}
            """);

        var src = result.AllGeneratedSource;
        Assert.Contains("Name = \"importOrders\"", src);
        Assert.Contains("param body -> ParameterSource.Body", src);
        Assert.Contains("(object?)body, typeof(global::Demo.ImportRequest)", src);
        Assert.Contains("Description(\"The orders to import.\")", src);
        Assert.Empty(Diags(result, "MCPGEN007"));
        AssertCompilesClean(result);
    }

    [Fact]
    public void Minimal_api_lambda_with_body_parameter_reports_MCPGEN006()
    {
        var result = GeneratorTestHarness.Run($$"""
            using McpIt;
            using Microsoft.AspNetCore.Builder;
            namespace Demo
            {
                public record ImportRequest(string Source);
                public class AppHost
                {
                    public void Register(object app)
                    {
                        app.MapPost("/import",
                            [McpTool(Name = "importOrders", AllowDestructive = true)]
                            [McpToolBody(typeof(ImportRequest))]
                            [System.ComponentModel.Description("Imports a batch of orders from a JSON payload.")]
                            (ImportRequest request) => "ok");
                    }
                }
            }
            {{DelegateStub}}
            """);

        Assert.Single(Diags(result, "MCPGEN006"));
        Assert.DoesNotContain("param body ->", result.AllGeneratedSource);
    }
}
