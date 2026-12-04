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

    /// <summary>Error text for a body that cannot be serialized because reflection is disabled.</summary>
    internal static string MissingResolverMessage(System.Type? bodyType) =>
        "McpIt cannot serialize the loopback request body" +
        (bodyType is null ? "" : " of type '" + bodyType.FullName + "'") +
        ": reflection-based JSON serialization is disabled in this app (Native AOT or " +
        "JsonSerializerIsReflectionEnabledByDefault=false) and McpEndpointsOptions.SerializerOptions " +
        "has no TypeInfoResolver. Set SerializerOptions.TypeInfoResolver to a source-generated " +
        "JsonSerializerContext that has a [JsonSerializable] entry for every request-body type, e.g. " +
        "new JsonSerializerOptions(JsonSerializerDefaults.Web) { TypeInfoResolver = MyJsonContext.Default }.";
}
