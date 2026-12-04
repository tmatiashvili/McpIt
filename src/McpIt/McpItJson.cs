using System.Text.Json;

namespace McpIt;

/// <summary>Shared JSON settings for the loopback request body.</summary>
internal static class McpItJson
{
    /// <summary>
    /// <see cref="JsonSerializerDefaults.Web"/> (camelCase names, case-insensitive reads): the
    /// naming the MCP SDK uses for a tool's input schema and ASP.NET Core uses for model binding,
    /// so a body is sent with the same property names the agent saw in <c>tools/list</c>.
    /// Used when <see cref="McpEndpointsOptions.SerializerOptions"/> is <c>null</c>.
    /// </summary>
    internal static readonly JsonSerializerOptions WebDefaults = new(JsonSerializerDefaults.Web);
}
