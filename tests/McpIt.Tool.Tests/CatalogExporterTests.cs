using System.Text.Json;
using McpIt.TokenReport;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol.Server;

namespace McpIt.Tool.Tests
{
    public class CatalogExporterTests
    {
        [Fact]
        public void SerializesUnlistedAndPinnedToolsWithSdkContracts()
        {
            var json = CatalogExporter.Serialize(typeof(CatalogExporterTests).Assembly);
            Assert.Equal(json, CatalogExporter.Serialize(typeof(CatalogExporterTests).Assembly));
            Assert.Equal(["hidden", "pinned"], ToolListParser.Parse(json).Select(t => t.Name));
            using var document = JsonDocument.Parse(json);
            var tools = document.RootElement.GetProperty("tools");
            Assert.True(tools[1].GetProperty("alwaysListed").GetBoolean());
            var hidden = tools[0];
            Assert.False(hidden.GetProperty("alwaysListed").GetBoolean());
            Assert.Equal("orders.read", hidden.GetProperty("requiredScope").GetString());
            Assert.True(hidden.GetProperty("idempotent").GetBoolean());
            Assert.True(hidden.GetProperty("estimatedTokens").GetInt32() > 0);
            Assert.Equal(["id"], hidden.GetProperty("inputSchema").GetProperty("properties")
                .EnumerateObject().Select(p => p.Name));
            Assert.True(hidden.GetProperty("outputSchema").GetProperty("properties").TryGetProperty("count", out _));
        }
    }
}

// Mirror the generated surface. None of these methods may run during export.
namespace McpIt
{
    public interface IMcpEndpointInvoker { }
}

namespace McpIt.Generated
{
    internal static class McpItToolCatalog
    {
        public static object[] Tools => [
            new { Name = "pinned", AlwaysListed = true },
            new { Name = "hidden", AlwaysListed = false }
        ];
    }

    public record Orders(int Count);

    [McpServerToolType]
    public static class Hidden
    {
        internal const string RequiredScope = "orders.read";

        [McpServerTool(Name = "hidden", Idempotent = true, UseStructuredContent = true, OutputSchemaType = typeof(Orders))]
        public static Orders Invoke(IMcpEndpointInvoker invoker, IHttpContextAccessor accessor, int id)
            => throw new NotSupportedException();
    }

    [McpServerToolType]
    public static class Pinned
    {
        [McpServerTool(Name = "pinned")]
        public static string Invoke(IMcpEndpointInvoker invoker) => throw new NotSupportedException();
    }
}
