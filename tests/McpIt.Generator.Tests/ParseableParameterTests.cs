using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace McpIt.Generator.Tests;

/// <summary>
/// (#33) Types bound from one string by their own parser are string tool arguments sent verbatim:
/// a static TryParse (declared or inherited), IParsable&lt;T&gt; (also explicit, also through
/// ISpanParsable&lt;T&gt;) and, on controllers, a TypeConverter. Also the smaller gaps of #33:
/// [ModelBinder] interfaces, [FromBody] next to a plain-controller collection of objects, minimal-API
/// service classes, and MCPGEN007/MCPGEN008 where the endpoint could not use the hint.
/// </summary>
public class ParseableParameterTests
{
    private const string Types = """
        public record RecId(int Value)
        {
            public static bool TryParse(string? s, out RecId id) { var ok = int.TryParse(s, out var v); id = new RecId(v); return ok; }
        }
        public readonly record struct ExplId(int Value) : System.IParsable<ExplId>
        {
            static ExplId System.IParsable<ExplId>.Parse(string s, System.IFormatProvider? p) => new(int.Parse(s));
            static bool System.IParsable<ExplId>.TryParse(string? s, System.IFormatProvider? p, out ExplId r) { var ok = int.TryParse(s, out var v); r = new(v); return ok; }
        }
        public readonly record struct SpanId(int Value) : System.ISpanParsable<SpanId>
        {
            static SpanId System.IParsable<SpanId>.Parse(string s, System.IFormatProvider? p) => new(int.Parse(s));
            static bool System.IParsable<SpanId>.TryParse(string? s, System.IFormatProvider? p, out SpanId r) { var ok = int.TryParse(s, out var v); r = new(v); return ok; }
            static SpanId System.ISpanParsable<SpanId>.Parse(System.ReadOnlySpan<char> s, System.IFormatProvider? p) => new(int.Parse(s));
            static bool System.ISpanParsable<SpanId>.TryParse(System.ReadOnlySpan<char> s, System.IFormatProvider? p, out SpanId r) { var ok = int.TryParse(s, out var v); r = new(v); return ok; }
        }
        public class TpBase
        {
            public string V { get; set; } = "";
            public static bool TryParse(string? s, out TpBase r) { r = new TpBase { V = s ?? "" }; return true; }
        }
        public class TpDerived : TpBase { }
        public class TpBase3
        {
            public string V { get; set; } = "";
            public static bool TryParse(string? s, System.IFormatProvider? p, out TpBase3 r) { r = new TpBase3 { V = s ?? "" }; return true; }
        }
        public class TpDerived3 : TpBase3 { }
        public abstract class IdBase<T> where T : IdBase<T>, new()
        {
            public int Value { get; set; }
            public static bool TryParse(string? s, out T r) { r = new T { Value = int.TryParse(s, out var v) ? v : -1 }; return true; }
        }
        public class CrtpId : IdBase<CrtpId> { }
        public class InstTp
        {
            public string? V { get; set; }
            public bool TryParse(string s, out InstTp r) { r = this; return true; }
        }
        public class WrongTp
        {
            public string? V { get; set; }
            public static bool TryParse(string s, int extra, out WrongTp r) { r = new WrongTp(); return true; }
        }
        public class ConvConverter : System.ComponentModel.TypeConverter { }
        [System.ComponentModel.TypeConverter(typeof(ConvConverter))]
        public class Conv { public string? V { get; set; } }
        public class Filter
        {
            public RecId? Id { get; set; }
            public string? Q { get; set; }
            public ExplId Ex { get; set; }
            public int Page { get; set; } = 7;
            public Inner? Inner { get; set; }
            public System.Collections.Generic.List<RecId>? Ids { get; set; }
        }
        public class Inner { public RecId? Ref { get; set; } public string? City { get; set; } }
        public record Args(RecId Id, string? Q);
        public interface IPaging { int Page { get; } }
        public class PagingBinder : Microsoft.AspNetCore.Mvc.ModelBinding.IModelBinder
        {
            public System.Threading.Tasks.Task BindModelAsync(Microsoft.AspNetCore.Mvc.ModelBinding.ModelBindingContext c) => System.Threading.Tasks.Task.CompletedTask;
        }
        public class Item { public string? Name { get; set; } }
        public class Dto { public string? Name { get; set; } }
        public class Clock { public string Now() => ""; }
        public class Holder { public Holder(Clock clock) { } public Clock? Self => null; }
        public class ImmutableDto { public ImmutableDto(string name) { Name = name; } public string Name { get; } }
        public class FormModel
        {
            public RecId? Id { get; set; }
            public string? Note { get; set; }
            public FormInner? Inner { get; set; }
            public System.Collections.Generic.List<RecId>? Ids { get; set; }
            public System.Collections.Generic.List<FormRow>? Rows { get; set; }
        }
        public class FormInner { public RecId? Ref { get; set; } }
        public class FormRow { public RecId? Rid { get; set; } public string? N { get; set; } }
        public class BaType
        {
            public int V { get; private init; }
            public static System.Threading.Tasks.ValueTask<BaType?> BindAsync(Microsoft.AspNetCore.Http.HttpContext c) => default;
        }
        public class BothType
        {
            public int V { get; set; }
            public static bool TryParse(string? s, out BothType r) { r = new BothType(); return true; }
            public static System.Threading.Tasks.ValueTask<BothType?> BindAsync(Microsoft.AspNetCore.Http.HttpContext c, System.Reflection.ParameterInfo p) => default;
        }
        public class BindableType : Microsoft.AspNetCore.Http.IBindableFromHttpContext<BindableType>
        {
            public int V { get; set; }
            public static System.Threading.Tasks.ValueTask<BindableType?> BindAsync(Microsoft.AspNetCore.Http.HttpContext c, System.Reflection.ParameterInfo p) => default;
        }
        """;

    internal static string Controller(string attribute, string actions) => $$"""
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

    internal static string Minimal(string handlers, string maps) => $$"""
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
                {{handlers}}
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

    private static string SchemaType(GeneratedToolRunner runner, string tool, string name)
    {
        var type = runner.Schema(tool).GetProperty("properties").GetProperty(name).GetProperty("type");
        return type.ValueKind == System.Text.Json.JsonValueKind.Array
            ? string.Join(",", type.EnumerateArray().Select(t => t.GetString()))
            : type.GetString()!;
    }

    private static ParameterInfo Parameter(GeneratedToolRunner runner, string tool, string name) =>
        runner.InvokeMethod(tool).GetParameters().Single(p => p.Name == name);

    // ------------------------------------------------------------------ 1: string arguments

    [Theory]
    [InlineData("[ApiController]", "[HttpGet(\"a\")]", "RecId id", "a", "id=5")]
    [InlineData("[ApiController]", "[HttpGet(\"a\")]", "[FromQuery] RecId id", "a", "id=5")]
    [InlineData("[ApiController]", "[HttpGet(\"a\")]", "[FromQuery(Name = \"key\")] RecId id", "a", "key=5")]
    [InlineData("[ApiController]", "[HttpGet(\"a/{id}\")]", "RecId id", "a/5", null)]
    [InlineData("[ApiController]", "[HttpGet(\"a/{id}\")]", "[FromRoute] RecId id", "a/5", null)]
    [InlineData("[ApiController]", "[HttpGet(\"a\")]", "ExplId id", "a", "id=5")]
    [InlineData("[ApiController]", "[HttpGet(\"a\")]", "SpanId id", "a", "id=5")]
    [InlineData("[ApiController]", "[HttpGet(\"a\")]", "CrtpId id", "a", "id=5")]
    [InlineData("[ApiController]", "[HttpGet(\"a\")]", "TpDerived id", "a", "id=5")]
    [InlineData("[ApiController]", "[HttpGet(\"a\")]", "TpDerived3 id", "a", "id=5")]
    [InlineData("[ApiController]", "[HttpGet(\"a\")]", "Conv id", "a", "id=5")]
    [InlineData("[ApiController]", "[HttpPost(\"a\")]", "RecId id", "a", "id=5")]
    [InlineData("", "[HttpGet(\"a\")]", "RecId id", "a", "id=5")]
    [InlineData("", "[HttpGet(\"a/{id}\")]", "RecId id", "a/5", null)]
    [InlineData("", "[HttpGet(\"a\")]", "ExplId id", "a", "id=5")]
    [InlineData("", "[HttpGet(\"a\")]", "TpDerived id", "a", "id=5")]
    [InlineData("", "[HttpGet(\"a\")]", "Conv id", "a", "id=5")]
    [InlineData("", "[HttpPost(\"a\")]", "RecId id", "a", "id=5")]
    public void Controller_parseable_value_is_a_string_sent_verbatim(
        string attribute, string verb, string parameter, string path, string? query)
    {
        var runner = GeneratedToolRunner.Compile(Controller(attribute, $$"""
            /// <summary>Gets an order.</summary>
            {{verb}} [McpTool(AllowDestructive = true)] public string G({{parameter}}) => "";
            """));
        var tool = Tool(runner, "G");
        Assert.Equal(typeof(string), Parameter(runner, tool, "id").ParameterType);
        Assert.Equal("string", SchemaType(runner, tool, "id"));
        var call = runner.Call(tool, new() { ["id"] = "5" });
        Assert.Equal(path, call.Path);
        Assert.Equal(query, call.Query);
        Assert.Null(call.Body);
        // MCPGEN007 still fires on a controller POST: an action can read Request.Body itself.
        Assert.DoesNotContain(runner.Result.Diagnostics, d => d.Id == "MCPGEN008");
    }

    [Theory]
    [InlineData("Get", "RecId id", "id=5")]
    [InlineData("Delete", "RecId id", "id=5")]
    [InlineData("Post", "RecId id", "id=5")]
    [InlineData("Get", "ExplId id", "id=5")]
    [InlineData("Get", "SpanId id", "id=5")]
    [InlineData("Get", "CrtpId id", "id=5")]
    [InlineData("Get", "TpDerived id", "id=5")]
    public void Minimal_api_parseable_value_is_a_string_sent_verbatim(string verb, string parameter, string query)
    {
        var runner = GeneratedToolRunner.Compile(Minimal(
            $$"""
            /// <summary>Finds an order.</summary>
            [McpTool(AllowDestructive = true)] public static string Find({{parameter}}) => "";
            """,
            $$"""app.Map{{verb}}("/orders", Handlers.Find);"""));
        var tool = Tool(runner, "Find");
        Assert.Equal("string", SchemaType(runner, tool, "id"));
        var call = runner.Call(tool, new() { ["id"] = "5" });
        Assert.Equal(query, call.Query);
        Assert.Null(call.Body);
        // Sending no body is right: the handler cannot read one.
        Assert.DoesNotContain(runner.Result.Diagnostics, d => d.Id is "MCPGEN007" or "MCPGEN008");
    }

    [Fact]
    public void Minimal_api_lambda_route_value_is_a_string_checked_for_dot_segments()
    {
        var runner = GeneratedToolRunner.Compile(Minimal("",
            """app.MapGet("/orders/{id}", [McpTool(Name = "byId")] [System.ComponentModel.Description("Gets an order.")] (RecId id) => "");"""));
        var m = Regex.Match(runner.Result.AllGeneratedSource,
            @"namespace (\S+);[\s\S]*?class (\w+)\s*\{\s*\[global::ModelContextProtocol\.Server\.McpServerTool\(Name = ""byId""");
        Assert.True(m.Success, runner.Result.AllGeneratedSource);
        var tool = m.Groups[1].Value + "." + m.Groups[2].Value;
        Assert.Equal("string", SchemaType(runner, tool, "id"));
        Assert.Equal("/orders/5%2F6", runner.Call(tool, new() { ["id"] = "5/6" }).Path);
        var ex = Assert.Throws<TargetInvocationException>(() => runner.Call(tool, new() { ["id"] = ".." }));
        Assert.IsType<ModelContextProtocol.McpException>(ex.InnerException);
    }

    [Theory]
    [InlineData("[ApiController]", "[FromQuery] RecId[] ids")]
    [InlineData("[ApiController]", "[FromQuery] List<RecId> ids")]
    [InlineData("[ApiController]", "[FromQuery] IEnumerable<ExplId> ids")]
    [InlineData("", "RecId[] ids")]
    [InlineData("", "List<RecId> ids")]
    [InlineData("", "IEnumerable<RecId> ids")]
    public void Controller_collection_of_parseable_values_is_a_string_array(string attribute, string parameter)
    {
        var runner = GeneratedToolRunner.Compile(Controller(attribute, $$"""
            /// <summary>Finds orders.</summary>
            [HttpGet("a")] [McpTool] public string G({{parameter}}) => "";
            """));
        var tool = Tool(runner, "G");
        Assert.Equal(typeof(string[]), Parameter(runner, tool, "ids").ParameterType);
        Assert.Equal("ids=1&ids=2", runner.Call(tool, new() { ["ids"] = new[] { "1", "2" } }).Query);
    }

    [Fact]
    public void Api_controller_unattributed_array_of_parseable_values_stays_the_body()
    {
        // [ApiController] infers [FromBody] for arrays (#32): the JSON body keeps the declared type.
        var runner = GeneratedToolRunner.Compile(Controller("[ApiController]", """
            /// <summary>Finds orders.</summary>
            [HttpPost("a")] [McpTool(AllowDestructive = true)] public string P(RecId[] ids) => "";
            """));
        var tool = Tool(runner, "P");
        Assert.NotEqual(typeof(string[]), Parameter(runner, tool, "ids").ParameterType);
    }

    [Theory]
    [InlineData("Get", "RecId[] ids", true)]
    [InlineData("Delete", "ExplId[] ids", true)]
    [InlineData("Post", "RecId[] ids", false)]
    public void Minimal_api_array_of_parseable_values(string verb, string parameter, bool query)
    {
        var runner = GeneratedToolRunner.Compile(Minimal(
            $$"""
            /// <summary>Finds orders.</summary>
            [McpTool(AllowDestructive = true)] public static string Find({{parameter}}) => "";
            """,
            $$"""app.Map{{verb}}("/orders", Handlers.Find);"""));
        var tool = Tool(runner, "Find");
        Assert.Equal(query, Parameter(runner, tool, "ids").ParameterType == typeof(string[]));
        if (query)
            Assert.Equal("ids=1&ids=2", runner.Call(tool, new() { ["ids"] = new[] { "1", "2" } }).Query);
    }

    [Theory]
    [InlineData("ExplId? id")]
    [InlineData("RecId? id")]
    [InlineData("ExplId id = default")]
    [InlineData("RecId? id = null")]
    public void Optional_parseable_value_is_an_optional_string_left_out_when_not_given(string parameter)
    {
        var runner = GeneratedToolRunner.Compile(Controller("[ApiController]", $$"""
            /// <summary>Gets an order.</summary>
            [HttpGet("a")] [McpTool] public string G({{parameter}}) => "";
            """));
        var tool = Tool(runner, "G");
        Assert.Empty(runner.Required(tool));
        Assert.Contains("string", SchemaType(runner, tool, "id"));
        Assert.Null(runner.Call(tool).Query);
        Assert.Equal("id=8", runner.Call(tool, new() { ["id"] = "8" }).Query);
        Assert.DoesNotContain(runner.Result.CompilationDiagnostics, d => d.Id == "CS8625");
    }

    [Theory]
    [InlineData("InstTp t")]
    [InlineData("WrongTp t")]
    public void Not_a_parser_keeps_the_declared_type(string parameter)
    {
        // An instance TryParse, or one with other parameters, is not what ASP.NET Core looks for.
        var runner = GeneratedToolRunner.Compile(Controller("", $$"""
            /// <summary>Gets an order.</summary>
            [HttpGet("a")] [McpTool] public string G({{parameter}}) => "";
            """));
        Assert.NotEqual(typeof(string), Parameter(runner, Tool(runner, "G"), "t").ParameterType);
    }

    [Fact]
    public void From_form_parseable_value_is_a_string_field()
    {
        var runner = GeneratedToolRunner.Compile(Controller("", """
            /// <summary>Creates an order.</summary>
            [HttpPost("a")] [McpTool(AllowDestructive = true)] public string P([FromForm] RecId id) => "";
            """));
        var tool = Tool(runner, "P");
        Assert.Equal(typeof(string), Parameter(runner, tool, "id").ParameterType);
        var body = Assert.IsType<McpIt.McpFormBody>(runner.Call(tool, new() { ["id"] = "5" }).Body);
        Assert.Contains(new KeyValuePair<string, string>("id", "5"), body.Fields);
    }

    // ------------------------------------------------------------------ 2: flattened members

    [Theory]
    [InlineData("[ApiController]", "[FromQuery] Filter f")]
    [InlineData("", "Filter f")]
    public void Query_object_with_parseable_members_is_a_mirror_with_string_members(string attribute, string parameter)
    {
        var runner = GeneratedToolRunner.Compile(Controller(attribute, $$"""
            /// <summary>Finds orders.</summary>
            [HttpGet("a")] [McpTool] public string G({{parameter}}) => "";
            """));
        var tool = Tool(runner, "G");
        var mirror = Nullable.GetUnderlyingType(Parameter(runner, tool, "f").ParameterType) ?? Parameter(runner, tool, "f").ParameterType;
        Assert.Equal("FQuery", mirror.Name);
        Assert.Equal(typeof(string), mirror.GetProperty("Id")!.PropertyType);
        Assert.Equal(typeof(string), mirror.GetProperty("Ex")!.PropertyType);
        Assert.Equal(typeof(int?), mirror.GetProperty("Page")!.PropertyType);
        Assert.Equal(typeof(string[]), mirror.GetProperty("Ids")!.PropertyType);
        var inner = mirror.GetProperty("Inner")!.PropertyType;
        Assert.Equal(typeof(string), inner.GetProperty("Ref")!.PropertyType);

        var value = Activator.CreateInstance(mirror)!;
        mirror.GetProperty("Id")!.SetValue(value, "5");
        mirror.GetProperty("Ex")!.SetValue(value, "6");
        mirror.GetProperty("Ids")!.SetValue(value, new[] { "1", "2" });
        var innerValue = Activator.CreateInstance(inner)!;
        inner.GetProperty("Ref")!.SetValue(innerValue, "9");
        mirror.GetProperty("Inner")!.SetValue(value, innerValue);
        // Page left out: not sent, so the endpoint keeps its own default (7).
        Assert.Equal("Id=5&Ex=6&Inner.Ref=9&Ids=1&Ids=2", runner.Call(tool, new() { ["f"] = value }).Query);
    }

    [Fact]
    public void As_parameters_with_a_parseable_member_is_a_mirror()
    {
        var runner = GeneratedToolRunner.Compile(Minimal(
            """
            /// <summary>Finds orders.</summary>
            [McpTool] public static string Find([Microsoft.AspNetCore.Http.AsParameters] Args args) => "";
            """,
            """app.MapGet("/orders/{id}", Handlers.Find);"""));
        var tool = Tool(runner, "Find");
        var mirror = Parameter(runner, tool, "args").ParameterType;
        Assert.Equal(typeof(string), mirror.GetProperty("Id")!.PropertyType);
        var value = Activator.CreateInstance(mirror)!;
        mirror.GetProperty("Id")!.SetValue(value, "5");
        mirror.GetProperty("Q")!.SetValue(value, "q");
        var call = runner.Call(tool, new() { ["args"] = value });
        Assert.Equal("/orders/5", call.Path);
        Assert.Equal("Q=q", call.Query);
    }

    [Fact]
    public void Query_object_without_parseable_members_keeps_its_declared_type()
    {
        var runner = GeneratedToolRunner.Compile(Controller("[ApiController]", """
            /// <summary>Finds orders.</summary>
            [HttpGet("a")] [McpTool] public string G([FromQuery] Item f) => "";
            """));
        Assert.Equal("Item", Parameter(runner, Tool(runner, "G"), "f").ParameterType.Name);
    }

    [Fact]
    public void From_form_model_members_parsed_from_strings_are_string_fields()
    {
        var runner = GeneratedToolRunner.Compile(Controller("", """
            /// <summary>Creates an order.</summary>
            [HttpPost("a")] [McpTool(AllowDestructive = true)] public string P([FromForm] FormModel m, [FromForm] RecId other) => "";
            """));
        var tool = Tool(runner, "P");
        var mirror = Parameter(runner, tool, "m").ParameterType;
        Assert.Equal(typeof(string), mirror.GetProperty("Id")!.PropertyType);
        Assert.Equal(typeof(string[]), mirror.GetProperty("Ids")!.PropertyType);
        var inner = mirror.GetProperty("Inner")!.PropertyType;
        Assert.Equal(typeof(string), inner.GetProperty("Ref")!.PropertyType);
        var row = mirror.GetProperty("Rows")!.PropertyType.GetElementType()!;
        Assert.Equal(typeof(string), row.GetProperty("Rid")!.PropertyType);
        Assert.Equal("string", SchemaType(runner, tool, "other"));

        var value = Activator.CreateInstance(mirror)!;
        mirror.GetProperty("Id")!.SetValue(value, "3");
        mirror.GetProperty("Note")!.SetValue(value, "n");
        var innerValue = Activator.CreateInstance(inner)!;
        inner.GetProperty("Ref")!.SetValue(innerValue, "4");
        mirror.GetProperty("Inner")!.SetValue(value, innerValue);
        mirror.GetProperty("Ids")!.SetValue(value, new[] { "5", "6" });
        var rowValue = Activator.CreateInstance(row)!;
        row.GetProperty("Rid")!.SetValue(rowValue, "7");
        var rows = Array.CreateInstance(row, 1);
        rows.SetValue(rowValue, 0);
        mirror.GetProperty("Rows")!.SetValue(value, rows);

        var body = Assert.IsType<McpIt.McpFormBody>(runner.Call(tool, new() { ["m"] = value, ["other"] = "9" }).Body);
        Assert.Equal(
            ["Id=3", "Note=n", "Inner.Ref=4", "Ids=5", "Ids=6", "Rows[0].Rid=7", "other=9"],
            body.Fields.Select(f => f.Key + "=" + f.Value).ToArray());
    }

    // ------------------------------------------------------------------ BindAsync (#33 review)

    [Theory]
    [InlineData("Get", "BaType t")]
    [InlineData("Post", "BaType t")]
    [InlineData("Get", "BothType t")]
    [InlineData("Get", "BindableType t")]
    public void Minimal_api_bind_async_type_is_not_a_tool_argument_and_nothing_is_sent(string verb, string parameter)
    {
        // The type binds itself from the whole request (ahead of TryParse); McpIt cannot know what it reads.
        var runner = GeneratedToolRunner.Compile(Minimal(
            $$"""
            /// <summary>Finds orders.</summary>
            [McpTool(AllowDestructive = true)] public static string Find(int x, {{parameter}}) => "";
            """,
            $$"""app.Map{{verb}}("/orders", Handlers.Find);"""));
        var tool = Tool(runner, "Find");
        Assert.DoesNotContain(runner.InvokeMethod(tool).GetParameters(), p => p.Name == "t");
        var call = runner.Call(tool, new() { ["x"] = 1 });
        Assert.Equal("x=1", call.Query);
        Assert.Null(call.Body);
        Assert.DoesNotContain(runner.Result.Diagnostics, d => d.Id == "MCPGEN008");
    }

    [Fact]
    public void Minimal_api_bind_async_type_with_from_query_uses_its_try_parse()
    {
        var runner = GeneratedToolRunner.Compile(Minimal(
            """
            /// <summary>Finds orders.</summary>
            [McpTool] public static string Find([Microsoft.AspNetCore.Mvc.FromQuery] BothType t) => "";
            """,
            """app.MapGet("/orders", Handlers.Find);"""));
        var tool = Tool(runner, "Find");
        Assert.Equal("string", SchemaType(runner, tool, "t"));
        Assert.Equal("t=4", runner.Call(tool, new() { ["t"] = "4" }).Query);
    }

    [Fact]
    public void Controller_ignores_bind_async()
    {
        // MVC does not use BindAsync: a TryParse type stays a string query value.
        var runner = GeneratedToolRunner.Compile(Controller("[ApiController]", """
            /// <summary>Finds orders.</summary>
            [HttpGet("a")] [McpTool] public string G(BothType t) => "";
            """));
        Assert.Equal("t=4", runner.Call(Tool(runner, "G"), new() { ["t"] = "4" }).Query);
    }

    // ------------------------------------------------------------------ 3: smaller gaps

    [Theory]
    [InlineData("[ApiController]", "[ModelBinder(typeof(PagingBinder))] IPaging paging", "paging=4")]
    [InlineData("", "[ModelBinder(typeof(PagingBinder))] IPaging paging", "paging=4")]
    [InlineData("", "[ModelBinder(BinderType = typeof(PagingBinder), Name = \"p\")] IPaging paging", "p=4")]
    public void Interface_with_a_model_binder_is_a_string_argument(string attribute, string parameter, string query)
    {
        var runner = GeneratedToolRunner.Compile(Controller(attribute, $$"""
            /// <summary>Lists orders.</summary>
            [HttpGet("a")] [McpTool] public string G({{parameter}}) => "";
            """));
        var tool = Tool(runner, "G");
        Assert.Equal("string", SchemaType(runner, tool, "paging"));
        Assert.Equal(query, runner.Call(tool, new() { ["paging"] = "4" }).Query);
    }

    [Fact]
    public void Unattributed_interface_stays_out_of_the_tool()
    {
        // Possibly bound by a global IModelBinderProvider, which the generator cannot see.
        var runner = GeneratedToolRunner.Compile(Controller("", """
            /// <summary>Lists orders.</summary>
            [HttpGet("a")] [McpTool] public string G(int x, IPaging paging) => "";
            """));
        Assert.Equal(["x"], runner.Schema(Tool(runner, "G")).GetProperty("properties").EnumerateObject().Select(p => p.Name!).ToArray());
    }

    [Theory]
    [InlineData("List<Item> items, [FromBody] Dto dto")]
    [InlineData("[FromBody] Dto dto, List<Item> items")]
    public void Explicit_from_body_wins_over_a_plain_controller_collection_of_objects(string parameters)
    {
        var runner = GeneratedToolRunner.Compile(Controller("", $$"""
            /// <summary>Creates orders.</summary>
            [HttpPost("a")] [McpTool(AllowDestructive = true)] public string P({{parameters}}) => "";
            """));
        var tool = Tool(runner, "P");
        var dto = runner.Create("Demo.Dto", new() { ["Name"] = "d" });
        var items = runner.Collection("Demo.Item", list: true, runner.Create("Demo.Item", new() { ["Name"] = "i" }));
        Assert.Same(dto, runner.Call(tool, new() { ["items"] = items, ["dto"] = dto }).Body);
    }

    [Fact]
    public void Plain_controller_collection_of_objects_alone_is_still_the_body_without_MCPGEN008()
    {
        var runner = GeneratedToolRunner.Compile(Controller("", """
            /// <summary>Finds orders.</summary>
            [HttpGet("a")] [McpTool] public string G(List<Item> items) => "";
            """));
        var items = runner.Collection("Demo.Item", list: true, runner.Create("Demo.Item", new() { ["Name"] = "i" }));
        Assert.Same(items, runner.Call(Tool(runner, "G"), new() { ["items"] = items }).Body);
        Assert.DoesNotContain(runner.Result.Diagnostics, d => d.Id == "MCPGEN008");
    }

    [Theory]
    [InlineData("Get", "Clock clock")]
    [InlineData("Delete", "Holder holder")]
    public void Minimal_api_get_service_class_is_not_a_tool_argument(string verb, string parameter)
    {
        var runner = GeneratedToolRunner.Compile(Minimal(
            $$"""
            /// <summary>Finds orders.</summary>
            [McpTool(AllowDestructive = true)] public static string Find(int x, {{parameter}}) => "";
            """,
            $$"""app.Map{{verb}}("/orders", Handlers.Find);"""));
        var tool = Tool(runner, "Find");
        Assert.Equal(["x"], runner.InvokeMethod(tool).GetParameters()
            .Where(p => p.ParameterType != typeof(McpIt.IMcpEndpointInvoker) && p.ParameterType != typeof(CancellationToken))
            .Select(p => p.Name!).ToArray());
        var call = runner.Call(tool, new() { ["x"] = 1 });
        Assert.Null(call.Body);
        Assert.DoesNotContain(runner.Result.Diagnostics, d => d.Id == "MCPGEN008");
    }

    [Fact]
    public void Minimal_api_post_service_class_stays_an_argument()
    {
        // On POST a class that is not a service is the body, so it cannot be told apart.
        var runner = GeneratedToolRunner.Compile(Minimal(
            """
            /// <summary>Creates orders.</summary>
            [McpTool(AllowDestructive = true)] public static string Create(Clock clock) => "";
            """,
            """app.MapPost("/orders", Handlers.Create);"""));
        Assert.Contains(runner.InvokeMethod(Tool(runner, "Create")).GetParameters(), p => p.Name == "clock");
    }

    // ------------------------------------------------------------------ 4: manifest

    [Theory]
    [InlineData("RecId id", "string id")]
    [InlineData("ExplId id", "string id")]
    [InlineData("ExplId? id", "string? id")]
    [InlineData("RecId? id", "string? id")]
    [InlineData("[FromQuery] RecId[] ids", "[FromQuery] string[] ids")]
    [InlineData("[FromQuery] List<RecId> ids", "[FromQuery] string[] ids")]
    public void Manifest_fingerprints_a_parseable_parameter_as_its_string_argument(string declared, string schemaEquivalent)
    {
        string Source(string parameter) => Controller("[ApiController]", $$"""
            /// <summary>Gets orders.</summary>
            [HttpGet("a")] [McpTool(Name = "g")] public string G({{parameter}}) => "";
            """);
        var actual = ManifestGeneratorTests.RunManifest(Source(declared)).AllGeneratedSource;
        var expected = ManifestGeneratorTests.RunManifest(Source(schemaEquivalent)).AllGeneratedSource;
        Assert.Equal(ManifestGeneratorTests.ExtractAggregateHash(expected), ManifestGeneratorTests.ExtractAggregateHash(actual));
    }

    [Fact]
    public void Manifest_of_a_mirrored_query_object_differs_from_the_declared_object()
    {
        // Same type name and parameter: only the mirror (query:<type>) tells the two apart.
        string Source(bool parseable)
        {
            var source = Controller("[ApiController]", """
                /// <summary>Gets orders.</summary>
                [HttpGet("a")] [McpTool(Name = "g")] public string G([FromQuery] Filter f) => "";
                """);
            return parseable ? source : source
                .Replace("public RecId? Id { get; set; }", "public int? Id { get; set; }")
                .Replace("public ExplId Ex { get; set; }", "public int Ex { get; set; }")
                .Replace("public System.Collections.Generic.List<RecId>? Ids", "public System.Collections.Generic.List<int>? Ids")
                .Replace("public RecId? Ref { get; set; }", "public int? Ref { get; set; }");
        }
        var mirrored = ManifestGeneratorTests.RunManifest(Source(parseable: true)).AllGeneratedSource;
        var plain = ManifestGeneratorTests.RunManifest(Source(parseable: false)).AllGeneratedSource;
        Assert.NotEqual(ManifestGeneratorTests.ExtractAggregateHash(plain), ManifestGeneratorTests.ExtractAggregateHash(mirrored));
    }

    [Theory]
    [InlineData("int id")]
    [InlineData("System.Guid id")]
    public void Manifest_of_simple_values_is_not_fingerprinted_as_a_string(string parameter)
    {
        string Source(string p) => Controller("[ApiController]", $$"""
            /// <summary>Gets orders.</summary>
            [HttpGet("a")] [McpTool(Name = "g")] public string G({{p}}) => "";
            """);
        Assert.NotEqual(
            ManifestGeneratorTests.ExtractAggregateHash(ManifestGeneratorTests.RunManifest(Source("string id")).AllGeneratedSource),
            ManifestGeneratorTests.ExtractAggregateHash(ManifestGeneratorTests.RunManifest(Source(parameter)).AllGeneratedSource));
    }
}
