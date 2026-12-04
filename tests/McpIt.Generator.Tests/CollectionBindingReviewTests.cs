using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace McpIt.Generator.Tests;

/// <summary>
/// Regression tests for the #32 review: DI and HTTP-context parameters are never sent, an explicit
/// [FromBody] is always the body, one-string (TryParse / TypeConverter) types and StringValues are
/// query values, minimal-API IEnumerable&lt;T&gt; stays out of the tool, the manifest agrees with
/// 1.8.0 for minimal-API arrays, MCPGEN007/MCPGEN008 fire only where they should, flattening skips
/// collections of objects and a non-inherited IApiBehaviorMetadata on a base class does not count.
/// </summary>
public class CollectionBindingReviewTests
{
    private const string Types = """
        public class Dto { public string? Name { get; set; } }
        public interface ISvc { string Hello(); }
        public interface IOptions<T> { T Value { get; } }
        public class MyOpts { public string? ConnectionString { get; set; } }
        public class Svc { }
        public class Tp
        {
            public string V { get; set; } = "";
            public static bool TryParse(string? s, out Tp result) { result = new Tp { V = s ?? "" }; return true; }
            public override string ToString() => V;
        }
        public readonly record struct OrderId(int Value)
        {
            public static bool TryParse(string? s, out OrderId id) { var ok = int.TryParse(s, out var v); id = new OrderId(v); return ok; }
            public override string ToString() => Value.ToString();
        }
        public class ConvConverter : System.ComponentModel.TypeConverter { }
        [System.ComponentModel.TypeConverter(typeof(ConvConverter))]
        public class Conv { public string? V { get; set; } public override string ToString() => V ?? ""; }
        public class Item { public string? Name { get; set; } }
        public class Nested
        {
            public string? Name { get; set; }
            public System.Collections.Generic.List<int>? Tags { get; set; }
            public System.Collections.Generic.List<Item>? Items { get; set; }
        }
        """;

    private static string Controller(string attribute, string actions) => $$"""
        #nullable enable
        using System;
        using System.Collections.Generic;
        using McpIt;
        using Microsoft.AspNetCore.Mvc;
        namespace Demo;
        {{Types}}
        {{attribute}}
        public class OrdersController : ControllerBase
        {
            {{actions}}
        }
        """;

    private static string Minimal(string handlers, string maps) => $$"""
        #nullable enable
        using System;
        using System.Collections.Generic;
        using McpIt;
        using Microsoft.AspNetCore.Builder;
        namespace Demo
        {
            {{Types}}
            public static class Handlers
            {
                {{handlers.Replace("</summary> ", "</summary>\n")}}
            }
            public class AppHost : IEndpointRouteBuilder
            {
                public void Register(IEndpointRouteBuilder app)
                {
                    {{maps}}
                }
            }
        }
        {{MinimalApiGeneratorTests.Stub}}
        """;

    private static string Tool(GeneratedToolRunner runner, string method)
    {
        var m = Regex.Match(runner.Result.AllGeneratedSource, @"namespace (\S+);[\s\S]*?class (\w*_" + method + @"_Tool)\b");
        Assert.True(m.Success, runner.Result.AllGeneratedSource);
        return m.Groups[1].Value + "." + m.Groups[2].Value;
    }

    private static string[] Properties(GeneratedToolRunner runner, string tool) =>
        runner.Schema(tool).GetProperty("properties").EnumerateObject().Select(p => p.Name).ToArray();

    // ------------------------------------------------------------------ 1: DI / context parameters

    [Theory]
    [InlineData("[HttpPost(\"a\")] [McpTool(AllowDestructive = true)] public string P(ISvc svc, Dto dto) => \"\";")]
    [InlineData("[HttpPost(\"a\")] [McpTool(AllowDestructive = true)] public string P(Dto dto, ISvc svc) => \"\";")]
    [InlineData("[HttpPost(\"a\")] [McpTool(AllowDestructive = true)] public string P(ISvc svc, [FromBody] Dto dto) => \"\";")]
    [InlineData("[HttpPost(\"a\")] [McpTool(AllowDestructive = true)] public string P([FromServices] Svc svc, Dto dto) => \"\";")]
    public void Service_parameter_never_displaces_the_body(string action)
    {
        var runner = GeneratedToolRunner.Compile(Controller("[ApiController]", "/// <summary>Creates an order.</summary>\n" + action));
        var tool = Tool(runner, "P");
        Assert.Equal(["dto"], Properties(runner, tool));
        var dto = runner.Create("Demo.Dto", new() { ["Name"] = "n" });
        var call = runner.Call(tool, new() { ["dto"] = dto });
        Assert.Same(dto, call.Body);
        Assert.Null(call.Query);
    }

    [Theory]
    [InlineData("IOptions<MyOpts> opts")]
    [InlineData("ISvc svc")]
    [InlineData("System.Security.Claims.ClaimsPrincipal user")]
    [InlineData("Microsoft.AspNetCore.Http.HttpContext context")]
    [InlineData("Microsoft.AspNetCore.Http.IHttpContextAccessor accessor")]
    [InlineData("System.IServiceProvider services")]
    [InlineData("[FromServices] Svc svc")]
    public void Service_and_context_parameters_are_not_tool_arguments_and_nothing_is_sent(string parameter)
    {
        foreach (var attribute in new[] { "[ApiController]", "" })
        {
            var runner = GeneratedToolRunner.Compile(Controller(attribute, $$"""
                /// <summary>Gets an order.</summary>
                [HttpGet("a")] [McpTool] public string G(int x, {{parameter}}) => "";
                """));
            var tool = Tool(runner, "G");
            Assert.Equal(["x"], Properties(runner, tool));
            var call = runner.Call(tool, new() { ["x"] = 1 });
            Assert.Equal("x=1", call.Query);
            Assert.Null(call.Body);
            Assert.DoesNotContain(runner.Result.Diagnostics, d => d.Id == "MCPGEN008");
            var name = parameter.Split(' ').Last();
            Assert.DoesNotContain(runner.Result.Diagnostics, d => d.Id == "MCPGEN005" && d.GetMessage().Contains(name));
        }
    }

    [Fact]
    public void Explicit_from_body_wins_over_an_inferred_body()
    {
        var runner = GeneratedToolRunner.Compile(Controller("[ApiController]", """
            /// <summary>Creates an order.</summary>
            [HttpPost("a")] [McpTool(AllowDestructive = true)] public string P(Dto inferred, [FromBody] Dto dto) => "";
            """));
        var tool = Tool(runner, "P");
        var dto = runner.Create("Demo.Dto", new() { ["Name"] = "n" });
        Assert.Same(dto, runner.Call(tool, new() { ["inferred"] = null, ["dto"] = dto }).Body);
    }

    // ------------------------------------------------------------------ 2: one-string types

    [Theory]
    [InlineData("GET", "OrderId[] ids", "ids", "ids=1&ids=2")]
    [InlineData("DELETE", "OrderId[] ids", "ids", "ids=1&ids=2")]
    [InlineData("GET", "Tp v", "v", "v=a")]
    [InlineData("POST", "Tp v", "v", "v=a")]
    [InlineData("GET", "Microsoft.Extensions.Primitives.StringValues ids", "ids", "ids=a&ids=b")]
    public void Minimal_api_try_parse_types_and_string_values_are_query_values(string verb, string parameter, string name, string query)
    {
        var pascal = verb[0] + verb.Substring(1).ToLowerInvariant();
        var runner = GeneratedToolRunner.Compile(Minimal(
            $$"""/// <summary>Finds orders.</summary> [McpTool(AllowDestructive = true)] public static string Find({{parameter}}) => "";""",
            $$"""app.Map{{pascal}}("/orders", Handlers.Find);"""));
        var tool = Tool(runner, "Find");
        object value = name == "v" ? runner.Create("Demo.Tp", new() { ["V"] = "a" })
            : parameter.StartsWith("OrderId") ? IdArray(runner)
            : new Microsoft.Extensions.Primitives.StringValues(["a", "b"]);
        var call = runner.Call(tool, new() { [name] = value });
        Assert.Equal(query, call.Query);
        Assert.Null(call.Body);
        Assert.DoesNotContain(runner.Result.Diagnostics, d => d.Id == "MCPGEN008");
    }

    private static object IdArray(GeneratedToolRunner runner)
    {
        var type = runner.InvokeMethod(Tool(runner, "Find")).GetParameters().Single(p => p.Name == "ids").ParameterType;
        var element = type.GetElementType()!;
        var array = Array.CreateInstance(element, 2);
        array.SetValue(Activator.CreateInstance(element, 1), 0);
        array.SetValue(Activator.CreateInstance(element, 2), 1);
        return array;
    }

    [Theory]
    [InlineData("[ApiController]", "Conv v")]
    [InlineData("[ApiController]", "Tp v")]
    [InlineData("", "Conv v")]
    [InlineData("", "Tp v")]
    public void Controller_type_converter_and_try_parse_types_are_query_values(string attribute, string parameter)
    {
        var runner = GeneratedToolRunner.Compile(Controller(attribute, $$"""
            /// <summary>Gets an order.</summary>
            [HttpGet("a")] [McpTool] public string G({{parameter}}) => "";
            """));
        var tool = Tool(runner, "G");
        var type = parameter.StartsWith("Conv") ? "Demo.Conv" : "Demo.Tp";
        var call = runner.Call(tool, new() { ["v"] = runner.Create(type, new() { ["V"] = "a" }) });
        Assert.Equal("v=a", call.Query);
        Assert.Null(call.Body);
        Assert.DoesNotContain(runner.Result.Diagnostics, d => d.Id == "MCPGEN008");
    }

    // ------------------------------------------------------------------ 3: minimal-API IEnumerable<T>

    [Theory]
    [InlineData("Get")]
    [InlineData("Post")]
    public void Minimal_api_enumerable_comes_from_DI_and_is_not_a_tool_argument(string verb)
    {
        var runner = GeneratedToolRunner.Compile(Minimal(
            """/// <summary>Finds orders.</summary> [McpTool(AllowDestructive = true)] public static string Find(int page, IEnumerable<int> ids) => "";""",
            $$"""app.Map{{verb}}("/orders", Handlers.Find);"""));
        var tool = Tool(runner, "Find");
        Assert.Equal(["page"], Properties(runner, tool));
        Assert.Equal("page=2", runner.Call(tool, new() { ["page"] = 2 }).Query);
    }

    // ------------------------------------------------------------------ 4: manifest

    [Theory]
    [InlineData("[McpToolBody(typeof(Dto))] ")]
    [InlineData("")]
    public void Manifest_of_a_minimal_api_array_handler_is_unchanged_from_1_8_0(string toolBody)
    {
        // 1.8.0 sent every array as a query value; its fingerprint equals the [FromQuery] form's.
        string Source(string parameter) => Minimal(
            $$"""/// <summary>Finds orders by id.</summary> [McpTool] {{toolBody}}public static string Find({{parameter}}) => "";""",
            """app.MapGet("/orders", Handlers.Find);""");
        var inferred = ManifestGeneratorTests.RunManifest(Source("int[] ids")).AllGeneratedSource;
        var explicitQuery = ManifestGeneratorTests.RunManifest(Source("[Microsoft.AspNetCore.Mvc.FromQuery] int[] ids")).AllGeneratedSource;
        Assert.Equal(ManifestGeneratorTests.ExtractAggregateHash(explicitQuery), ManifestGeneratorTests.ExtractAggregateHash(inferred));

        // And the tool agrees: ids in the query, [McpToolBody] used.
        var runner = GeneratedToolRunner.Compile(Source("int[] ids"));
        var expected = toolBody.Length > 0 ? new[] { "ids", "body" } : new[] { "ids" };
        Assert.Equal(expected, Properties(runner, Tool(runner, "Find")));
    }

    // ------------------------------------------------------------------ 5: MCPGEN008 text

    [Fact]
    public void MCPGEN008_text_depends_on_the_endpoint_kind()
    {
        var api = GeneratorTestHarness.Run(Controller("[ApiController]", """
            /// <summary>Finds orders by id.</summary>
            [HttpGet("a")] [McpTool] public string G(int[] ids) => "";
            """));
        var apiMessage = Assert.Single(api.Diagnostics, d => d.Id == "MCPGEN008").GetMessage();
        Assert.Contains("[ApiController] infers [FromBody]", apiMessage);
        Assert.DoesNotContain("minimal", apiMessage);

        var minimal = GeneratorTestHarness.Run(Minimal(
            """/// <summary>Finds orders by id.</summary> [McpTool] public static string Find(List<int> ids) => "";""",
            """app.MapGet("/orders", Handlers.Find);"""));
        var minimalMessage = Assert.Single(minimal.Diagnostics, d => d.Id == "MCPGEN008").GetMessage();
        Assert.Contains("minimal-API handler", minimalMessage);
        Assert.Contains("when it builds the endpoint", minimalMessage);
    }

    // ------------------------------------------------------------------ nits

    [Fact]
    public void No_MCPGEN007_for_a_plain_controller_post_whose_object_goes_to_the_query()
    {
        var result = GeneratorTestHarness.Run(Controller("", """
            /// <summary>Creates an order.</summary>
            [HttpPost("a")] [McpTool(AllowDestructive = true)] public string P(Dto dto) => "";
            """));
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "MCPGEN007");
    }

    [Fact]
    public void Flattening_skips_collections_of_objects_and_repeats_simple_collections()
    {
        var runner = GeneratedToolRunner.Compile(Controller("", """
            /// <summary>Finds orders.</summary>
            [HttpGet("a")] [McpTool] public string G(Nested n) => "";
            """));
        Assert.DoesNotContain("Capacity", runner.Result.AllGeneratedSource);
        var nested = runner.Create("Demo.Nested", new() { ["Name"] = "x", ["Tags"] = new List<int> { 1, 2 } });
        Assert.Equal("Name=x&Tags=1&Tags=2", runner.Call(Tool(runner, "G"), new() { ["n"] = nested }).Query);
    }

    [Fact]
    public void Non_inherited_api_behavior_attribute_on_a_base_class_does_not_make_an_api_controller()
    {
        var runner = GeneratedToolRunner.Compile($$"""
            using McpIt;
            using Microsoft.AspNetCore.Mvc;
            namespace Demo;
            [System.AttributeUsage(System.AttributeTargets.Class, Inherited = false)]
            public class NonInheritedApiAttribute : System.Attribute, Microsoft.AspNetCore.Mvc.Infrastructure.IApiBehaviorMetadata { }
            [NonInheritedApi] public abstract class NiBase : ControllerBase { }
            public class OrdersController : NiBase
            {
                /// <summary>Finds orders by id.</summary>
                [HttpGet("a")] [McpTool] public string G(int[] ids) => "";
            }
            """);
        var call = runner.Call(Tool(runner, "G"), new() { ["ids"] = new[] { 1, 2 } });
        Assert.Equal("ids=1&ids=2", call.Query);
        Assert.Null(call.Body);
    }
}
