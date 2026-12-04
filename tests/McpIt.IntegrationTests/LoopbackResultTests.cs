using System.ComponentModel;
using McpIt;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpIt.IntegrationTests;

// End-to-end checks of what a loopback call returns to an MCP client, on a real Kestrel app with
// the real MCP endpoint. The probe tool forwards to the registered IMcpEndpointInvoker exactly as
// a generated tool does, so these cover the invoker + SDK path that the agent actually sees.
public class LoopbackResultTests
{
    [McpServerToolType]
    public sealed class ProbeTools
    {
        [McpServerTool(Name = "probe"), Description("Calls GET {path} on this app.")]
        public static Task<CallToolResult> Probe(IMcpEndpointInvoker invoker, string path, CancellationToken cancellationToken = default)
            => invoker.InvokeToolAsync("GET", path, null, null, null, null, cancellationToken);
    }

    private static async Task<(WebApplication App, McpClient Client)> StartAsync(Action<McpEndpointsOptions> configure)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddMcpEndpoints(configure);
        builder.Services.AddMcpServer()
            .WithHttpTransport(o => o.Stateless = true)
            .WithTools<ProbeTools>();

        var app = builder.Build();
        app.MapGet("/slow", async (CancellationToken ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return "late";
        });
        app.MapGet("/problem", () => Results.Problem(statusCode: 400, detail: "month must be 1-12"));
        app.MapGet("/banner.png", () => Results.Bytes(Png, "image/png"));
        app.MapGet("/report.pdf", () => Results.Bytes(Pdf, "application/pdf"));
        app.MapGet("/data.csv", () => Results.Text("id,name\n1,Ada", "text/csv"));
        app.MapMcp("/mcp");
        await app.StartAsync();

        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(new Uri(app.Urls.First()), "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
        });
        var client = await McpClient.CreateAsync(transport);
        return (app, client);
    }

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0xFF, 0xFE, 0x00, 0x80];
    private static readonly byte[] Pdf = [0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x37, 0x0A, 0xE2, 0xE3, 0xCF, 0xD3];

    private static async Task<CallToolResult> Probe(McpClient client, string path) =>
        await client.CallToolAsync("probe", new Dictionary<string, object?> { ["path"] = path });

    private static string TextOf(CallToolResult result) =>
        Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    [Fact]
    public async Task A_timed_out_loopback_call_tells_the_agent_it_timed_out_and_may_still_complete()
    {
        var (app, client) = await StartAsync(o => o.Timeout = TimeSpan.FromMilliseconds(300));
        await using var _ = app;
        await using var __ = client;

        var result = await Probe(client, "slow");

        Assert.True(result.IsError);
        var text = TextOf(result);
        Assert.Contains("did not answer within 300 ms", text);
        Assert.Contains("may still complete", text);
    }

    [Fact]
    public async Task A_problem_answer_reaches_the_agent_as_an_error_with_status_and_detail()
    {
        var (app, client) = await StartAsync(_ => { });
        await using var _ = app;
        await using var __ = client;

        var result = await Probe(client, "problem");

        Assert.True(result.IsError);
        var text = TextOf(result);
        Assert.StartsWith("HTTP 400 Bad Request: {", text);
        Assert.Contains("month must be 1-12", text);
    }

    [Fact]
    public async Task With_ThrowOnUnsuccessfulResponse_the_agent_still_gets_status_and_detail()
    {
        // McpEndpointInvocationException is an McpException, so the SDK passes its message through
        // instead of "An error occurred invoking 'probe'".
        var (app, client) = await StartAsync(o => o.ThrowOnUnsuccessfulResponse = true);
        await using var _ = app;
        await using var __ = client;

        var result = await Probe(client, "problem");

        Assert.True(result.IsError);
        var text = TextOf(result);
        Assert.Contains("HTTP 400 Bad Request", text);
        Assert.Contains("month must be 1-12", text);
    }

    [Fact]
    public async Task ErrorDetail_Status_keeps_the_body_from_the_agent()
    {
        var (app, client) = await StartAsync(o => o.ErrorDetail = McpErrorDetail.Status);
        await using var _ = app;
        await using var __ = client;

        var result = await Probe(client, "problem");

        Assert.True(result.IsError);
        Assert.Equal("HTTP 400 Bad Request", TextOf(result));
    }

    [Fact]
    public async Task An_image_answer_reaches_the_agent_as_an_image_with_the_exact_bytes()
    {
        var (app, client) = await StartAsync(_ => { });
        await using var _ = app;
        await using var __ = client;

        var result = await Probe(client, "banner.png");

        Assert.NotEqual(true, result.IsError);
        var image = Assert.IsType<ImageContentBlock>(Assert.Single(result.Content));
        Assert.Equal("image/png", image.MimeType);
        Assert.Equal(Png, image.DecodedData.ToArray());
    }

    [Fact]
    public async Task A_pdf_answer_reaches_the_agent_as_an_embedded_blob()
    {
        var (app, client) = await StartAsync(_ => { });
        await using var _ = app;
        await using var __ = client;

        var result = await Probe(client, "report.pdf");

        var embedded = Assert.IsType<EmbeddedResourceBlock>(Assert.Single(result.Content));
        var blob = Assert.IsType<BlobResourceContents>(embedded.Resource);
        Assert.Equal("application/pdf", blob.MimeType);
        Assert.Equal(Pdf, blob.DecodedData.ToArray());
    }

    [Fact]
    public async Task A_csv_answer_stays_text()
    {
        var (app, client) = await StartAsync(_ => { });
        await using var _ = app;
        await using var __ = client;

        var result = await Probe(client, "data.csv");

        Assert.Equal("id,name\n1,Ada", TextOf(result));
    }
}
