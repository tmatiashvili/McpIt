namespace McpIt;

/// <summary>
/// The output settings of a generated tool, passed to <see cref="IMcpEndpointInvoker.InvokeToolAsync"/>:
/// its <c>[McpToolOutput]</c> shaping, applied by <see cref="OutputShaper"/> to successful text and
/// JSON answers only (error bodies and binary content are not shaped), and whether a successful JSON
/// answer is also returned as <c>structuredContent</c> (<see cref="StructuredContent"/>).
/// </summary>
public sealed class McpToolOutputShape
{
    /// <summary>Creates the shape. Every argument is optional (<c>null</c> = not set).</summary>
    /// <param name="maxLength">Maximum length of the answer text, in characters.</param>
    /// <param name="fields">JSON field paths to keep (see <see cref="OutputShaper"/>).</param>
    /// <param name="maxItems">Maximum number of items kept from a JSON array answer.</param>
    public McpToolOutputShape(int? maxLength, string[]? fields, int? maxItems)
        : this(maxLength, fields, maxItems, McpStructuredContent.None)
    {
    }

    /// <summary>Creates the shape with a <see cref="StructuredContent"/> mode.</summary>
    /// <param name="maxLength">Maximum length of the answer text, in characters.</param>
    /// <param name="fields">JSON field paths to keep (see <see cref="OutputShaper"/>).</param>
    /// <param name="maxItems">Maximum number of items kept from a JSON array answer.</param>
    /// <param name="structuredContent">How a successful JSON answer is returned as <c>structuredContent</c>.
    /// Ignored when any shaping is set, since a shaped answer no longer matches the tool's output schema.</param>
    public McpToolOutputShape(int? maxLength, string[]? fields, int? maxItems, McpStructuredContent structuredContent)
    {
        MaxLength = maxLength;
        Fields = fields;
        MaxItems = maxItems;
        StructuredContent = structuredContent;
    }

    /// <summary>
    /// How a successful JSON answer is returned as <c>structuredContent</c> next to the text block
    /// (issue #22). <see cref="McpStructuredContent.None"/> unless the tool lists an <c>outputSchema</c>.
    /// </summary>
    public McpStructuredContent StructuredContent { get; }

    /// <summary><c>true</c> when <see cref="MaxLength"/>, <see cref="Fields"/> or <see cref="MaxItems"/> is set.</summary>
    public bool HasShaping => MaxLength.HasValue || Fields is { Length: > 0 } || MaxItems.HasValue;

    /// <summary>Maximum length of the answer text, in characters.</summary>
    public int? MaxLength { get; }

    /// <summary>JSON field paths to keep.</summary>
    public string[]? Fields { get; }

    /// <summary>Maximum number of items kept from a JSON array answer.</summary>
    public int? MaxItems { get; }

    /// <summary>
    /// The tool's own loopback time limit from <c>[McpTool(TimeoutSeconds = n)]</c> (issue #27, 1.8.0+),
    /// or <c>null</c> to rely on <see cref="McpEndpointsOptions.Timeout"/> alone. Not part of the output
    /// shaping (<see cref="HasShaping"/>); it travels here so <see cref="IMcpEndpointInvoker"/> keeps its
    /// signature.
    /// <para>
    /// <see cref="HttpClientMcpEndpointInvoker"/> and the default
    /// <see cref="IMcpEndpointInvoker.InvokeToolAsync"/> implementation cancel the call through a linked
    /// token when it elapses and throw an <c>McpException</c> naming the limit. The <c>HttpClient</c>
    /// timeout stays the upper bound. Zero, negative and <see cref="System.Threading.Timeout.InfiniteTimeSpan"/>
    /// values set no limit.
    /// </para>
    /// </summary>
    public System.TimeSpan? Timeout { get; init; }

    /// <summary>Applies the shape to <paramref name="text"/> with <see cref="OutputShaper.Shape(string, int?, string[], int?)"/>.</summary>
    public string Apply(string text) => OutputShaper.Shape(text, MaxLength, Fields, MaxItems);
}
