namespace McpIt;

/// <summary>
/// How a generated tool returns a successful JSON answer as MCP <c>structuredContent</c>, next to
/// the text block (issue #22). Set by the generator on tools whose action has a typed result and
/// therefore lists an <c>outputSchema</c>.
/// </summary>
public enum McpStructuredContent
{
    /// <summary>No structured content: the answer is returned as a text block only.</summary>
    None = 0,

    /// <summary>
    /// A JSON object answer is returned as <c>structuredContent</c> as it is. Any other answer
    /// (array, scalar, invalid or non-JSON text) is returned as text only.
    /// </summary>
    Object = 1,

    /// <summary>
    /// A JSON array answer is returned as <c>structuredContent</c> wrapped in an object,
    /// <c>{"result": [...]}</c>, because MCP structured content must be an object. This matches the
    /// <c>outputSchema</c> the MCP C# SDK lists for a collection result type. Any other answer is
    /// returned as text only.
    /// </summary>
    Array = 2,
}
