using System.Text.Json;
using ModelContextProtocol.Client;

namespace McpIt.TokenReport;

/// <summary>Reads all pages of an MCP server's tool inventory.</summary>
public static class LiveInventory
{
    /// <summary>Initializes a session and lists tools over HTTP using the caller's HTTP client.</summary>
    public static async Task<IReadOnlyList<ToolDescriptor>> ReadAsync(
        Uri endpoint, HttpClient http, CancellationToken cancellationToken)
    {
        var transport = new HttpClientTransport(new HttpClientTransportOptions { Endpoint = endpoint }, http);
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: cancellationToken);
        // The SDK's high-level overload follows nextCursor automatically.
        var tools = await client.ListToolsAsync(cancellationToken: cancellationToken);
        return tools.Select(t => new ToolDescriptor(t.ProtocolTool.Name, t.ProtocolTool.Description,
            JsonSerializer.Serialize(t.ProtocolTool.InputSchema))
        {
            OutputSchemaJson = t.ProtocolTool.OutputSchema is { } output ? JsonSerializer.Serialize(output) : null
        }).ToArray();
    }
}
