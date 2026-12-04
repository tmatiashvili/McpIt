using System.Net;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Protocol;

namespace McpIt.Runtime.Tests;

// #22: a tool with an outputSchema returns its 2xx JSON answer as structuredContent too.
public class ToolResultStructuredContentTests
{
    private static readonly McpEndpointsOptions Options = new();
    private static readonly McpToolOutputShape ObjectOutput = new(null, null, null, McpStructuredContent.Object);
    private static readonly McpToolOutputShape ArrayOutput = new(null, null, null, McpStructuredContent.Array);

    private static McpEndpointResponse Json(string text, int status = 200, string? mediaType = "application/json") =>
        new() { StatusCode = status, MediaType = mediaType, Text = text };

    private static string TextOf(CallToolResult result) =>
        Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    [Fact]
    public void A_json_object_answer_is_returned_as_structured_content_and_text()
    {
        const string json = """{"id":7,"status":"paid"}""";

        var result = McpToolResults.Create(Json(json), ObjectOutput, Options);

        Assert.NotEqual(true, result.IsError);
        Assert.Equal(json, TextOf(result));
        Assert.NotNull(result.StructuredContent);
        Assert.Equal(JsonValueKind.Object, result.StructuredContent!.Value.ValueKind);
        Assert.Equal(7, result.StructuredContent.Value.GetProperty("id").GetInt32());
        Assert.Equal("paid", result.StructuredContent.Value.GetProperty("status").GetString());
    }

    [Fact]
    public void A_json_array_answer_is_wrapped_in_a_result_property()
    {
        const string json = """[{"id":1},{"id":2}]""";

        var result = McpToolResults.Create(Json(json), ArrayOutput, Options);

        Assert.Equal(json, TextOf(result));
        var structured = result.StructuredContent!.Value;
        Assert.Equal(JsonValueKind.Object, structured.ValueKind);
        Assert.Equal(2, structured.GetProperty("result").GetArrayLength());
        Assert.Single(structured.EnumerateObject());
    }

    [Theory]
    [InlineData("[1,2]", "object")]
    [InlineData("\"text\"", "object")]
    [InlineData("null", "object")]
    [InlineData("{\"id\":1}", "array")]
    [InlineData("not json", "object")]
    [InlineData("", "object")]
    [InlineData("{\"id\":1", "object")]
    public void An_answer_that_does_not_fit_the_schema_is_text_only(string text, string kind)
    {
        var output = kind == "object" ? ObjectOutput : ArrayOutput;

        var result = McpToolResults.Create(Json(text), output, Options);

        Assert.NotEqual(true, result.IsError);
        Assert.Equal(text, TextOf(result));
        Assert.Null(result.StructuredContent);
    }

    [Theory]
    [InlineData("text/plain")]
    [InlineData("application/xml")]
    public void A_non_json_answer_is_text_only(string mediaType)
    {
        var result = McpToolResults.Create(Json("""{"id":1}""", mediaType: mediaType), ObjectOutput, Options);

        Assert.Null(result.StructuredContent);
    }

    [Theory]
    [InlineData("application/problem+json")]
    [InlineData(null)]
    public void A_json_suffix_or_unknown_media_type_is_parsed(string? mediaType)
    {
        var result = McpToolResults.Create(Json("""{"id":1}""", mediaType: mediaType), ObjectOutput, Options);

        Assert.NotNull(result.StructuredContent);
    }

    [Fact]
    public void An_error_answer_has_no_structured_content()
    {
        var result = McpToolResults.Create(Json("""{"title":"Not Found"}""", status: 404), ObjectOutput, Options);

        Assert.True(result.IsError);
        Assert.Null(result.StructuredContent);
    }

    [Fact]
    public void A_binary_answer_has_no_structured_content()
    {
        var result = McpToolResults.Create(
            new McpEndpointResponse { StatusCode = 200, MediaType = "image/png", Body = new byte[] { 1, 2, 3 } },
            ObjectOutput, Options);

        Assert.IsType<ImageContentBlock>(Assert.Single(result.Content));
        Assert.Null(result.StructuredContent);
    }

    [Fact]
    public void Without_structured_content_the_answer_is_text_only()
    {
        var result = McpToolResults.Create(Json("""{"id":1}"""), null, Options);

        Assert.Null(result.StructuredContent);
    }

    [Fact]
    public void Shaping_wins_over_structured_content()
    {
        // The generator never emits both; a hand-built shape with both keeps the shaped text only,
        // because the shaped answer no longer matches the result type's schema.
        var output = new McpToolOutputShape(null, new[] { "id" }, null, McpStructuredContent.Object);

        var result = McpToolResults.Create(Json("""{"id":1,"status":"paid"}"""), output, Options);

        Assert.Equal("""{"id":1}""", TextOf(result));
        Assert.Null(result.StructuredContent);
    }

    [Fact]
    public void The_old_constructor_means_no_structured_content()
    {
        Assert.Equal(McpStructuredContent.None, new McpToolOutputShape(10, null, null).StructuredContent);
    }

    [Fact]
    public async Task The_http_invoker_returns_structured_content()
    {
        var handler = new ToolResultErrorTests.StubHandler
        {
            Content = new StringContent("""{"id":7}""", Encoding.UTF8, "application/json"),
        };
        var invoker = ToolResultErrorTests.Invoker(handler);

        var result = await ToolResultErrorTests.Call(invoker, ObjectOutput);

        Assert.Equal(7, result.StructuredContent!.Value.GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task The_http_invoker_returns_no_structured_content_for_an_error()
    {
        var handler = new ToolResultErrorTests.StubHandler
        {
            StatusCode = HttpStatusCode.BadRequest,
            Content = new StringContent("""{"title":"bad"}""", Encoding.UTF8, "application/problem+json"),
        };
        var invoker = ToolResultErrorTests.Invoker(handler);

        var result = await ToolResultErrorTests.Call(invoker, ObjectOutput);

        Assert.True(result.IsError);
        Assert.Null(result.StructuredContent);
    }

    // A custom invoker written before InvokeToolAsync existed uses the interface's default
    // implementation, which must still honour the generated tool's structured output.
    private sealed class LegacyInvoker(string answer) : IMcpEndpointInvoker
    {
        public Task<string> InvokeAsync(string httpMethod, string relativePath, string? queryString,
            string? jsonBody, CancellationToken cancellationToken = default) => Task.FromResult(answer);
    }

    [Fact]
    public async Task A_custom_invoker_using_the_default_implementation_returns_structured_content()
    {
        IMcpEndpointInvoker invoker = new LegacyInvoker("""{"id":3}""");

        var result = await invoker.InvokeToolAsync("GET", "orders/3", null, null, null, ObjectOutput);

        Assert.Equal("""{"id":3}""", TextOf(result));
        Assert.Equal(3, result.StructuredContent!.Value.GetProperty("id").GetInt32());
    }
}
