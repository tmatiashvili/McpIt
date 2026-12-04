using System;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace McpIt.Runtime.Tests;

// #17: a non-2xx answer reached the agent either as a "successful" error page (default) or, with
// ThrowOnUnsuccessfulResponse, as the SDK's generic "An error occurred invoking". The tool result
// now says what failed.
public class ToolResultErrorTests
{
    internal sealed class StubHandler : HttpMessageHandler
    {
        public HttpStatusCode StatusCode = HttpStatusCode.OK;
        public string? ReasonPhrase;
        public HttpContent? Content = new StringContent("{}", Encoding.UTF8, "application/json");

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(StatusCode) { Content = Content };
            if (ReasonPhrase is not null)
                response.ReasonPhrase = ReasonPhrase;
            return Task.FromResult(response);
        }
    }

    internal static HttpClientMcpEndpointInvoker Invoker(StubHandler handler, McpEndpointsOptions? options = null)
    {
        options ??= new McpEndpointsOptions();
        options.BaseAddress ??= new Uri("http://localhost/");
        return new HttpClientMcpEndpointInvoker(new HttpClient(handler), new HttpContextAccessor(), options);
    }

    internal static Task<CallToolResult> Call(HttpClientMcpEndpointInvoker invoker, McpToolOutputShape? output = null) =>
        invoker.InvokeToolAsync("GET", "orders/7", null, null, null, output, CancellationToken.None);

    internal static string TextOf(CallToolResult result) =>
        Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    private static StubHandler Json(HttpStatusCode status, string json) =>
        new() { StatusCode = status, Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task A_2xx_json_answer_is_a_successful_text_result()
    {
        var result = await Call(Invoker(Json(HttpStatusCode.OK, """{"id":7,"name":"Ada"}""")));

        Assert.NotEqual(true, result.IsError);
        Assert.Equal("""{"id":7,"name":"Ada"}""", TextOf(result));
    }

    [Fact]
    public async Task Output_shaping_applies_to_a_successful_answer()
    {
        var result = await Call(
            Invoker(Json(HttpStatusCode.OK, """{"id":7,"name":"Ada"}""")),
            new McpToolOutputShape(maxLength: null, fields: ["id"], maxItems: null));

        Assert.Equal("""{"id":7}""", TextOf(result));
    }

    [Fact]
    public async Task A_non_2xx_answer_is_an_error_result_with_status_reason_and_body_by_default()
    {
        var result = await Call(Invoker(Json(HttpStatusCode.BadRequest, """{"detail":"month must be 1-12"}""")));

        Assert.True(result.IsError);
        Assert.Equal("""HTTP 400 Bad Request: {"detail":"month must be 1-12"}""", TextOf(result));
    }

    [Fact]
    public async Task An_error_without_a_body_shows_the_status_only()
    {
        var handler = new StubHandler { StatusCode = HttpStatusCode.NotFound, Content = null };

        var result = await Call(Invoker(handler));

        Assert.True(result.IsError);
        Assert.Equal("HTTP 404 Not Found", TextOf(result));
    }

    [Fact]
    public async Task The_reason_phrase_sent_by_the_endpoint_is_used()
    {
        var handler = Json(HttpStatusCode.Conflict, "taken");
        handler.ReasonPhrase = "Already Booked";

        var result = await Call(Invoker(handler));

        Assert.Equal("HTTP 409 Already Booked: taken", TextOf(result));
    }

    [Fact]
    public async Task Output_shaping_is_not_applied_to_an_error_body()
    {
        // Field projection would drop "detail" and leave the agent with "{}".
        var result = await Call(
            Invoker(Json(HttpStatusCode.BadRequest, """{"detail":"bad id"}""")),
            new McpToolOutputShape(maxLength: null, fields: ["id"], maxItems: null));

        Assert.Contains("bad id", TextOf(result));
    }

    [Fact]
    public async Task ErrorDetail_Status_hides_the_body()
    {
        var options = new McpEndpointsOptions { ErrorDetail = McpErrorDetail.Status };

        var result = await Call(Invoker(Json(HttpStatusCode.InternalServerError, """{"stack":"secret"}"""), options));

        Assert.True(result.IsError);
        Assert.Equal("HTTP 500 Internal Server Error", TextOf(result));
    }

    [Fact]
    public async Task ErrorDetail_None_hides_status_and_body()
    {
        var options = new McpEndpointsOptions { ErrorDetail = McpErrorDetail.None };

        var result = await Call(Invoker(Json(HttpStatusCode.Forbidden, """{"stack":"secret"}"""), options));

        Assert.True(result.IsError);
        var text = TextOf(result);
        Assert.DoesNotContain("403", text);
        Assert.DoesNotContain("secret", text);
        Assert.Contains("failed", text);
    }

    [Fact]
    public async Task A_long_error_body_is_capped_at_MaxErrorBodyLength()
    {
        var options = new McpEndpointsOptions { MaxErrorBodyLength = 10 };

        var result = await Call(Invoker(Json(HttpStatusCode.BadRequest, new string('x', 500)), options));

        Assert.Equal("HTTP 400 Bad Request: xxxxxxxxxx... (truncated, 500 chars)", TextOf(result));
    }

    [Fact]
    public async Task ThrowOnUnsuccessfulResponse_throws_an_McpException_whose_message_the_SDK_shows_the_agent()
    {
        var options = new McpEndpointsOptions { ThrowOnUnsuccessfulResponse = true };

        var ex = await Assert.ThrowsAsync<McpEndpointInvocationException>(() =>
            Call(Invoker(Json(HttpStatusCode.Unauthorized, "no credentials"), options)));

        Assert.IsAssignableFrom<McpException>(ex);
        Assert.Equal("HTTP 401 Unauthorized: no credentials", ex.Message);
        Assert.Equal(401, ex.StatusCode);
        Assert.Equal("no credentials", ex.ResponseBody);
        Assert.Equal("GET", ex.HttpMethod);
    }

    [Fact]
    public async Task ThrowOnUnsuccessfulResponse_message_follows_ErrorDetail()
    {
        var options = new McpEndpointsOptions { ThrowOnUnsuccessfulResponse = true, ErrorDetail = McpErrorDetail.Status };

        var ex = await Assert.ThrowsAsync<McpEndpointInvocationException>(() =>
            Call(Invoker(Json(HttpStatusCode.Unauthorized, "secret page"), options)));

        Assert.Equal("HTTP 401 Unauthorized", ex.Message);
        Assert.Equal("secret page", ex.ResponseBody); // still available to server-side code
    }

    [Fact]
    public async Task The_string_InvokeAsync_overload_keeps_passing_error_bodies_through()
    {
        // The pre-1.7 string API is unchanged: custom tools that call it still get the body.
        var body = await Invoker(Json(HttpStatusCode.NotFound, "missing"))
            .InvokeAsync("GET", "orders/7", null, null, CancellationToken.None);

        Assert.Equal("missing", body);
    }

    [Fact]
    public async Task Custom_invokers_inherit_a_default_InvokeToolAsync_built_on_their_string_overload()
    {
        IMcpEndpointInvoker invoker = new StringOnlyInvoker("""{"id":1,"secret":"x"}""");

        var result = await invoker.InvokeToolAsync("GET", "a", null, null, null,
            new McpToolOutputShape(maxLength: null, fields: ["id"], maxItems: null), CancellationToken.None);

        Assert.NotEqual(true, result.IsError);
        Assert.Equal("""{"id":1}""", TextOf(result));
    }

    private sealed class StringOnlyInvoker(string response) : IMcpEndpointInvoker
    {
        public Task<string> InvokeAsync(string httpMethod, string relativePath, string? queryString, string? jsonBody, CancellationToken cancellationToken = default)
            => Task.FromResult(response);
    }
}
