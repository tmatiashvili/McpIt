using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;

namespace McpIt.Tool.Tests;

public class EndpointChecksTests
{
    private static readonly Uri Endpoint = new("https://example.test/mcp?token=private-value");

    [Fact]
    public async Task ReportsDuplicateNamesAndMissingDescriptionsWithoutDisclosingMetadata()
    {
        var findings = await Query("""
            [{"name":"private-value","inputSchema":{"type":"object"}},
             {"name":"private-value","description":"private-value","inputSchema":{"type":"object"}}]
            """);
        Assert.Contains(findings, f => f.Code == "MCPD201" && f.Message.Contains('2'));
        Assert.Contains(findings, f => f.Code == "MCPD202" && f.Severity == "error");
        Assert.Contains(findings, f => f.Code == "MCPD203" && f.Severity == "warning");
        Assert.All(findings, f => Assert.DoesNotContain("private-value", f.ToString()));
    }

    [Fact]
    public async Task RecognizesSearchOnlyInventoryWithoutInvokingSearch()
    {
        var findings = await Query("""
            [{"name":"search_tools","description":"Search","inputSchema":{"type":"object"}}]
            """);
        Assert.Contains(findings, f => f.Code == "MCPD204");
        Assert.All(findings, f => Assert.Equal("pass", f.Severity));
    }

    [Fact]
    public async Task WarnsOnEmptyInventory()
        => Assert.Equal("warning", Assert.Single(await Query("[]")).Severity);

    [Fact]
    public async Task RedactsServerFailureAndUrl()
    {
        var error = Assert.Single(await Query(null));
        Assert.Equal("error", error.Severity);
        Assert.DoesNotContain("private-value", error.ToString());
    }

    private static async Task<IReadOnlyList<Finding>> Query(string? tools)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var server = new Server(tools);
        using var http = new HttpClient(server);
        var findings = await EndpointChecks.InspectAsync(Endpoint, http, timeout.Token);
        Assert.False(server.InvocationAttempted);
        return findings;
    }

    private sealed class Server(string? tools) : HttpMessageHandler
    {
        public bool InvocationAttempted { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method != HttpMethod.Post)
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);

            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var rpc = doc.RootElement;
            var method = rpc.GetProperty("method").GetString();
            if (method == "notifications/initialized") return new HttpResponseMessage(HttpStatusCode.Accepted);
            if (method == "tools/call") InvocationAttempted = true;
            if (tools == null)
                return new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("private-value") };

            // Simulate an older server that requires the initialize handshake.
            if (method == "server/discover")
            {
                var error = new { code = -32601, message = "Method not found" };
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = rpc.GetProperty("id"), error }),
                        Encoding.UTF8, "application/json")
                };
            }
            object result = method switch
            {
                "initialize" => new
                {
                    protocolVersion = rpc.GetProperty("params").GetProperty("protocolVersion"),
                    capabilities = new { tools = new { } },
                    serverInfo = new { name = "test", version = "1" }
                },
                "tools/list" => new { tools = JsonSerializer.Deserialize<JsonElement>(tools) },
                _ => throw new InvalidOperationException()
            };
            var json = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = rpc.GetProperty("id"), result });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }
    }
}
