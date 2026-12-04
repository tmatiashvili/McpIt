namespace McpIt.Generator.Tests;

/// <summary>
/// A complex [FromQuery] parameter (and [AsParameters] on minimal APIs) is flattened into
/// query-string pairs the way model binding reads them, never sent as a JSON body (issue #15).
/// The tool's input schema stays nested.
/// </summary>
public class QueryFlatteningTests
{
    private static string Controller(string types, string action) => $$"""
        #nullable enable
        using System;
        using System.Collections.Generic;
        using McpIt;
        using Microsoft.AspNetCore.Mvc;
        namespace Demo;
        {{types}}
        [ApiController]
        public class FlightsController : ControllerBase
        {
            {{action}}
        }
        """;

    private const string DateOptions = """
        public class DateOptionsRequest
        {
            public bool IsFrom { get; set; }
            public string? CountryCode { get; set; }
            public int Year { get; set; }
            public int Month { get; set; }
            public string ReadOnlyNote => "ignored";
        }
        """;

    private const string Tool = "Demo.Generated.FlightsController_DateOptions_Tool";

    [Fact]
    public void Issue_repro_from_query_complex_parameter_becomes_query_pairs()
    {
        var runner = GeneratedToolRunner.Compile(Controller(DateOptions, """
            /// <summary>Dates with flights for a month.</summary>
            [HttpGet("api/flights/date-options")]
            [McpTool]
            public IActionResult DateOptions([FromQuery] DateOptionsRequest request) => Ok(request);
            """));

        Assert.Contains("param request -> ParameterSource.Query", runner.Result.AllGeneratedSource);

        var request = runner.Create("Demo.DateOptionsRequest", new() { ["IsFrom"] = true, ["CountryCode"] = "TR", ["Year"] = 2027, ["Month"] = 5 });
        var call = runner.Call(Tool, new() { ["request"] = request });
        Assert.Equal("GET", call.Method);
        Assert.Equal("api/flights/date-options", call.Path);
        Assert.Equal("IsFrom=true&CountryCode=TR&Year=2027&Month=5", call.Query);
        Assert.Null(call.Body);
        Assert.Null(call.BodyType);

        // Null members are left out.
        var partial = runner.Create("Demo.DateOptionsRequest", new() { ["Year"] = 2027 });
        Assert.Equal("IsFrom=false&Year=2027&Month=0", runner.Call(Tool, new() { ["request"] = partial }).Query);
    }

    [Fact]
    public void Schema_stays_nested_and_the_object_is_optional()
    {
        var runner = GeneratedToolRunner.Compile(Controller(DateOptions, """
            /// <summary>Dates with flights for a month.</summary>
            [HttpGet("api/flights/date-options")]
            [McpTool]
            public IActionResult DateOptions([FromQuery] DateOptionsRequest request) => Ok(request);
            """));

        var request = runner.Schema(Tool).GetProperty("properties").GetProperty("request");
        var names = request.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToArray();
        Assert.Contains("isFrom", names);
        Assert.Contains("countryCode", names);

        // MVC creates the object even when no key is present, so the argument may be left out.
        Assert.Empty(runner.Required(Tool));
        Assert.Null(runner.Call(Tool).Query);
    }

    [Fact]
    public void Arrays_repeat_the_key_and_binding_names_are_honoured()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            public enum Cabin { Economy, Business }
            public class Address { public string? City { get; set; } public string? Zip { get; set; } }
            public class SearchRequest
            {
                public int[]? Ids { get; set; }
                public List<string>? Tags { get; set; }
                [FromQuery(Name = "q")] public string? Text { get; set; }
                [Microsoft.AspNetCore.Mvc.BindProperty(Name = "sort_by")] public string? SortBy { get; set; }
                public Cabin Cabin { get; set; }
                public DateTime? From { get; set; }
                public Address? Address { get; set; }
                [Microsoft.AspNetCore.Mvc.ModelBinding.BindNever] public string? Secret { get; set; }
            }
            """, """
            /// <summary>Search.</summary>
            [HttpGet("api/search")]
            [McpTool]
            public IActionResult Search([FromQuery(Name = "s")] SearchRequest search, [FromQuery(Name = "page_no")] int page) => Ok();
            """));

        var address = runner.Create("Demo.Address", new() { ["City"] = "Tbilisi" });
        var cabin = Enum.ToObject(runner.InvokeMethod("Demo.Generated.FlightsController_Search_Tool")
            .GetParameters().Single(p => p.Name == "search").ParameterType.GetProperty("Cabin")!.PropertyType, 1);
        var search = runner.Create("Demo.SearchRequest", new()
        {
            ["Ids"] = new[] { 1, 2 },
            ["Tags"] = new List<string> { "a b", "c" },
            ["Text"] = "x&y",
            ["SortBy"] = "price",
            ["Cabin"] = cabin,
            ["From"] = new DateTime(2027, 5, 1, 0, 0, 0, DateTimeKind.Utc),
            ["Address"] = address,
            ["Secret"] = "nope",
        });

        var call = runner.Call("Demo.Generated.FlightsController_Search_Tool", new() { ["search"] = search, ["page"] = 2 });
        Assert.Equal(
            "s.Ids=1&s.Ids=2&s.Tags=a%20b&s.Tags=c&s.q=x%26y&s.sort_by=price&s.Cabin=Business" +
            "&s.From=2027-05-01T00%3A00%3A00.0000000Z&s.Address.City=Tbilisi&page_no=2",
            call.Query);
        Assert.Null(call.Body);
    }

    [Fact]
    public void As_parameters_on_minimal_api_binds_route_and_query_members()
    {
        var runner = GeneratedToolRunner.Compile("""
            #nullable enable
            using McpIt;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Mvc;
            namespace Demo
            {
                public record struct ListRequest(int ShopId, string? Q, [FromQuery(Name = "p")] int Page, int[]? Ids);
                public static class Handlers
                {
                    /// <summary>Lists stock.</summary>
                    [McpTool]
                    public static string List([AsParameters] ListRequest request) => "ok";
                }
                public class AppHost : IEndpointRouteBuilder
                {
                    public void Register(IEndpointRouteBuilder app) => app.MapGet("/shops/{shopId:int}/stock", Handlers.List);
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
        var requestType = runner.InvokeMethod(tool).GetParameters().Single(p => p.Name == "request").ParameterType;
        var request = Activator.CreateInstance(requestType, 7, "milk", 2, new[] { 4, 5 });

        var call = runner.Call(tool, new() { ["request"] = request });
        Assert.Equal("/shops/7/stock", call.Path);
        Assert.Equal("Q=milk&p=2&Ids=4&Ids=5", call.Query);
        Assert.Null(call.Body);
    }
}
