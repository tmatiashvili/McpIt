using System;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using ModelContextProtocol.Protocol;
using static McpIt.Runtime.Tests.ToolResultErrorTests;

namespace McpIt.Runtime.Tests;

// #18: binary answers were decoded as UTF-8 text, corrupting them. They now become MCP content
// chosen by the response Content-Type.
public class ToolResultBinaryTests
{
    // PNG signature + bytes that are invalid UTF-8, so a text round-trip would corrupt them.
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0xFF, 0xFE, 0x00, 0x80];

    private static StubHandler Bytes(byte[] bytes, string contentType, HttpStatusCode status = HttpStatusCode.OK)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        return new StubHandler { StatusCode = status, Content = content };
    }

    private sealed class UnseekableBody(byte[] data) : System.IO.MemoryStream(data)
    {
        public override bool CanSeek => false;
        public long BytesRead { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = await base.ReadAsync(buffer, cancellationToken);
            BytesRead += count;
            return count;
        }
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 9)]
    public async Task Oversize_json_is_rejected_before_shaping(bool declared, int bytesRead)
    {
        var data = Encoding.UTF8.GetBytes("{\"id\":1,\"other\":42}");
        var stream = new UnseekableBody(data);
        var content = new StreamContent(stream);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json");
        if (declared)
            content.Headers.ContentLength = data.Length;
        var invoker = Invoker(new StubHandler { Content = content }, new McpEndpointsOptions { MaxTextBytes = 8 });
        var error = await Assert.ThrowsAsync<ModelContextProtocol.McpException>(() => Call(invoker, new McpToolOutputShape(null, ["id"], null)));
        Assert.Contains("MaxTextBytes", error.Message);
        Assert.Equal((long)bytesRead, stream.BytesRead);
    }

    [Theory]
    [InlineData("é", 2)]
    [InlineData("", 0)]
    [InlineData("unbounded", -1)]
    public async Task Text_limit_counts_bytes_and_permits_exact_fit(string body, int limit)
    {
        var result = await Call(Invoker(Bytes(Encoding.UTF8.GetBytes(body), "text/plain"),
            new McpEndpointsOptions { MaxTextBytes = limit }));
        Assert.Equal(body, TextOf(result));
    }

    [Fact]
    public async Task Unknown_size_binary_stops_at_the_first_byte_over_the_limit()
    {
        var stream = new UnseekableBody(Png);
        var content = new StreamContent(stream);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("image/png");
        var result = await Call(Invoker(new StubHandler { Content = content },
            new McpEndpointsOptions { MaxBinaryBytes = 4 }));
        Assert.Equal(5L, stream.BytesRead);
        Assert.Contains("at least 5 B", TextOf(result));
    }

    [Fact]
    public async Task Large_error_reads_a_bounded_prefix_and_displays_only_the_configured_length()
    {
        var stream = new UnseekableBody(Encoding.UTF8.GetBytes(new string('x', 200000)));
        var content = new StreamContent(stream);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("text/plain");
        var result = await Call(Invoker(new StubHandler { Content = content, StatusCode = HttpStatusCode.BadRequest },
            new McpEndpointsOptions { MaxErrorBodyLength = 4, ErrorDetail = McpErrorDetail.StatusAndBody }));
        Assert.True(stream.BytesRead < 200000);
        Assert.Equal("HTTP 400 Bad Request: xxxx... (truncated)", TextOf(result));
    }

    [Fact]
    public async Task An_image_answer_becomes_an_image_block_with_the_exact_bytes()
    {
        var result = await Call(Invoker(Bytes(Png, "image/png")));

        Assert.NotEqual(true, result.IsError);
        var image = Assert.IsType<ImageContentBlock>(Assert.Single(result.Content));
        Assert.Equal("image/png", image.MimeType);
        Assert.Equal(Png, image.DecodedData.ToArray());
        Assert.Equal(Convert.ToBase64String(Png), Encoding.UTF8.GetString(image.Data.Span));
    }

    [Fact]
    public async Task An_audio_answer_becomes_an_audio_block()
    {
        var result = await Call(Invoker(Bytes(Png, "audio/mpeg")));

        var audio = Assert.IsType<AudioContentBlock>(Assert.Single(result.Content));
        Assert.Equal("audio/mpeg", audio.MimeType);
        Assert.Equal(Png, audio.DecodedData.ToArray());
    }

    [Theory]
    [InlineData("application/pdf")]
    [InlineData("application/octet-stream")]
    [InlineData("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")]
    public async Task Other_binary_answers_become_an_embedded_blob_resource(string contentType)
    {
        var result = await Call(Invoker(Bytes(Png, contentType)));

        var embedded = Assert.IsType<EmbeddedResourceBlock>(Assert.Single(result.Content));
        var blob = Assert.IsType<BlobResourceContents>(embedded.Resource);
        Assert.Equal(contentType, blob.MimeType);
        Assert.Equal(Png, blob.DecodedData.ToArray());
        Assert.Equal("mcpit://endpoint/orders/7", blob.Uri);
    }

    [Theory]
    [InlineData("image/svg+xml", "<svg/>")]
    [InlineData("text/csv; charset=utf-8", "a,b\n1,2")]
    [InlineData("application/problem+json", "{\"a\":1}")]
    [InlineData("application/xml", "<a/>")]
    [InlineData("text/plain", "héllo")]
    public async Task Text_types_stay_text(string contentType, string body)
    {
        var result = await Call(Invoker(Bytes(Encoding.UTF8.GetBytes(body), contentType)));

        Assert.Equal(body, TextOf(result));
    }

    [Fact]
    public async Task Text_is_decoded_with_the_charset_of_the_answer()
    {
        var latin1 = Encoding.Latin1.GetBytes("café");

        var result = await Call(Invoker(Bytes(latin1, "text/plain; charset=iso-8859-1")));

        Assert.Equal("café", TextOf(result));
    }

    [Fact]
    public async Task A_binary_answer_over_MaxBinaryBytes_is_described_instead_of_returned()
    {
        var options = new McpEndpointsOptions { MaxBinaryBytes = 4 };

        var result = await Call(Invoker(Bytes(Png, "application/pdf"), options));

        Assert.NotEqual(true, result.IsError);
        Assert.Equal(
            "Binary response not returned: application/pdf, 12 B, over the McpEndpointsOptions.MaxBinaryBytes limit of 4 B.",
            TextOf(result));
    }

    [Fact]
    public async Task MaxBinaryBytes_zero_always_returns_the_description()
    {
        var options = new McpEndpointsOptions { MaxBinaryBytes = 0 };

        var result = await Call(Invoker(Bytes(new byte[2048], "image/png"), options));

        Assert.StartsWith("Binary response not returned: image/png, 2 KB", TextOf(result));
    }

    [Fact]
    public async Task Output_shaping_does_not_touch_binary_content()
    {
        var result = await Call(
            Invoker(Bytes(Png, "image/png")),
            new McpToolOutputShape(maxLength: 3, fields: ["id"], maxItems: 1));

        var image = Assert.IsType<ImageContentBlock>(Assert.Single(result.Content));
        Assert.Equal(Png, image.DecodedData.ToArray());
    }

    [Fact]
    public async Task A_binary_error_body_is_described_not_dumped()
    {
        var result = await Call(Invoker(Bytes(Png, "image/png", HttpStatusCode.InternalServerError)));

        Assert.True(result.IsError);
        Assert.Equal("HTTP 500 Internal Server Error: [binary image/png, 12 B]", TextOf(result));
    }

    [Fact]
    public async Task An_empty_binary_answer_is_an_empty_text()
    {
        var result = await Call(Invoker(Bytes([], "application/octet-stream")));

        Assert.Equal("", TextOf(result));
    }

    [Fact]
    public async Task The_legacy_string_InvokeAsync_still_decodes_everything_as_text()
    {
        var text = await Invoker(Bytes(Encoding.UTF8.GetBytes("abc"), "application/octet-stream"))
            .InvokeAsync("GET", "x", null, null, CancellationToken.None);

        Assert.Equal("abc", text);
    }
}
