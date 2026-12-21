using System.Text.Json;

namespace McpIt.TokenReport;

/// <summary>
/// Parses an MCP <c>tools/list</c> result JSON payload into <see cref="ToolDescriptor"/>s.
/// </summary>
public static class ToolListParser
{
    private static readonly JsonSerializerOptions CompactOptions = new()
    {
        WriteIndented = false,
    };

    /// <summary>
    /// Parses the <c>tools</c> array from a <c>tools/list</c> result.
    /// Reads <c>name</c> (required), <c>description</c> (optional), and re-serializes
    /// <c>inputSchema</c> to a compact JSON string (defaulting to <c>"{}"</c> when absent).
    /// </summary>
    /// <param name="toolsListJson">The JSON document containing a top-level <c>tools</c> array.</param>
    /// <returns>The parsed tool descriptors, in document order.</returns>
    /// <exception cref="ArgumentNullException">If <paramref name="toolsListJson"/> is null.</exception>
    /// <exception cref="JsonException">If the JSON is malformed.</exception>
    public static IReadOnlyList<ToolDescriptor> Parse(string toolsListJson)
    {
        ArgumentNullException.ThrowIfNull(toolsListJson);

        using var document = JsonDocument.Parse(toolsListJson, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var root = document.RootElement;

        var result = new List<ToolDescriptor>();

        if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("error", out _))
            throw new JsonException("Expected a successful tools/list response.");

        var payload = root.TryGetProperty("result", out var nested) ? nested : root;
        if (payload.ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty("tools", out var toolsElement) ||
            toolsElement.ValueKind != JsonValueKind.Array)
            throw new JsonException("Expected a tools array.");

        if (payload.TryGetProperty("nextCursor", out var cursor) && cursor.ValueKind != JsonValueKind.Null)
        {
            throw new JsonException("Incomplete tool list. Merge all pages or query the live URL.");
        }

        var snapshot = payload.TryGetProperty("snapshotVersion", out var version);
        if (snapshot && (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) ||
            number != ToolSnapshot.Version))
            throw new JsonException("Unsupported snapshotVersion.");

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var toolElement in toolsElement.EnumerateArray())
        {
            if (toolElement.ValueKind != JsonValueKind.Object ||
                !toolElement.TryGetProperty("name", out var nameElement) ||
                nameElement.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(nameElement.GetString()))
                throw new JsonException($"Expected a tool with a name at index {result.Count}.");

            var name = nameElement.GetString()!;

            if (!names.Add(name))
                throw new JsonException($"Duplicate tool name '{name}'.");

            string? description = null;
            if (toolElement.TryGetProperty("description", out var descElement))
            {
                if (descElement.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                    throw new JsonException($"Invalid description for {name}.");
                description = descElement.GetString();
            }

            var schemaJson = "{}";
            if (toolElement.TryGetProperty("inputSchema", out var schemaElement))
            {
                if (schemaElement.ValueKind != JsonValueKind.Object)
                    throw new JsonException($"Invalid inputSchema for {name}.");
                schemaJson = JsonSerializer.Serialize(schemaElement, CompactOptions);
            }
            else if (snapshot)
                throw new JsonException($"Missing inputSchema for {name}.");

            string? output = null;
            if (toolElement.TryGetProperty("outputSchema", out var outputElement) &&
                outputElement.ValueKind != JsonValueKind.Null)
            {
                if (outputElement.ValueKind != JsonValueKind.Object)
                    throw new JsonException($"Invalid outputSchema for {name}.");
                output = JsonSerializer.Serialize(outputElement, CompactOptions);
            }

            result.Add(new ToolDescriptor(name, description, schemaJson) { OutputSchemaJson = output });
        }

        return result;
    }
}
