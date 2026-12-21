using System;

namespace McpIt;

/// <summary>
/// What a loopback endpoint call answered: status, content type and body. Returned by
/// <see cref="HttpClientMcpEndpointInvoker.SendAsync(string, string, string?, string?, System.Threading.CancellationToken)"/>
/// and turned into the MCP tool result by <see cref="McpToolResults.Create"/>.
/// </summary>
public sealed class McpEndpointResponse
{
    // Used only for generated tool calls. Public SendAsync always returns the full body.
    internal long? OmittedBinarySize { get; init; }
    internal bool Truncated { get; init; }

    /// <summary>The HTTP method of the call, for example <c>GET</c>.</summary>
    public string HttpMethod { get; init; } = "GET";

    /// <summary>
    /// The path of the call relative to the app, with a leading <c>/</c> and without the query
    /// string or host (for example <c>/api/orders/7</c>).
    /// </summary>
    public string RequestPath { get; init; } = "/";

    /// <summary>
    /// The absolute URL of the call, query string included, for <see cref="McpEndpointInvocationException.RequestUrl"/>.
    /// Not shown to the agent.
    /// </summary>
    internal string RequestUrl { get; init; } = "";

    /// <summary>The HTTP status code.</summary>
    public int StatusCode { get; init; }

    /// <summary>The reason phrase, for example <c>Not Found</c>; <c>null</c> when unknown.</summary>
    public string? ReasonPhrase { get; init; }

    /// <summary>
    /// The media type of the body without parameters, in lower case (for example
    /// <c>application/json</c> or <c>image/png</c>); <c>null</c> when the answer had no
    /// <c>Content-Type</c>.
    /// </summary>
    public string? MediaType { get; init; }

    /// <summary>
    /// The body decoded as text (using the <c>charset</c> of the answer, UTF-8 by default) when the
    /// media type is textual (see <see cref="IsTextMediaType"/>); <c>null</c> for a binary body,
    /// which is in <see cref="Body"/> instead.
    /// </summary>
    public string? Text { get; init; }

    /// <summary>The raw bytes of a binary body; empty when the body is text (<see cref="Text"/>).</summary>
    public ReadOnlyMemory<byte> Body { get; init; }

    /// <summary><c>true</c> when <see cref="StatusCode"/> is in the 2xx range.</summary>
    public bool IsSuccessStatusCode => StatusCode is >= 200 and <= 299;

    /// <summary><c>true</c> when the body is text (<see cref="Text"/> is set).</summary>
    public bool IsText => Text is not null;

    /// <summary>
    /// Whether a body of <paramref name="mediaType"/> is returned to the agent as text: no media type
    /// (unknown, kept as text as before), <c>text/*</c>, JSON, XML (including <c>image/svg+xml</c>),
    /// YAML, JavaScript, form data, GraphQL and NDJSON. Everything else, for example images, audio,
    /// PDF, office formats and <c>application/octet-stream</c>, is binary.
    /// </summary>
    public static bool IsTextMediaType(string? mediaType)
    {
        if (string.IsNullOrEmpty(mediaType))
            return true;

        var mt = mediaType!.Trim().ToLowerInvariant();
        if (mt.StartsWith("text/", StringComparison.Ordinal))
            return true;
        if (mt.EndsWith("+json", StringComparison.Ordinal) || mt.EndsWith("+xml", StringComparison.Ordinal) ||
            mt.EndsWith("+yaml", StringComparison.Ordinal))
            return true;

        return mt switch
        {
            "application/json" or "application/xml" or "application/javascript" or "application/ecmascript" or
            "application/x-javascript" or "application/x-www-form-urlencoded" or "application/yaml" or
            "application/x-yaml" or "application/graphql" or "application/x-ndjson" or "application/ndjson" or
            "application/jsonl" or "application/csv" or "application/sql" => true,
            _ => false,
        };
    }
}
