namespace McpIt.Generator.Tests;

/// <summary>
/// A parameter MVC treats as optional (default value, nullable value type, nullable reference type,
/// or a reference type in a nullable-oblivious context) must not be in the tool's "required" list,
/// and a call that leaves it out must work (issue #16).
/// </summary>
public class OptionalParameterTests
{
    private static string Controller(string body, string nullable = "#nullable enable") => $$"""
        {{nullable}}
        using System;
        using McpIt;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ModelBinding;
        namespace Demo;
        public enum Status { Active = 1, Closed = 2 }
        public class Filter { public string? Name { get; set; } }
        [ApiController]
        public class CatalogController : ControllerBase
        {
            {{body}}
        }
        """;

    private const string Tool = "Demo.Generated.CatalogController_Countries_Tool";

    [Fact]
    public void Escaped_identifiers_keep_their_wire_names()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            [HttpGet("api/{class}")]
            [McpTool]
            public IActionResult Countries(string @class, string @event = "") => Ok();
            """));

        var call = runner.Call(Tool, new Dictionary<string, object?> { ["class"] = "a", ["event"] = "b" });
        Assert.Equal("event=b", call.Query);
    }

    [Fact]
    public void Injected_parameters_and_locals_avoid_endpoint_names()
    {
        GeneratedToolRunner.Compile(Controller("""
            [HttpGet("api/countries")]
            [McpTool(RequiredScope = "catalog")]
            public IActionResult Countries(string invoker, string _invoker, string httpContextAccessor,
                string cancellationToken, string __path, string __query) => Ok();
            """));
    }

    [Fact]
    public void Issue_repro_only_non_optional_parameters_are_required()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            /// <summary>Countries to sell.</summary>
            [HttpGet("api/countries")]
            [McpTool]
            public IActionResult Countries(bool onlyHotels, string salesMode, Guid? departureCityId, Guid? reservationId, string countryCode = "")
                => Ok();
            """));

        Assert.Equal(["onlyHotels", "salesMode"], runner.Required(Tool).OrderBy(x => x).ToArray());

        var call = runner.Call(Tool, new Dictionary<string, object?> { ["onlyHotels"] = true, ["salesMode"] = "b2c" });
        Assert.Equal("onlyHotels=true&salesMode=b2c", call.Query);

        var full = runner.Call(Tool, new Dictionary<string, object?>
        {
            ["onlyHotels"] = false,
            ["salesMode"] = "b2b",
            ["departureCityId"] = Guid.Parse("3f25e3c4-0c1b-4d6e-9a51-7f1e2d3c3301"),
            ["countryCode"] = "TR",
        });
        Assert.Equal("onlyHotels=false&salesMode=b2b&departureCityId=3f25e3c4-0c1b-4d6e-9a51-7f1e2d3c3301&countryCode=TR", full.Query);
    }

    [Fact]
    public void Default_values_of_every_constant_kind_are_carried_over()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            /// <summary>Countries.</summary>
            [HttpGet("api/countries")]
            [McpTool]
            public IActionResult Countries(
                int page = 1, long offset = -3, decimal min = 1.5m, double ratio = 0.25, float scale = 2.5f,
                bool flag = true, char sep = ',', string name = "a\"b", Status status = Status.Closed,
                Status? maybe = null, uint count = 7, string? q = null, Guid id = default)
                => Ok();
            """));

        Assert.Empty(runner.Required(Tool));
        // Values equal to the declared default are left out: the endpoint applies the same default.
        Assert.Null(runner.Call(Tool).Query);

        var call = runner.Call(Tool, new Dictionary<string, object?> { ["page"] = 2, ["status"] = Status(runner, 1) });
        Assert.Equal("page=2&status=Active", call.Query);

        var props = runner.Schema(Tool).GetProperty("properties");
        Assert.Equal(1, props.GetProperty("page").GetProperty("default").GetInt32());
        Assert.Equal("a\"b", props.GetProperty("name").GetProperty("default").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, props.GetProperty("q").GetProperty("default").ValueKind);
    }

    private static object Status(GeneratedToolRunner runner, int value) =>
        Enum.ToObject(runner.InvokeMethod(Tool).GetParameters().Single(p => p.Name == "status").ParameterType, value);

    [Fact]
    public void Reference_types_in_a_nullable_oblivious_context_are_optional()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            /// <summary>Countries.</summary>
            [HttpGet("api/countries")]
            [McpTool]
            public IActionResult Countries(string salesMode, int page) => Ok();
            """, nullable: "#nullable disable"));

        Assert.Equal(["page"], runner.Required(Tool));
        Assert.Equal("page=3", runner.Call(Tool, new Dictionary<string, object?> { ["page"] = 3 }).Query);
    }

    [Fact]
    public void Non_nullable_reference_types_in_a_nullable_enabled_context_stay_required()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            /// <summary>Countries.</summary>
            [HttpGet("api/countries")]
            [McpTool]
            public IActionResult Countries(string salesMode, string? countryCode) => Ok();
            """));

        Assert.Equal(["salesMode"], runner.Required(Tool));
    }

    [Fact]
    public void Required_and_BindRequired_keep_a_parameter_required()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            /// <summary>Countries.</summary>
            [HttpGet("api/countries")]
            [McpTool]
            public IActionResult Countries(
                [System.ComponentModel.DataAnnotations.Required] string? code,
                [BindRequired] int? year,
                int? month) => Ok();
            """));

        Assert.Equal(["code", "year"], runner.Required(Tool).OrderBy(x => x).ToArray());
    }

    [Fact]
    public void Optional_parameter_before_a_required_one_still_compiles()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            /// <summary>Countries.</summary>
            [HttpGet("api/countries")]
            [McpTool]
            public IActionResult Countries(int? year, int month, string? code = "GE") => Ok();
            """));

        Assert.Equal(["month"], runner.Required(Tool));
        Assert.Equal("month=4", runner.Call(Tool, new Dictionary<string, object?> { ["month"] = 4 }).Query);
    }

    [Fact]
    public void Nullable_body_is_optional_and_non_nullable_body_is_required()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            /// <summary>Countries.</summary>
            [HttpPost("api/countries")]
            [McpTool(AllowDestructive = true)]
            public IActionResult Countries([FromBody] Filter? filter) => Ok();

            /// <summary>Strict.</summary>
            [HttpPost("api/strict")]
            [McpTool(AllowDestructive = true)]
            public IActionResult Strict([FromBody] Filter filter) => Ok();
            """, nullable: "#nullable disable"));

        // A [FromBody] parameter in an oblivious context is required by MVC (empty body -> 400),
        // so only the explicitly nullable one is optional.
        Assert.Empty(runner.Required(Tool));
        Assert.Null(runner.Call(Tool).Body);
        Assert.Equal(["filter"], runner.Required("Demo.Generated.CatalogController_Strict_Tool"));
    }

    [Fact]
    public void Minimal_api_handler_parameters_follow_the_same_rules()
    {
        var runner = GeneratedToolRunner.Compile("""
            #nullable enable
            using McpIt;
            using Microsoft.AspNetCore.Builder;
            namespace Demo
            {
                public static class Handlers
                {
                    /// <summary>Lists things.</summary>
                    [McpTool]
                    public static string List(int page = 1, string? q = null, int? size = null) => "ok";
                }
                public class AppHost : IEndpointRouteBuilder
                {
                    public void Register(IEndpointRouteBuilder app) => app.MapGet("/things", Handlers.List);
                }
            }
            namespace Microsoft.AspNetCore.Builder
            {
                public interface IEndpointRouteBuilder { }
                public static class MinimalApiStubExtensions
                {
                    public static void MapGet<THandler>(this IEndpointRouteBuilder b, string p, THandler h) { }
                }
            }
            """);

        const string tool = "Demo.Generated.MinApi_Handlers_List_Tool";
        Assert.Empty(runner.Required(tool));
        Assert.Null(runner.Call(tool).Query);
        Assert.Equal("q=x", runner.Call(tool, new Dictionary<string, object?> { ["q"] = "x" }).Query);
    }
}
