using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;

namespace McpIt.Runtime.Tests;

/// <summary>
/// McpFormBody (#23): the multipart/form-data body generated tools send for file uploads and
/// [FromForm] arguments, and how HttpClientMcpEndpointInvoker sends it.
/// </summary>
public class McpFormBodyTests
{
    private static McpFileArgument File(string name, byte[] bytes, string? contentType = null) =>
        new() { FileName = name, ContentBase64 = Convert.ToBase64String(bytes), ContentType = contentType };

    private sealed record Part(string Name, string? FileName, string? ContentType, byte[] Bytes);

    private static List<Part> Parts(MultipartFormDataContent content) =>
        content.Select(p =>
        {
            var disposition = p.Headers.ContentDisposition!;
            return new Part(
                disposition.Name!.Trim('"'),
                (disposition.FileNameStar ?? disposition.FileName)?.Trim('"'),
                p.Headers.ContentType?.ToString(),
                p.ReadAsByteArrayAsync().GetAwaiter().GetResult());
        }).ToList();

    [Fact]
    public void Fields_use_the_invariant_culture_repeat_collections_and_skip_nulls()
    {
        var culture = Thread.CurrentThread.CurrentCulture;
        Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
        try
        {
            var body = new McpFormBody()
                .AddField("Amount", 1.5m)
                .AddField("Flag", true)
                .AddField("When", new DateTime(2027, 1, 2, 3, 4, 5, DateTimeKind.Utc))
                .AddField("Ids", new[] { 1, 2 })
                .AddField("Tags", new List<string?> { "a", null, "b" })
                .AddField("Missing", null)
                .AddField("Name", "x y");

            Assert.Equal(
                ["Amount=1.5", "Flag=true", "When=2027-01-02T03:04:05.0000000Z", "Ids=1", "Ids=2", "Tags=a", "Tags=b", "Name=x y"],
                body.Fields.Select(f => f.Key + "=" + f.Value).ToArray());
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = culture;
        }
    }

    [Fact]
    public void Multipart_content_has_text_parts_then_file_parts_with_name_filename_and_type()
    {
        var pdf = new byte[] { 0x25, 0x50, 0x44, 0x46, 0x00, 0xFF };
        var body = new McpFormBody()
            .AddField("Title", "Q1")
            .AddFile("File", File("invoice.pdf", pdf, "application/pdf"))
            .AddFiles("files", new[] { File("a.txt", "A"u8.ToArray()), null, File("b.bin", "B"u8.ToArray()) });

        using var content = body.ToMultipartContent();
        Assert.Equal("multipart/form-data", content.Headers.ContentType!.MediaType);
        var parts = Parts(content);

        Assert.Equal(4, parts.Count);
        Assert.Equal("Title", parts[0].Name);
        Assert.Null(parts[0].FileName);
        Assert.Equal("Q1", Encoding.UTF8.GetString(parts[0].Bytes));

        Assert.Equal(("File", "invoice.pdf", "application/pdf"), (parts[1].Name, parts[1].FileName, parts[1].ContentType));
        Assert.Equal(pdf, parts[1].Bytes);
        Assert.Equal(("files", "a.txt", "application/octet-stream"), (parts[2].Name, parts[2].FileName, parts[2].ContentType));
        Assert.Equal(("files", "b.bin"), (parts[3].Name, parts[3].FileName));
    }

    [Fact]
    public void Data_url_content_is_decoded_and_supplies_the_content_type()
    {
        var body = new McpFormBody().AddFile("img", new McpFileArgument
        {
            FileName = "dot.png", ContentBase64 = "data:image/png;base64," + Convert.ToBase64String(new byte[] { 1, 2, 3 }),
        });

        var part = Assert.Single(Parts(body.ToMultipartContent()));
        Assert.Equal("image/png", part.ContentType);
        Assert.Equal(new byte[] { 1, 2, 3 }, part.Bytes);
    }

    [Theory]
    [InlineData("not base64!")]
    [InlineData("abc")]
    [InlineData("ab=c")]
    [InlineData("data:text/plain,hello")]
    public void Invalid_base64_is_a_tool_error_naming_the_file(string content)
    {
        var body = new McpFormBody().AddFile("contract", new McpFileArgument { FileName = "c.pdf", ContentBase64 = content });

        var ex = Assert.Throws<McpException>(() => body.ToMultipartContent());
        Assert.Contains("'contract'", ex.Message);
        Assert.Contains("base64", ex.Message);
    }

    [Fact]
    public void Whitespace_in_base64_is_ignored()
    {
        var body = new McpFormBody().AddFile("f", new McpFileArgument { FileName = "f", ContentBase64 = "aGVs\nbG8=" });
        Assert.Equal("hello"u8.ToArray(), Assert.Single(Parts(body.ToMultipartContent())).Bytes);
    }

    [Fact]
    public void Files_larger_than_the_cap_together_are_refused_before_decoding()
    {
        var body = new McpFormBody()
            .AddFile("a", File("a", new byte[600]))
            .AddFile("b", File("b", new byte[600]));

        var ex = Assert.Throws<McpException>(() => body.ToMultipartContent(maxUploadBytes: 1000));
        Assert.Contains("1000 bytes", ex.Message);
        Assert.Contains("MaxUploadBytes", ex.Message);

        Assert.Equal(2, Parts(body.ToMultipartContent(maxUploadBytes: 1200)).Count);
    }

    [Fact]
    public void Invalid_content_type_is_a_tool_error()
    {
        var body = new McpFormBody().AddFile("f", File("f.txt", [1], "not a type"));
        var ex = Assert.Throws<McpException>(() => body.ToMultipartContent());
        Assert.Contains("not a type", ex.Message);
    }

    [Theory]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData(@"C:\Users\me\report.pdf", "report.pdf")]
    [InlineData("in\r\nvoice\".pdf", "invoice.pdf")]
    [InlineData("..", "file")]
    [InlineData("   ", "file")]
    [InlineData("", "file")]
    [InlineData("отчёт.pdf", "отчёт.pdf")]
    public void File_names_lose_directories_and_control_characters(string given, string sent)
    {
        var body = new McpFormBody().AddFile("f", File(given, [1]));
        Assert.Equal(sent, Assert.Single(Parts(body.ToMultipartContent())).FileName);
    }

    // ------------------------------------------------------------------ invoker

    private sealed class MultipartCapturingHandler : HttpMessageHandler
    {
        public string? ContentType;
        public List<Part>? Parts;
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            ContentType = request.Content?.Headers.ContentType?.MediaType;
            if (request.Content is MultipartFormDataContent multipart)
                Parts = McpFormBodyTests.Parts(multipart);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("stored") });
        }
    }

    private static HttpClientMcpEndpointInvoker Invoker(MultipartCapturingHandler handler, long? maxUploadBytes = null)
    {
        var options = new McpEndpointsOptions { BaseAddress = new Uri("http://localhost/") };
        if (maxUploadBytes is { } max) options.MaxUploadBytes = max;
        return new HttpClientMcpEndpointInvoker(new HttpClient(handler), new HttpContextAccessor(), options);
    }

    [Fact]
    public async Task Invoker_sends_a_form_body_as_multipart_form_data()
    {
        var handler = new MultipartCapturingHandler();
        var body = new McpFormBody().AddField("Title", "Q1").AddFile("File", File("a.txt", "hi"u8.ToArray(), "text/plain"));

        var result = await Invoker(handler).InvokeToolAsync("POST", "api/docs", null, body, typeof(McpFormBody), null);

        Assert.NotEqual(true, result.IsError);
        Assert.Equal("multipart/form-data", handler.ContentType);
        Assert.Equal(["Title", "File"], handler.Parts!.Select(p => p.Name).ToArray());
        Assert.Equal("hi"u8.ToArray(), handler.Parts![1].Bytes);
    }

    [Fact]
    public async Task Legacy_object_body_overloads_send_a_form_body_as_multipart_too()
    {
        var handler = new MultipartCapturingHandler();
        var body = new McpFormBody().AddField("x", 1);

#pragma warning disable IL2026, IL3050
        Assert.Equal("stored", await Invoker(handler).InvokeAsync("POST", "api/docs", null, body, typeof(McpFormBody)));
        Assert.Equal("multipart/form-data", handler.ContentType);
        var response = await Invoker(handler).SendAsync("POST", "api/docs", null, (object)body, typeof(McpFormBody));
#pragma warning restore IL2026, IL3050
        Assert.Equal(200, response.StatusCode);
        Assert.Equal("multipart/form-data", handler.ContentType);
    }

    [Fact]
    public async Task Upload_over_MaxUploadBytes_fails_the_tool_without_calling_the_endpoint()
    {
        var handler = new MultipartCapturingHandler();
        var body = new McpFormBody().AddFile("File", File("big.bin", new byte[2048]));

        var ex = await Assert.ThrowsAsync<McpException>(() =>
            Invoker(handler, maxUploadBytes: 1024).InvokeToolAsync("POST", "api/docs", null, body, typeof(McpFormBody), null));
        Assert.Contains("1024 bytes", ex.Message);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public void MaxUploadBytes_defaults_to_10_MiB_and_must_be_positive()
    {
        Assert.Equal(10L * 1024 * 1024, new McpEndpointsOptions().MaxUploadBytes);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ServiceCollection().AddMcpEndpoints(o => o.MaxUploadBytes = 0));
    }

    private sealed class JsonOnlyInvoker : IMcpEndpointInvoker
    {
        public Task<string> InvokeAsync(string httpMethod, string relativePath, string? queryString,
            string? jsonBody, CancellationToken cancellationToken = default) => Task.FromResult("json");
    }

    [Fact]
    public async Task A_custom_invoker_without_form_support_fails_clearly_instead_of_sending_json()
    {
        IMcpEndpointInvoker invoker = new JsonOnlyInvoker();
#pragma warning disable IL2026, IL3050
        var ex = await Assert.ThrowsAsync<NotSupportedException>(() =>
            invoker.InvokeToolAsync("POST", "api/docs", null, new McpFormBody(), typeof(McpFormBody), null));
#pragma warning restore IL2026, IL3050
        Assert.Contains("McpFormBody.ToMultipartContent", ex.Message);
    }
}
