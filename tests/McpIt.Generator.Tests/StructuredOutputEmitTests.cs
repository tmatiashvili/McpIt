using System.Text.Json;
using McpIt;
using Microsoft.CodeAnalysis;
using ModelContextProtocol.Protocol;

namespace McpIt.Generator.Tests;

// Issue #22: a typed action result becomes the tool's outputSchema, and the JSON answer is
// returned as structuredContent as well as the text block.
public class StructuredOutputEmitTests
{
    private const string Dtos = """
        namespace Demo
        {
            public sealed class Order { public int Id { get; set; } public string? Status { get; set; } }
            public sealed record Problem(string Title);
        }
        """;

    private static string Wrap(string method, string classAttrs = "") => $$"""
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using McpIt;
        using Microsoft.AspNetCore.Mvc;
        namespace Demo
        {
            [Route("orders")]
            {{classAttrs}}
            public class OrdersController : ControllerBase { {{method}} }
        }
        """ + Dtos;

    private const string ObjectAttr = "UseStructuredContent = true, OutputSchemaType = typeof(global::Demo.Order)";
    private const string ObjectShape = "new global::McpIt.McpToolOutputShape(null, null, null, global::McpIt.McpStructuredContent.Object)";
    private const string ArrayShape = "new global::McpIt.McpToolOutputShape(null, null, null, global::McpIt.McpStructuredContent.Array)";

    private static string Generate(string source)
    {
        var result = GeneratorTestHarness.Run(source);
        var errors = result.CompilationDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0,
            "Generated code did not compile:\n" + string.Join("\n", errors.Select(e => e.ToString())) +
            "\n\n" + result.AllGeneratedSource);
        return result.AllGeneratedSource;
    }

    private static void AssertObjectOutput(string generated, string type = "global::Demo.Order")
    {
        Assert.Contains($"UseStructuredContent = true, OutputSchemaType = typeof({type})", generated);
        Assert.Contains(ObjectShape, generated);
    }

    private static void AssertNoOutput(string generated)
    {
        Assert.DoesNotContain("UseStructuredContent", generated);
        Assert.DoesNotContain("McpStructuredContent", generated);
    }

    [Theory]
    [InlineData("public Order Get(int id) => new();")]
    [InlineData("public Order? Get(int id) => null;")]
    [InlineData("public Task<Order> Get(int id) => Task.FromResult(new Order());")]
    [InlineData("public ValueTask<Order> Get(int id) => default;")]
    [InlineData("public ActionResult<Order> Get(int id) => new Order();")]
    [InlineData("public Task<ActionResult<Order>> Get(int id) => Task.FromResult<ActionResult<Order>>(new Order());")]
    [InlineData("public async ValueTask<ActionResult<Order?>> Get(int id) { await Task.Yield(); return NotFound(); }")]
    public void Typed_results_get_an_object_output_schema(string method)
    {
        var generated = Generate(Wrap($$"""
            /// <summary>Gets an order.</summary>
            [HttpGet("{id}")]
            [McpTool]
            {{method}}
            """));

        AssertObjectOutput(generated);
    }

    [Theory]
    [InlineData("[ProducesResponseType(typeof(Order), 200)] public IActionResult Get(int id) => Ok();")]
    [InlineData("[ProducesResponseType(typeof(Problem), 404)] [ProducesResponseType(typeof(Order), 200)] public Task<IActionResult> Get(int id) => null!;")]
    [InlineData("[ProducesResponseType<Order>(201)] public IActionResult Get(int id) => Ok();")]
    [InlineData("[ProducesResponseType(200, Type = typeof(Order))] public ActionResult Get(int id) => Ok();")]
    [InlineData("[Produces(typeof(Order))] public IActionResult Get(int id) => Ok();")]
    public void ProducesResponseType_gives_the_output_schema_of_an_untyped_result(string method)
    {
        var generated = Generate(Wrap($$"""
            /// <summary>Gets an order.</summary>
            [HttpGet("{id}")]
            [McpTool]
            {{method}}
            """));

        AssertObjectOutput(generated);
    }

    [Theory]
    [InlineData("public IActionResult Get(int id) => Ok();")]
    [InlineData("[ProducesResponseType(typeof(Problem), 400)] public IActionResult Get(int id) => Ok();")]
    [InlineData("[ProducesResponseType(204)] public IActionResult Get(int id) => NoContent();")]
    [InlineData("public void Get(int id) { }")]
    [InlineData("public Task Get(int id) => Task.CompletedTask;")]
    [InlineData("public string Get(int id) => \"ok\";")]
    [InlineData("public Task<string> Get(int id) => Task.FromResult(\"ok\");")]
    [InlineData("public int Get(int id) => id;")]
    [InlineData("public System.Guid Get(int id) => default;")]
    [InlineData("public System.DateTime? Get(int id) => null;")]
    [InlineData("public byte[] Get(int id) => new byte[0];")]
    [InlineData("public object Get(int id) => new();")]
    [InlineData("public FileResult Get(int id) => null!;")]
    [InlineData("public System.IO.Stream Get(int id) => null!;")]
    [InlineData("public Dictionary<string, Order> Get(int id) => new();")]
    [InlineData("public ActionResult<string> Get(int id) => \"ok\";")]
    [InlineData("public System.Text.Json.JsonElement Get(int id) => default;")]
    [InlineData("public IAsyncEnumerable<Order> Get(int id) => null!;")]
    public void Results_with_no_object_shape_get_no_output_schema(string method)
    {
        var generated = Generate(Wrap($$"""
            /// <summary>Gets an order.</summary>
            [HttpGet("{id}")]
            [McpTool]
            {{method}}
            """));

        AssertNoOutput(generated);
    }

    [Theory]
    [InlineData("public List<Order> Get(int id) => new();", "global::System.Collections.Generic.List<global::Demo.Order>")]
    [InlineData("public Order[] Get(int id) => new Order[0];", "global::Demo.Order[]")]
    [InlineData("public Task<IEnumerable<Order>> Get(int id) => null!;", "global::System.Collections.Generic.IEnumerable<global::Demo.Order>")]
    [InlineData("public ActionResult<IReadOnlyList<string>> Get(int id) => null!;", "global::System.Collections.Generic.IReadOnlyList<string>")]
    public void Collection_results_are_wrapped_in_a_result_property(string method, string type)
    {
        var generated = Generate(Wrap($$"""
            /// <summary>Lists orders.</summary>
            [HttpGet("{id}")]
            [McpTool]
            {{method}}
            """));

        Assert.Contains($"UseStructuredContent = true, OutputSchemaType = typeof(global::McpIt.McpCollectionResult<{type}>)", generated);
        Assert.Contains(ArrayShape, generated);
    }

    [Fact]
    public void Output_shaping_turns_structured_output_off()
    {
        var generated = Generate(Wrap("""
            /// <summary>Gets an order.</summary>
            [HttpGet("{id}")]
            [McpTool]
            [McpToolOutput(Fields = new[] { "id" })]
            public Order Get(int id) => new();
            """));

        AssertNoOutput(generated);
        Assert.Contains("new global::McpIt.McpToolOutputShape(null, new string[] { \"id\" }, null)", generated);
    }

    [Fact]
    public void StructuredOutput_false_on_the_action_turns_it_off()
    {
        var generated = Generate(Wrap("""
            /// <summary>Gets an order.</summary>
            [HttpGet("{id}")]
            [McpTool(StructuredOutput = false)]
            public Order Get(int id) => new();
            """));

        AssertNoOutput(generated);
    }

    [Fact]
    public void StructuredOutput_false_on_the_controller_is_the_default_for_its_actions()
    {
        var generated = Generate(Wrap("""
            /// <summary>Gets an order.</summary>
            [HttpGet("{id}")]
            [McpTool]
            public Order Get(int id) => new();
            """, classAttrs: "[McpTool(StructuredOutput = false)]"));

        AssertNoOutput(generated);
    }

    [Fact]
    public void StructuredOutput_true_on_the_action_overrides_the_controller_default()
    {
        var generated = Generate(Wrap("""
            /// <summary>Gets an order.</summary>
            [HttpGet("{id}")]
            [McpTool(StructuredOutput = true)]
            public Order Get(int id) => new();
            """, classAttrs: "[McpTool(StructuredOutput = false)]"));

        AssertObjectOutput(generated);
    }

    [Fact]
    public void A_private_nested_result_type_gets_no_output_schema()
    {
        var generated = Generate(Wrap("""
            private sealed class Hidden { public int Id { get; set; } }
            /// <summary>Gets an order.</summary>
            [HttpGet("{id}")]
            [McpTool]
            [ProducesResponseType(typeof(List<Hidden>), 200)]
            public IActionResult Get(int id) => Ok();
            """));

        AssertNoOutput(generated);
    }

    [Fact]
    public void A_scope_gated_tool_gets_the_output_schema_too()
    {
        var generated = Generate(Wrap("""
            /// <summary>Gets an order.</summary>
            [HttpGet("{id}")]
            [McpTool(RequiredScope = "orders.read")]
            public Order Get(int id) => new();
            """));

        AssertObjectOutput(generated);
        // The denial carries no structuredContent, so it must be an error result.
        Assert.Contains("return global::McpIt.McpToolResults.Error(global::McpIt.McpScopeGuard.Denied(", generated);
    }

    // ------------------------------------------------------------------ minimal APIs

    private static string MinimalApi(string handler) => $$"""
        using System.Threading.Tasks;
        using McpIt;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        namespace Demo
        {
            public static class Handlers
            {
                /// <summary>Gets an order.</summary>
                [McpTool]
                {{handler}}
            }
            public static class AppHost
            {
                public static void Register(IEndpointRouteBuilder app) => app.MapGet("/orders/{id}", Handlers.Get);
            }
        }
        """ + Dtos + MinimalApiGeneratorTests.Stub;

    [Theory]
    [InlineData("public static Ok<Order> Get(int id) => TypedResults.Ok(new Order());")]
    [InlineData("public static Task<Results<Ok<Order>, NotFound>> Get(int id) => null!;")]
    [InlineData("public static Results<NotFound, Created<Order>> Get(int id) => null!;")]
    [InlineData("public static Order Get(int id) => new();")]
    [InlineData("[Microsoft.AspNetCore.Mvc.ProducesResponseType(typeof(Order), 200)] public static IResult Get(int id) => Results.Ok();")]
    public void Minimal_api_typed_results_get_an_object_output_schema(string handler)
    {
        AssertObjectOutput(Generate(MinimalApi(handler)));
    }

    [Theory]
    [InlineData("public static IResult Get(int id) => Results.Ok();")]
    [InlineData("public static Results<Ok<Order>, Ok<Problem>> Get(int id) => null!;")]
    [InlineData("public static NoContent Get(int id) => TypedResults.NoContent();")]
    public void Minimal_api_results_with_no_single_success_type_get_no_output_schema(string handler)
    {
        AssertNoOutput(Generate(MinimalApi(handler)));
    }

    [Fact]
    public void Minimal_api_lambda_result_gets_an_output_schema()
    {
        var src = """
            using McpIt;
            using Microsoft.AspNetCore.Builder;
            namespace Demo
            {
                public static class AppHost
                {
                    public static void Register(IEndpointRouteBuilder app) =>
                        app.MapGet("/orders/{id}", [McpTool] [System.ComponentModel.Description("Gets an order.")] (int id) => new Order { Id = id });
                }
            }
            """ + Dtos + MinimalApiGeneratorTests.Stub;

        AssertObjectOutput(Generate(src));
    }

    [Fact]
    public void Minimal_api_lambda_can_opt_out()
    {
        var src = """
            using McpIt;
            using Microsoft.AspNetCore.Builder;
            namespace Demo
            {
                public static class AppHost
                {
                    public static void Register(IEndpointRouteBuilder app) =>
                        app.MapGet("/orders/{id}", [McpTool(StructuredOutput = false)] [System.ComponentModel.Description("Gets an order.")] (int id) => new Order { Id = id });
                }
            }
            """ + Dtos + MinimalApiGeneratorTests.Stub;

        AssertNoOutput(Generate(src));
    }

    // The real Map*(string, Delegate) shape, where Roslyn binds no method symbol to the lambda.
    private static string DelegateLambda(string lambda) => $$"""
        using McpIt;
        using Microsoft.AspNetCore.Builder;
        namespace Demo
        {
            public class AppHost
            {
                public void Register(object app) => app.MapGet("/orders/{id}", {{lambda}});
            }
        }
        namespace Microsoft.AspNetCore.Builder
        {
            public static class TestWebApp
            {
                public static object MapGet(this object app, string route, System.Delegate handler) => app;
            }
        }
        """ + Dtos;

    [Fact]
    public void Delegate_typed_lambda_result_gets_an_output_schema()
    {
        AssertObjectOutput(Generate(DelegateLambda(
            """[McpTool] [System.ComponentModel.Description("Gets an order.")] (int id) => new Order { Id = id }""")));
    }

    [Fact]
    public void Delegate_typed_lambda_can_opt_out()
    {
        AssertNoOutput(Generate(DelegateLambda(
            """[McpTool(StructuredOutput = false)] [System.ComponentModel.Description("Gets an order.")] (int id) => new Order { Id = id }""")));
    }

    [Fact]
    public void Delegate_typed_lambda_returning_a_string_gets_no_output_schema()
    {
        AssertNoOutput(Generate(DelegateLambda(
            """[McpTool] [System.ComponentModel.Description("Gets an order.")] (int id) => "ok" """)));
    }

    // ------------------------------------------------------------------ what the SDK lists and returns

    [Fact]
    public void The_sdk_lists_the_result_type_as_the_output_schema()
    {
        var runner = GeneratedToolRunner.Compile(Wrap("""
            /// <summary>Gets an order.</summary>
            [HttpGet("{id}")]
            [McpTool]
            public Task<ActionResult<Order>> Get(int id) => null!;
            """));

        var schema = runner.OutputSchema("Demo.Generated.OrdersController_Get_Tool");

        Assert.NotNull(schema);
        Assert.Equal("object", schema!.Value.GetProperty("type").GetString());
        var props = schema.Value.GetProperty("properties");
        Assert.True(props.TryGetProperty("id", out _), schema.Value.ToString());
        Assert.True(props.TryGetProperty("status", out _), schema.Value.ToString());
    }

    [Fact]
    public void The_sdk_lists_a_collection_result_wrapped_in_a_result_property()
    {
        var runner = GeneratedToolRunner.Compile(Wrap("""
            /// <summary>Lists orders.</summary>
            [HttpGet]
            [McpTool]
            public List<Order> List() => new();
            """));

        var schema = runner.OutputSchema("Demo.Generated.OrdersController_List_Tool");

        Assert.NotNull(schema);
        Assert.Equal("object", schema!.Value.GetProperty("type").GetString());
        var result = schema.Value.GetProperty("properties").GetProperty("result");
        Assert.Contains("array", result.GetProperty("type").ToString());
    }

    [Fact]
    public void A_tool_without_a_typed_result_has_no_output_schema()
    {
        var runner = GeneratedToolRunner.Compile(Wrap("""
            /// <summary>Gets an order.</summary>
            [HttpGet("{id}")]
            [McpTool]
            public IActionResult Get(int id) => Ok();
            """));

        Assert.Null(runner.OutputSchema("Demo.Generated.OrdersController_Get_Tool"));
    }

    [Fact]
    public void The_generated_tool_returns_the_json_object_as_structured_content()
    {
        var runner = GeneratedToolRunner.Compile(Wrap("""
            /// <summary>Gets an order.</summary>
            [HttpGet("{id}")]
            [McpTool]
            public Order Get(int id) => new();
            """));

        const string json = """{"id":7,"status":"paid"}""";
        var result = runner.CallWithResponse("Demo.Generated.OrdersController_Get_Tool",
            new McpEndpointResponse { StatusCode = 200, MediaType = "application/json", Text = json },
            new() { ["id"] = 7 });

        Assert.NotEqual(true, result.IsError);
        Assert.Equal(json, Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
        Assert.NotNull(result.StructuredContent);
        Assert.Equal(7, result.StructuredContent!.Value.GetProperty("id").GetInt32());
    }

    [Fact]
    public void The_generated_tool_wraps_a_json_array_in_a_result_property()
    {
        var runner = GeneratedToolRunner.Compile(Wrap("""
            /// <summary>Lists orders.</summary>
            [HttpGet]
            [McpTool]
            public List<Order> List() => new();
            """));

        var result = runner.CallWithResponse("Demo.Generated.OrdersController_List_Tool",
            new McpEndpointResponse { StatusCode = 200, MediaType = "application/json", Text = """[{"id":1},{"id":2}]""" });

        Assert.NotNull(result.StructuredContent);
        Assert.Equal(2, result.StructuredContent!.Value.GetProperty("result").GetArrayLength());
    }
}
