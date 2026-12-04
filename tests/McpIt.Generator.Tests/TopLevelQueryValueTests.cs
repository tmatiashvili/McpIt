namespace McpIt.Generator.Tests;

/// <summary>
/// Top-level simple query parameters are written the way model binding reads them, like the
/// members of a flattened [FromQuery] object: a collection repeats the key per item, booleans are
/// <c>true</c>/<c>false</c> and dates use the round-trip "O" format (issue #25).
/// </summary>
public class TopLevelQueryValueTests
{
    private static string Controller(string action) => $$"""
        #nullable enable
        using System;
        using System.Collections.Generic;
        using McpIt;
        using Microsoft.AspNetCore.Mvc;
        namespace Demo;
        [ApiController]
        public class OrdersController : ControllerBase
        {
            {{action}}
        }
        """;

    private const string Tool = "Demo.Generated.OrdersController_Find_Tool";

    private static RecordedCall Call(string action, Dictionary<string, object?> args)
    {
        var runner = GeneratedToolRunner.Compile(Controller(action));
        Assert.DoesNotContain("-> ParameterSource.Body", runner.Result.AllGeneratedSource);
        return runner.Call(Tool, args);
    }

    [Fact]
    public void Issue_repro_int_array_is_sent_as_repeated_keys()
    {
        var call = Call("""
            /// <summary>Orders by id.</summary>
            [HttpGet("api/orders")]
            [McpTool]
            public IActionResult Find([FromQuery] int[] ids) => Ok(ids);
            """, new() { ["ids"] = new[] { 1, 2 } });

        Assert.Equal("GET", call.Method);
        Assert.Equal("ids=1&ids=2", call.Query);
        Assert.Null(call.Body);
    }

    [Fact]
    public void List_of_string_repeats_the_key_escapes_items_and_drops_null_items()
    {
        var call = Call("""
            /// <summary>Orders by tag.</summary>
            [HttpGet("api/orders")]
            [McpTool]
            public IActionResult Find([FromQuery(Name = "tag")] List<string?> tags) => Ok(tags);
            """, new() { ["tags"] = new List<string?> { "a b", null, "c&d" } });

        Assert.Equal("tag=a%20b&tag=c%26d", call.Query);
    }

    [Fact]
    public void Enumerable_of_guid_repeats_the_key()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            /// <summary>Orders by id.</summary>
            [HttpGet("api/orders")]
            [McpTool]
            public IActionResult Find([FromQuery] IEnumerable<Guid> ids) => Ok(ids);
            """));

        var a = Guid.Parse("3f25e3c4-0c1b-4d6e-9a51-7f1e2d3c3301");
        var b = Guid.Parse("00000000-0000-0000-0000-000000000002");
        Assert.Equal($"ids={a}&ids={b}", runner.Call(Tool, new() { ["ids"] = new[] { a, b } }).Query);
    }

    [Fact]
    public void From_query_collections_of_simple_values_are_query_parameters_not_the_body()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            /// <summary>Orders.</summary>
            [HttpGet("api/orders")]
            [McpTool]
            public IActionResult Find([FromQuery] int[] ids, [FromQuery] List<string> tags, [FromQuery] IEnumerable<Guid> refs) => Ok();
            """));

        var source = runner.Result.AllGeneratedSource;
        Assert.Contains("param ids -> ParameterSource.Query", source);
        Assert.Contains("param tags -> ParameterSource.Query", source);
        Assert.Contains("param refs -> ParameterSource.Query", source);
        Assert.Equal("ids=1&tags=x&tags=y", runner.Call(Tool, new()
        {
            ["ids"] = new[] { 1 }, ["tags"] = new List<string> { "x", "y" }, ["refs"] = Array.Empty<Guid>(),
        }).Query);
    }

    [Fact]
    public void Nullable_collection_is_left_out_when_null_or_empty()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            /// <summary>Orders.</summary>
            [HttpGet("api/orders")]
            [McpTool]
            public IActionResult Find([FromQuery] int[]? ids, [FromQuery] string? q) => Ok();
            """));

        Assert.Empty(runner.Required(Tool));
        Assert.Null(runner.Call(Tool).Query);
        Assert.Null(runner.Call(Tool, new() { ["ids"] = Array.Empty<int>() }).Query);
        Assert.Equal("ids=3&q=x", runner.Call(Tool, new() { ["ids"] = new[] { 3 }, ["q"] = "x" }).Query);
    }

    [Fact]
    public void Bool_is_lower_case_and_a_default_value_is_still_left_out()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            /// <summary>Orders.</summary>
            [HttpGet("api/orders")]
            [McpTool]
            public IActionResult Find(bool open, bool? paid, bool archived = false) => Ok();
            """));

        Assert.Equal("open=true", runner.Call(Tool, new() { ["open"] = true }).Query);
        Assert.Equal("open=false&paid=true&archived=true",
            runner.Call(Tool, new() { ["open"] = false, ["paid"] = true, ["archived"] = true }).Query);
    }

    [Fact]
    public void DateTime_and_DateTimeOffset_use_the_round_trip_format()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            /// <summary>Orders.</summary>
            [HttpGet("api/orders")]
            [McpTool]
            public IActionResult Find(DateTime from, DateTimeOffset? to) => Ok();
            """));

        var from = new DateTime(2027, 5, 1, 13, 45, 30, DateTimeKind.Utc);
        var to = new DateTimeOffset(2027, 5, 2, 8, 0, 0, TimeSpan.FromHours(4));
        Assert.Equal("from=2027-05-01T13%3A45%3A30.0000000Z&to=2027-05-02T08%3A00%3A00.0000000%2B04%3A00",
            runner.Call(Tool, new() { ["from"] = from, ["to"] = to }).Query);
    }

    [Fact]
    public void String_is_a_single_value_and_byte_array_is_base64()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            /// <summary>Orders.</summary>
            [HttpGet("api/orders")]
            [McpTool]
            public IActionResult Find(string q, [FromQuery] byte[]? hash, [FromQuery] char[]? seps) => Ok();
            """));

        var call = runner.Call(Tool, new()
        {
            ["q"] = "ab", ["hash"] = new byte[] { 1, 2, 255 }, ["seps"] = new[] { ',', ';' },
        });
        // MVC binds byte[] from one base64 value (ByteArrayModelBinder); char[] like any other array.
        Assert.Equal("q=ab&hash=AQL%2F&seps=%2C&seps=%3B", call.Query);
    }
}
