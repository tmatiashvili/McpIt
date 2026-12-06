using System.ComponentModel;
using System.Text.Json.Serialization;

namespace McpIt;

/// <summary>
/// The output schema of a tool whose endpoint returns a collection: <c>{"result": [...]}</c>.
/// Generated tools name it in <c>OutputSchemaType</c> so the listed schema is the object McpIt
/// returns as <c>structuredContent</c> (<see cref="McpStructuredContent.Array"/>) on every protocol
/// version. Without it, MCP C# SDK 2.x lists the bare array schema to clients on protocol
/// <c>2026-07-28</c> or later (SEP-2106), which the wrapped answer would not match.
/// </summary>
/// <typeparam name="T">The collection type the endpoint returns.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class McpCollectionResult<T>
{
    /// <summary>The endpoint's collection.</summary>
    [JsonPropertyName("result")]
    [JsonRequired]
    public T Result { get; init; } = default!;
}
