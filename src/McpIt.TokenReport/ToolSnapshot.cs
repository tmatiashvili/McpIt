using System.Text;
using System.Text.Json;

namespace McpIt.TokenReport;

/// <summary>Deterministic snapshots of advertised MCP tool contracts.</summary>
public static class ToolSnapshot
{
    internal const int Version = 1;

    /// <summary>Writes a versioned inventory in ordinal tool name order.</summary>
    public static string Serialize(IEnumerable<ToolDescriptor> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        using var stream = new MemoryStream();
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n" });
        writer.WriteStartObject();
        writer.WriteNumber("snapshotVersion", Version);
        writer.WriteStartArray("tools");
        string? previous = null;
        foreach (var tool in tools.OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(tool.Name))
                throw new JsonException("Expected a tool name.");
            if (previous == tool.Name)
                throw new JsonException($"Duplicate tool name '{tool.Name}'.");
            previous = tool.Name;
            writer.WriteStartObject();
            writer.WriteString("name", tool.Name);
            writer.WriteString("description", tool.Description);
            WriteSchema(writer, "inputSchema", tool.InputSchemaJson);
            if (tool.OutputSchemaJson is { } output)
                WriteSchema(writer, "outputSchema", output);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Sorts JSON object keys recursively while retaining array order.</summary>
    public static string Canonicalize(string json)
    {
        using var stream = new MemoryStream();
        using var writer = new Utf8JsonWriter(stream);
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
        WriteSorted(writer, document.RootElement);
        writer.Flush();
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteSchema(Utf8JsonWriter writer, string name, string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new JsonException($"Expected an object for {name}.");
        writer.WritePropertyName(name);
        WriteSorted(writer, document.RootElement);
    }

    private static void WriteSorted(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteSorted(writer, property.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                    WriteSorted(writer, item);
                writer.WriteEndArray();
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }
}
