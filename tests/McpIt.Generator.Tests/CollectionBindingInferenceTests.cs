using System.Text.RegularExpressions;

namespace McpIt.Generator.Tests;

/// <summary>
/// (#32) A parameter without a binding attribute is sent where the kind of endpoint binds it:
/// <list type="bullet">
/// <item>[ApiController] (class, base class or assembly): collections and objects are the JSON body
/// on every method (binding source inference).</item>
/// <item>A controller without [ApiController]: collections of simple values are query values and
/// an object's properties are flattened into query pairs; MVC never reads the body there.</item>
/// <item>Minimal APIs: an array of simple values is a query value on GET/DELETE and the body on
/// POST/PUT/PATCH; List&lt;T&gt; and objects are the body.</item>
/// </list>
/// The same matrix runs against real ASP.NET Core in McpIt.IntegrationTests/CollectionBindingTests.
/// </summary>
public class CollectionBindingInferenceTests
{
    private static readonly Guid G1 = Guid.Parse("3f25e3c4-0c1b-4d6e-9a51-7f1e2d3c3301");
    private static readonly Guid G2 = Guid.Parse("00000000-0000-0000-0000-000000000002");

    public enum Kind { ApiController, Controller, MethodGroup, Lambda }

    // Type name in the action/handler, argument value, query string it sends as a query value.
    private static (object Value, string Query) Sample(string type) => type switch
    {
        "int[]" or "int[]?" => (new[] { 1, 2 }, "ids=1&ids=2"),
        "List<int>" => (new List<int> { 1, 2 }, "ids=1&ids=2"),
        "IEnumerable<int>" => (new[] { 1, 2 }, "ids=1&ids=2"),
        "string[]" => (new[] { "a", "b" }, "ids=a&ids=b"),
        "Guid[]" => (new[] { G1, G2 }, $"ids={G1}&ids={G2}"),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    private static string Source(Kind kind, string verb, string parameter, string prelude = "") => kind switch
    {
        Kind.ApiController or Kind.Controller => $$"""
            #nullable enable
            using System;
            using System.Collections.Generic;
            using McpIt;
            using Microsoft.AspNetCore.Mvc;
            namespace Demo;
            {{prelude}}
            public class Filter { public string? Name { get; set; } public int Page { get; set; } }
            {{(kind == Kind.ApiController ? "[ApiController]" : "")}}
            public class OrdersController : ControllerBase
            {
                /// <summary>Finds orders.</summary>
                [Http{{Pascal(verb)}}("api/orders")]
                [McpTool(AllowDestructive = true)]
                public string Find({{parameter}}) => "ok";
            }
            """,
        Kind.MethodGroup => $$"""
            #nullable enable
            using System;
            using System.Collections.Generic;
            using McpIt;
            using Microsoft.AspNetCore.Builder;
            namespace Demo
            {
                public class Filter { public string? Name { get; set; } public int Page { get; set; } }
                public static class Handlers
                {
                    /// <summary>Finds orders.</summary>
                    [McpTool(AllowDestructive = true)]
                    public static string Find({{parameter}}) => "ok";
                }
                public class AppHost : IEndpointRouteBuilder
                {
                    public void Register(IEndpointRouteBuilder app) => app.Map{{Pascal(verb)}}("/api/orders", Handlers.Find);
                }
            }
            {{MinimalApiGeneratorTests.Stub}}
            """,
        _ => $$"""
            #nullable enable
            using System;
            using System.Collections.Generic;
            using McpIt;
            using Microsoft.AspNetCore.Builder;
            namespace Demo
            {
                public class Filter { public string? Name { get; set; } public int Page { get; set; } }
                public class AppHost : IEndpointRouteBuilder
                {
                    public void Register(IEndpointRouteBuilder app) =>
                        app.Map{{Pascal(verb)}}("/api/orders", [McpTool(AllowDestructive = true)] ({{parameter}}) => "ok");
                }
            }
            {{MinimalApiGeneratorTests.Stub}}
            """,
    };

    private static string Pascal(string verb) => verb[0] + verb.Substring(1).ToLowerInvariant();

    private static (GeneratedToolRunner Runner, string Tool) Compile(string source)
    {
        var runner = GeneratedToolRunner.Compile(source);
        var tool = Regex.Match(runner.Result.AllGeneratedSource, @"namespace (\S+);[\s\S]*?class (\w+_Tool)\b");
        Assert.True(tool.Success, runner.Result.AllGeneratedSource);
        return (runner, tool.Groups[1].Value + "." + tool.Groups[2].Value);
    }

    private static RecordedCall Call(Kind kind, string verb, string type)
    {
        var (runner, tool) = Compile(Source(kind, verb, type + " ids"));
        return runner.Call(tool, new() { ["ids"] = Sample(type).Value });
    }

    private static void AssertQuery(RecordedCall call, string type)
    {
        Assert.Equal(Sample(type).Query, call.Query);
        Assert.Null(call.Body);
    }

    private static void AssertBody(RecordedCall call, string type)
    {
        Assert.Null(call.Query);
        Assert.Equal(((System.Collections.IEnumerable)Sample(type).Value).Cast<object>(),
            ((System.Collections.IEnumerable)call.Body!).Cast<object>());
    }

    public static TheoryData<string, string> Types()
    {
        var data = new TheoryData<string, string>();
        foreach (var verb in new[] { "GET", "POST" })
        foreach (var type in new[] { "int[]", "List<int>", "IEnumerable<int>", "string[]", "Guid[]", "int[]?" })
            data.Add(verb, type);
        return data;
    }

    [Theory]
    [MemberData(nameof(Types))]
    public void ApiController_sends_every_collection_as_the_body(string verb, string type)
    {
        var call = Call(Kind.ApiController, verb, type);
        Assert.Equal(verb, call.Method);
        AssertBody(call, type);
    }

    [Theory]
    [MemberData(nameof(Types))]
    public void Plain_controller_sends_every_simple_collection_as_query_values(string verb, string type)
    {
        var call = Call(Kind.Controller, verb, type);
        Assert.Equal(verb, call.Method);
        AssertQuery(call, type);
    }

    [Theory]
    [InlineData(Kind.MethodGroup, "GET", "int[]", false)]
    [InlineData(Kind.MethodGroup, "GET", "string[]", false)]
    [InlineData(Kind.MethodGroup, "GET", "Guid[]", false)]
    [InlineData(Kind.MethodGroup, "GET", "int[]?", false)]
    [InlineData(Kind.MethodGroup, "DELETE", "int[]", false)]
    [InlineData(Kind.MethodGroup, "POST", "int[]", true)]
    [InlineData(Kind.MethodGroup, "POST", "List<int>", true)]
    [InlineData(Kind.MethodGroup, "POST", "string[]", true)]
    [InlineData(Kind.MethodGroup, "POST", "Guid[]", true)]
    [InlineData(Kind.MethodGroup, "POST", "int[]?", true)]
    [InlineData(Kind.MethodGroup, "PUT", "int[]", true)]
    [InlineData(Kind.Lambda, "GET", "int[]", false)]
    [InlineData(Kind.Lambda, "GET", "string[]", false)]
    [InlineData(Kind.Lambda, "GET", "Guid[]", false)]
    [InlineData(Kind.Lambda, "GET", "int[]?", false)]
    [InlineData(Kind.Lambda, "POST", "int[]", true)]
    [InlineData(Kind.Lambda, "POST", "List<int>", true)]
    [InlineData(Kind.Lambda, "POST", "string[]", true)]
    [InlineData(Kind.Lambda, "POST", "Guid[]", true)]
    [InlineData(Kind.Lambda, "POST", "int[]?", true)]
    public void Minimal_api_sends_arrays_as_query_on_get_and_delete_and_as_the_body_otherwise(
        Kind kind, string verb, string type, bool body)
    {
        var call = Call(kind, verb, type);
        Assert.Equal(verb, call.Method);
        if (body) AssertBody(call, type);
        else AssertQuery(call, type);
    }

    [Fact]
    public void Lambda_through_a_delegate_typed_map_overload_follows_the_minimal_api_rule()
    {
        // The real Map* overloads take System.Delegate; the generator builds those lambdas from syntax.
        const string source = """
            #nullable enable
            using McpIt;
            using Microsoft.AspNetCore.Builder;
            namespace Demo
            {
                public class AppHost
                {
                    public void Register(object app)
                    {
                        app.MapGet("/api/orders", [McpTool] (int[] ids) => "ok");
                        app.MapPost("/api/orders", [McpTool(AllowDestructive = true)] (int[] ids) => "ok");
                    }
                }
            }
            namespace Microsoft.AspNetCore.Builder
            {
                public static class DelegateMaps
                {
                    public static object MapGet(this object app, string route, System.Delegate handler) => app;
                    public static object MapPost(this object app, string route, System.Delegate handler) => app;
                }
            }
            """;
        var runner = GeneratedToolRunner.Compile(source);
        var tools = Regex.Matches(runner.Result.AllGeneratedSource, @"class (MinApi_(GET|POST)_\w+_Tool)\b")
            .Select(m => (Name: "Demo.Generated." + m.Groups[1].Value, Verb: m.Groups[2].Value)).ToArray();
        Assert.Equal(2, tools.Length);

        var get = runner.Call(tools.Single(t => t.Verb == "GET").Name, new() { ["ids"] = new[] { 1, 2 } });
        Assert.Equal("ids=1&ids=2", get.Query);
        Assert.Null(get.Body);

        var post = runner.Call(tools.Single(t => t.Verb == "POST").Name, new() { ["ids"] = new[] { 1, 2 } });
        Assert.Null(post.Query);
        Assert.Equal(new[] { 1, 2 }, Assert.IsType<int[]>(post.Body));
    }

    [Theory]
    [InlineData(Kind.MethodGroup, "GET")]
    [InlineData(Kind.MethodGroup, "POST")]
    [InlineData(Kind.Lambda, "GET")]
    [InlineData(Kind.Lambda, "POST")]
    public void Minimal_api_enumerable_interface_stays_a_query_value(Kind kind, string verb)
    {
        // RequestDelegateFactory resolves an IEnumerable<T> parameter from DI (IsService is true
        // for IEnumerable<>), so no request binds it; McpIt keeps sending it as before.
        AssertQuery(Call(kind, verb, "IEnumerable<int>"), "IEnumerable<int>");
    }

    [Theory]
    [InlineData(Kind.ApiController)]
    [InlineData(Kind.Controller)]
    [InlineData(Kind.MethodGroup)]
    public void Enumerable_parameter_is_a_tool_argument_not_a_DI_service(Kind kind)
    {
        // The MCP SDK binds a parameter DI calls a service (every IEnumerable<T>) from DI and leaves
        // it out of the schema; the generated tool takes a T[] instead.
        var (runner, tool) = Compile(Source(kind, "GET", "IEnumerable<int> ids"));
        Assert.Contains("global::System.Int32[] ids", runner.Result.AllGeneratedSource);
        Assert.True(runner.Schema(tool).GetProperty("properties").TryGetProperty("ids", out _));
        Assert.Contains("ids", runner.Required(tool));
    }

    // ------------------------------------------------------------------ objects

    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    public void Plain_controller_object_is_flattened_into_query_pairs(string verb)
    {
        var (runner, tool) = Compile(Source(Kind.Controller, verb, "Filter filter"));
        Assert.DoesNotContain("-> ParameterSource.Body", runner.Result.AllGeneratedSource);
        Assert.DoesNotContain("filter", runner.Required(tool));

        var call = runner.Call(tool, new() { ["filter"] = runner.Create("Demo.Filter", new() { ["Name"] = "x", ["Page"] = 3 }) });
        Assert.Equal("Name=x&Page=3", call.Query);
        Assert.Null(call.Body);
    }

    [Theory]
    [InlineData(Kind.ApiController, "GET")]
    [InlineData(Kind.ApiController, "POST")]
    [InlineData(Kind.MethodGroup, "POST")]
    [InlineData(Kind.Lambda, "POST")]
    public void Api_controller_and_minimal_api_object_stays_the_body(Kind kind, string verb)
    {
        var (runner, tool) = Compile(Source(kind, verb, "Filter filter"));
        var filter = runner.Create("Demo.Filter", new() { ["Name"] = "x", ["Page"] = 3 });
        var call = runner.Call(tool, new() { ["filter"] = filter });
        Assert.Null(call.Query);
        Assert.Same(filter, call.Body);
    }

    // ------------------------------------------------------------------ explicit attributes win

    [Theory]
    [InlineData(Kind.ApiController)]
    [InlineData(Kind.Controller)]
    [InlineData(Kind.MethodGroup)]
    public void From_query_and_from_body_still_win(Kind kind)
    {
        var (runner, tool) = Compile(Source(kind, "POST", "[Microsoft.AspNetCore.Mvc.FromQuery] int[] ids"));
        AssertQuery(runner.Call(tool, new() { ["ids"] = new[] { 1, 2 } }), "int[]");

        (runner, tool) = Compile(Source(kind, "GET", "[Microsoft.AspNetCore.Mvc.FromBody] List<int> ids"));
        AssertBody(runner.Call(tool, new() { ["ids"] = new List<int> { 1, 2 } }), "List<int>");
    }

    // ------------------------------------------------------------------ where [ApiController] is

    [Theory]
    [InlineData("[assembly: ApiController]", "")]
    [InlineData("[ApiController] public abstract class ApiBase : ControllerBase { }", " : ApiBase")]
    [InlineData("public class MyApiAttribute : ApiControllerAttribute { }", "")]
    public void Api_controller_attribute_counts_on_the_assembly_a_base_class_or_as_a_subclass(string prelude, string baseClass)
    {
        var attribute = prelude.Contains("MyApi") ? "[MyApi]" : "";
        var source = $$"""
            using System.Collections.Generic;
            using McpIt;
            using Microsoft.AspNetCore.Mvc;
            {{(prelude.StartsWith("[assembly") ? prelude : "")}}
            namespace Demo;
            {{(prelude.StartsWith("[assembly") ? "" : prelude)}}
            {{attribute}}
            public class OrdersController {{(baseClass.Length > 0 ? baseClass : ": ControllerBase")}}
            {
                /// <summary>Finds orders.</summary>
                [HttpGet("api/orders")]
                [McpTool]
                public string Find(int[] ids) => "ok";
            }
            """;
        var (runner, tool) = Compile(source);
        AssertBody(runner.Call(tool, new() { ["ids"] = new[] { 1, 2 } }), "int[]");
    }
}
