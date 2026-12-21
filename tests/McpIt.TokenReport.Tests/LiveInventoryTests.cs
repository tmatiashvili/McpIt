using System.Net;
using System.Text;
using System.Text.Json;

namespace McpIt.TokenReport.Tests;

public class LiveInventoryTests
{
    [Fact]
    public async Task ReadsAllPagesAfterInitializationOverSse()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var http = new HttpClient(new Server());
        var tools = await LiveInventory.ReadAsync(new Uri("https://example.test/mcp"), http, timeout.Token);
        Assert.Null(tools[0].OutputSchemaJson);
        Assert.Equal("""{"type":"object"}""", tools[1].OutputSchemaJson);
        Assert.Equal(new[] { "first", "second" }, tools.Select(t => t.Name));
    }

    private sealed class Server : HttpMessageHandler
    {
        private bool initialized;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Post)
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);

            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var rpc = doc.RootElement;
            var method = rpc.GetProperty("method").GetString();
            if (method == "notifications/initialized")
            {
                initialized = true;
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            }

            var id = rpc.GetProperty("id");
            // Simulate an older server that requires the initialize handshake.
            if (method == "server/discover")
            {
                var error = new { code = -32601, message = "Method not found" };
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, error }),
                        Encoding.UTF8, "application/json")
                };
            }
            if (method == "initialize")
            {
                var result = new
                {
                    protocolVersion = rpc.GetProperty("params").GetProperty("protocolVersion"),
                    capabilities = new { tools = new { } },
                    serverInfo = new { name = "test", version = "1" }
                };
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result }),
                        Encoding.UTF8, "application/json")
                };
            }

            Assert.True(initialized);
            Assert.Equal("tools/list", method);
            var second = rpc.TryGetProperty("params", out var args) &&
                         args.TryGetProperty("cursor", out var cursor) && cursor.GetString() == "more";
            var page = second
                ? """{"tools":[{"name":"second","inputSchema":{"type":"object"},"outputSchema":{"type":"object"}}]}"""
                : """{"tools":[{"name":"first","inputSchema":{"type":"object"}}],"nextCursor":"more"}""";
            var data = $$"""{"jsonrpc":"2.0","id":{{id.GetRawText()}},"result":{{page}}}""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"event: message\ndata: {data}\n\n", Encoding.UTF8, "text/event-stream")
            };
        }
    }
}
