namespace McpIt;

/// <summary>
/// The <c>[McpToolOutput]</c> settings of a generated tool, passed to
/// <see cref="IMcpEndpointInvoker.InvokeToolAsync"/>. Applied by <see cref="OutputShaper"/> to
/// successful text and JSON answers only; error bodies and binary content are not shaped.
/// </summary>
public sealed class McpToolOutputShape
{
    /// <summary>Creates the shape. Every argument is optional (<c>null</c> = not set).</summary>
    /// <param name="maxLength">Maximum length of the answer text, in characters.</param>
    /// <param name="fields">JSON field paths to keep (see <see cref="OutputShaper"/>).</param>
    /// <param name="maxItems">Maximum number of items kept from a JSON array answer.</param>
    public McpToolOutputShape(int? maxLength, string[]? fields, int? maxItems)
    {
        MaxLength = maxLength;
        Fields = fields;
        MaxItems = maxItems;
    }

    /// <summary>Maximum length of the answer text, in characters.</summary>
    public int? MaxLength { get; }

    /// <summary>JSON field paths to keep.</summary>
    public string[]? Fields { get; }

    /// <summary>Maximum number of items kept from a JSON array answer.</summary>
    public int? MaxItems { get; }

    /// <summary>Applies the shape to <paramref name="text"/> with <see cref="OutputShaper.Shape(string, int?, string[], int?)"/>.</summary>
    public string Apply(string text) => OutputShaper.Shape(text, MaxLength, Fields, MaxItems);
}
