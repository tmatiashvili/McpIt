using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;

namespace McpIt.Runtime.Tests;

/// <summary>
/// (#30) Files named by resourceUri and read through McpEndpointsOptions.FileResolver, and the
/// indexed part names McpFormBody.AddItems produces for collections of [FromForm] objects.
/// </summary>
public class McpFileResolverTests
{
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

    private static McpFileArgument Uri(string uri, string fileName = "doc.pdf", string? contentType = null) =>
        new() { FileName = fileName, ResourceUri = uri, ContentType = contentType };

    private static McpEndpointsOptions Options(McpFileResolver? resolver, long max = McpFormBody.DefaultMaxUploadBytes) =>
        new() { FileResolver = resolver, MaxUploadBytes = max };

    private static McpFileResolver Returns(byte[] bytes, string? contentType = null, string? fileName = null) =>
        (_, _, _) => ValueTask.FromResult<McpResolvedFile?>(
            new McpResolvedFile(bytes) { ContentType = contentType, FileName = fileName });

    // ------------------------------------------------------------------ AddItems naming

    private sealed class Line
    {
        public string? Sku { get; set; }
        public int Qty { get; set; }
        public List<Line>? Parts { get; set; }
        public McpFileArgument? File { get; set; }
    }

    [Fact]
    public void AddItems_names_parts_with_indexes_nested_and_without_gaps()
    {
        var file = new McpFileArgument { FileName = "a.txt", ContentBase64 = "aGk=" };
        var lines = new List<Line?>
        {
            new() { Sku = "A", Qty = 1, File = file, Parts = [new Line { Sku = "A.1" }, new Line { Sku = "A.2" }] },
            null,
            new() { Sku = "B", Qty = 2 },
        };

        var body = new McpFormBody()
            .AddField("Note", "n")
            .AddItems("order.Lines", lines, static (b, k, x) => b
                .AddField(k + ".Sku", x.Sku)
                .AddField(k + ".Qty", x.Qty)
                .AddFile(k + ".File", x.File)
                .AddItems(k + ".Parts", x.Parts, static (b2, k2, y) => b2.AddField(k2 + ".Sku", y.Sku)))
            .AddItems<Line>("Missing", null, static (_, _, _) => throw new InvalidOperationException());

        Assert.Equal(
            ["Note=n", "order.Lines[0].Sku=A", "order.Lines[0].Qty=1", "order.Lines[0].Parts[0].Sku=A.1",
             "order.Lines[0].Parts[1].Sku=A.2", "order.Lines[1].Sku=B", "order.Lines[1].Qty=2"],
            body.Fields.Select(f => f.Key + "=" + f.Value).ToArray());
        Assert.Equal("order.Lines[0].File", Assert.Single(body.Files).Key);
    }

    [Fact]
    public void Nested_and_indexed_part_names_reach_the_multipart_content()
    {
        var body = new McpFormBody()
            .AddFile("Attachment.File", new McpFileArgument { FileName = "a.txt", ContentBase64 = "aGk=" })
            .AddItems("Items", new[] { new Line { File = new McpFileArgument { FileName = "b.txt", ContentBase64 = "aGk=" } } },
                static (b, k, x) => b.AddFile(k + ".File", x.File));

        Assert.Equal(["Attachment.File", "Items[0].File"], Parts(body.ToMultipartContent()).Select(p => p.Name).ToArray());
    }

    // ------------------------------------------------------------------ shape of the argument

    [Fact]
    public async Task Resource_uri_without_a_resolver_is_a_tool_error_and_nothing_is_fetched()
    {
        var body = new McpFormBody().AddFile("file", Uri("https://example.com/a.pdf"));

        var ex = await Assert.ThrowsAsync<McpException>(() => body.ToMultipartContentAsync(Options(null)));
        Assert.Contains("does not accept resource URIs", ex.Message);
        Assert.Contains("FileResolver", ex.Message);
        Assert.Contains("contentBase64", ex.Message);

        // The synchronous overload has no resolver at all.
        Assert.Contains("does not accept resource URIs", Assert.Throws<McpException>(() => body.ToMultipartContent()).Message);
    }

    [Fact]
    public async Task Both_or_neither_content_and_uri_is_a_tool_error()
    {
        var resolver = Returns([1]);
        var both = new McpFormBody().AddFile("file", new McpFileArgument
        {
            FileName = "a", ContentBase64 = "aGk=", ResourceUri = "app://files/1",
        });
        var neither = new McpFormBody().AddFile("file", new McpFileArgument { FileName = "a" });

        Assert.Contains("both contentBase64 and resourceUri",
            (await Assert.ThrowsAsync<McpException>(() => both.ToMultipartContentAsync(Options(resolver)))).Message);
        var ex = await Assert.ThrowsAsync<McpException>(() => neither.ToMultipartContentAsync(Options(resolver)));
        Assert.Contains("has no content", ex.Message);
        Assert.Contains("resourceUri", ex.Message);
        Assert.DoesNotContain("resourceUri", Assert.Throws<McpException>(() => neither.ToMultipartContent()).Message);
    }

    [Fact]
    public void Empty_base64_is_still_an_empty_file()
    {
        var body = new McpFormBody().AddFile("file", new McpFileArgument { FileName = "empty.txt", ContentBase64 = "" });
        Assert.Empty(Assert.Single(Parts(body.ToMultipartContent())).Bytes);
    }

    [Fact]
    public async Task Relative_uri_is_refused_before_the_resolver_runs()
    {
        var called = false;
        McpFileResolver resolver = (_, _, _) => { called = true; return ValueTask.FromResult<McpResolvedFile?>(null); };
        var body = new McpFormBody().AddFile("file", Uri("files/1"));

        var ex = await Assert.ThrowsAsync<McpException>(() => body.ToMultipartContentAsync(Options(resolver)));
        Assert.Contains("not an absolute URI", ex.Message);
        Assert.False(called);
    }

    // ------------------------------------------------------------------ resolving

    [Fact]
    public async Task Resolved_content_is_sent_as_the_file_part_with_the_resolver_name_and_type_as_fallbacks()
    {
        Uri? seenUri = null;
        McpFileResolveContext? seen = null;
        McpFileResolver resolver = (uri, context, _) =>
        {
            (seenUri, seen) = (uri, context);
            return ValueTask.FromResult<McpResolvedFile?>(
                new McpResolvedFile("%PDF"u8.ToArray()) { ContentType = "application/pdf", FileName = "stored.pdf" });
        };
        var httpContext = new DefaultHttpContext();
        var body = new McpFormBody()
            .AddField("Title", "t")
            .AddFile("a", new McpFileArgument { FileName = "inline.txt", ContentBase64 = "aGk=" })
            .AddFile("b", Uri("app://files/42", fileName: ""))
            .AddFile("c", Uri("app://files/43", fileName: "mine.bin", contentType: "text/plain"));

        var parts = Parts(await body.ToMultipartContentAsync(Options(resolver, max: 100), httpContext));

        Assert.Equal(["Title", "a", "b", "c"], parts.Select(p => p.Name).ToArray());
        Assert.Equal(("stored.pdf", "application/pdf"), (parts[2].FileName, parts[2].ContentType));
        Assert.Equal("%PDF"u8.ToArray(), parts[2].Bytes);
        Assert.Equal(("mine.bin", "text/plain"), (parts[3].FileName, parts[3].ContentType));
        Assert.Equal(new System.Uri("app://files/43"), seenUri);
        Assert.Equal("c", seen!.PartName);
        Assert.Same(httpContext, seen.HttpContext);
        Assert.Equal(100 - 2 - 4, seen.MaxBytes); // after the 2-byte base64 file and the first resolved file
    }

    private sealed class CountingStream(long length) : Stream
    {
        public long BytesRead;
        public bool Disposed;
        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = (int)Math.Min(count, length - BytesRead);
            BytesRead += n;
            return n;
        }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Size_cap_is_enforced_while_streaming_without_reading_past_it()
    {
        var stream = new CountingStream(long.MaxValue);
        var body = new McpFormBody()
            .AddFile("a", new McpFileArgument { FileName = "a", ContentBase64 = Convert.ToBase64String(new byte[100]) })
            .AddFile("b", Uri("app://huge"));

        var ex = await Assert.ThrowsAsync<McpException>(() => body.ToMultipartContentAsync(
            Options((_, _, _) => ValueTask.FromResult<McpResolvedFile?>(new McpResolvedFile(stream)), max: 300_000)));

        Assert.Contains("300000 bytes", ex.Message);
        Assert.Equal(300_000 - 100 + 1, stream.BytesRead);
        Assert.True(stream.Disposed);
    }

    [Fact]
    public async Task Content_exactly_at_the_cap_is_accepted()
    {
        var body = new McpFormBody().AddFile("b", Uri("app://exact"));
        var content = await body.ToMultipartContentAsync(
            Options((_, _, _) => ValueTask.FromResult<McpResolvedFile?>(new McpResolvedFile(new CountingStream(1000))), max: 1000));
        Assert.Equal(1000, Assert.Single(Parts(content)).Bytes.Length);
    }

    [Fact]
    public async Task Declared_length_over_the_cap_fails_before_reading()
    {
        var stream = new CountingStream(5000);
        var body = new McpFormBody().AddFile("b", Uri("app://big"));

        await Assert.ThrowsAsync<McpException>(() => body.ToMultipartContentAsync(Options(
            (_, _, _) => ValueTask.FromResult<McpResolvedFile?>(new McpResolvedFile(stream) { Length = 5000 }), max: 1000)));
        Assert.Equal(0, stream.BytesRead);
        Assert.True(stream.Disposed);
    }

    [Fact]
    public async Task Unknown_resource_is_a_tool_error()
    {
        var body = new McpFormBody().AddFile("file", Uri("app://files/404"));
        var ex = await Assert.ThrowsAsync<McpException>(() => body.ToMultipartContentAsync(
            Options((_, _, _) => ValueTask.FromResult<McpResolvedFile?>(null))));
        Assert.Contains("not found or is not allowed", ex.Message);
    }

    [Fact]
    public async Task Resolver_exception_becomes_a_safe_tool_error_without_its_message()
    {
        var body = new McpFormBody().AddFile("file", Uri("app://files/1"));
        var ex = await Assert.ThrowsAsync<McpException>(() => body.ToMultipartContentAsync(Options(
            (_, _, _) => throw new IOException("Access denied to \\\\fileserver\\secret\\payroll.xlsx"))));

        Assert.Equal("The file 'file' could not be read from its resourceUri.", ex.Message);
        Assert.IsType<IOException>(ex.InnerException);
    }

    [Fact]
    public async Task Resolver_McpException_passes_through_with_its_message()
    {
        var body = new McpFormBody().AddFile("file", Uri("app://files/1"));
        var ex = await Assert.ThrowsAsync<McpException>(() => body.ToMultipartContentAsync(Options(
            (_, _, _) => throw new McpException("Only files from your own workspace can be attached."))));
        Assert.Equal("Only files from your own workspace can be attached.", ex.Message);
    }

    [Fact]
    public async Task Slow_resolver_times_out_with_a_tool_error()
    {
        var body = new McpFormBody().AddFile("file", Uri("app://slow"));
        var options = Options(async (_, _, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return null;
        });
        options.FileResolveTimeout = TimeSpan.FromMilliseconds(50);

        var ex = await Assert.ThrowsAsync<McpException>(() => body.ToMultipartContentAsync(options));
        Assert.Contains("FileResolveTimeout", ex.Message);
        Assert.Contains("0.05 seconds", ex.Message);
    }

    [Fact]
    public async Task Caller_cancellation_propagates_as_cancellation()
    {
        using var cts = new CancellationTokenSource();
        var body = new McpFormBody().AddFile("file", Uri("app://slow"));
        var options = Options(async (_, _, ct) =>
        {
            cts.Cancel();
            await Task.Delay(Timeout.Infinite, ct);
            return null;
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => body.ToMultipartContentAsync(options, null, cts.Token));
    }

    [Fact]
    public void FileResolveTimeout_defaults_to_30_seconds_and_must_be_positive()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), new McpEndpointsOptions().FileResolveTimeout);
        Assert.Null(new McpEndpointsOptions().FileResolver);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ServiceCollection().AddMcpEndpoints(o => o.FileResolveTimeout = TimeSpan.Zero));
        new ServiceCollection().AddMcpEndpoints(o => o.FileResolveTimeout = Timeout.InfiniteTimeSpan);
    }

    // ------------------------------------------------------------------ invoker

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public List<Part>? Parts;
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            if (request.Content is MultipartFormDataContent multipart)
                Parts = McpFileResolverTests.Parts(multipart);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("stored") });
        }
    }

    [Fact]
    public async Task Invoker_resolves_resource_uris_through_the_configured_resolver()
    {
        var handler = new CapturingHandler();
        var options = Options(Returns("from storage"u8.ToArray(), "text/plain"));
        options.BaseAddress = new System.Uri("http://localhost/");
        var invoker = new HttpClientMcpEndpointInvoker(new HttpClient(handler), new HttpContextAccessor(), options);

        var result = await invoker.InvokeToolAsync("POST", "api/docs", null,
            new McpFormBody().AddFile("file", Uri("app://files/1", "note.txt")), typeof(McpFormBody), null);

        Assert.NotEqual(true, result.IsError);
        var part = Assert.Single(handler.Parts!);
        Assert.Equal(("file", "note.txt", "text/plain"), (part.Name, part.FileName, part.ContentType));
        Assert.Equal("from storage"u8.ToArray(), part.Bytes);
    }

    [Fact]
    public async Task Invoker_does_not_call_the_endpoint_when_resolving_fails()
    {
        var handler = new CapturingHandler();
        var options = Options(null);
        options.BaseAddress = new System.Uri("http://localhost/");
        var invoker = new HttpClientMcpEndpointInvoker(new HttpClient(handler), new HttpContextAccessor(), options);

        await Assert.ThrowsAsync<McpException>(() => invoker.InvokeToolAsync("POST", "api/docs", null,
            new McpFormBody().AddFile("file", Uri("app://files/1")), typeof(McpFormBody), null));
        Assert.Equal(0, handler.Calls);
    }
}
