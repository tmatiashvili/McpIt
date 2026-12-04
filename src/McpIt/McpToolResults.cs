using System;
using System.Globalization;
using ModelContextProtocol.Protocol;

namespace McpIt;

/// <summary>
/// Turns a loopback answer (<see cref="McpEndpointResponse"/>) into the MCP tool result the agent
/// receives. Used by <see cref="HttpClientMcpEndpointInvoker.InvokeToolAsync"/>; public so custom
/// <see cref="IMcpEndpointInvoker"/> implementations can return the same results.
/// </summary>
public static class McpToolResults
{
    /// <summary>
    /// Builds the tool result for <paramref name="response"/>:
    /// <list type="bullet">
    ///   <item>non-2xx: an error result (<c>isError: true</c>) whose text is
    ///   <see cref="FormatError"/>;</item>
    ///   <item>2xx text or JSON: one text block, shaped by <paramref name="output"/> when given;</item>
    ///   <item>2xx <c>image/*</c>: an image block (base64 data and MIME type);</item>
    ///   <item>2xx <c>audio/*</c>: an audio block;</item>
    ///   <item>2xx other binary content (PDF, office formats, <c>application/octet-stream</c>): an
    ///   embedded resource with a base64 blob and the MIME type;</item>
    ///   <item>2xx binary content larger than <see cref="McpEndpointsOptions.MaxBinaryBytes"/>: a short
    ///   text naming the type and size instead of the bytes.</item>
    /// </list>
    /// </summary>
    /// <param name="response">The endpoint's answer.</param>
    /// <param name="output">The tool's <c>[McpToolOutput]</c> settings, or <c>null</c>.</param>
    /// <param name="options">The McpIt options (<see cref="McpEndpointsOptions.ErrorDetail"/>,
    /// <see cref="McpEndpointsOptions.MaxErrorBodyLength"/>, <see cref="McpEndpointsOptions.MaxBinaryBytes"/>).</param>
    public static CallToolResult Create(McpEndpointResponse response, McpToolOutputShape? output, McpEndpointsOptions options)
    {
        if (response is null) throw new ArgumentNullException(nameof(response));
        if (options is null) throw new ArgumentNullException(nameof(options));

        if (!response.IsSuccessStatusCode)
            return Error(FormatError(response, options));

        if (response.Text is { } text)
            return Text(output is null ? text : output.Apply(text));

        return Binary(response, options);
    }

    private static CallToolResult Binary(McpEndpointResponse response, McpEndpointsOptions options)
    {
        var mediaType = response.MediaType ?? "application/octet-stream";
        var length = response.Body.Length;

        if (length == 0)
            return Text(string.Empty);

        if (length > options.MaxBinaryBytes)
            return Text(
                "Binary response not returned: " + mediaType + ", " + FormatSize(length) +
                ", over the McpEndpointsOptions.MaxBinaryBytes limit of " + FormatSize(Math.Max(0, options.MaxBinaryBytes)) + ".");

        ContentBlock block;
        if (mediaType.StartsWith("image/", StringComparison.Ordinal))
            block = ImageContentBlock.FromBytes(response.Body, mediaType);
        else if (mediaType.StartsWith("audio/", StringComparison.Ordinal))
            block = AudioContentBlock.FromBytes(response.Body, mediaType);
        else
            block = new EmbeddedResourceBlock
            {
                Resource = BlobResourceContents.FromBytes(response.Body, "mcpit://endpoint" + response.RequestPath, mediaType),
            };

        return new CallToolResult { Content = [block] };
    }

    /// <summary>A successful result with one text block.</summary>
    public static CallToolResult Text(string text) => new()
    {
        Content = [new TextContentBlock { Text = text }],
    };

    /// <summary>An error result (<c>isError: true</c>) with one text block.</summary>
    public static CallToolResult Error(string text) => new()
    {
        Content = [new TextContentBlock { Text = text }],
        IsError = true,
    };

    /// <summary>
    /// The text that describes a failed answer, following <see cref="McpEndpointsOptions.ErrorDetail"/>:
    /// <c>HTTP 400 Bad Request: {body}</c> (body capped at <see cref="McpEndpointsOptions.MaxErrorBodyLength"/>),
    /// <c>HTTP 400 Bad Request</c>, or a generic message.
    /// </summary>
    public static string FormatError(McpEndpointResponse response, McpEndpointsOptions options)
    {
        if (response is null) throw new ArgumentNullException(nameof(response));
        if (options is null) throw new ArgumentNullException(nameof(options));

        if (options.ErrorDetail == McpErrorDetail.None)
            return "The endpoint call failed.";

        var reason = string.IsNullOrWhiteSpace(response.ReasonPhrase)
            ? Microsoft.AspNetCore.WebUtilities.ReasonPhrases.GetReasonPhrase(response.StatusCode)
            : response.ReasonPhrase;
        var status = "HTTP " + response.StatusCode.ToString(CultureInfo.InvariantCulture) +
            (string.IsNullOrEmpty(reason) ? "" : " " + reason);

        if (options.ErrorDetail != McpErrorDetail.StatusAndBody)
            return status;

        var body = DescribeBody(response, options.MaxErrorBodyLength);
        return body.Length == 0 ? status : status + ": " + body;
    }

    private static string DescribeBody(McpEndpointResponse response, int maxLength)
    {
        if (response.Text is null)
            return response.Body.Length == 0
                ? string.Empty
                : "[binary " + (response.MediaType ?? "content") + ", " + FormatSize(response.Body.Length) + "]";

        var text = response.Text.Trim();
        if (maxLength < 0 || text.Length <= maxLength)
            return text;
        return text.Substring(0, maxLength) + "... (truncated, " +
            text.Length.ToString(CultureInfo.InvariantCulture) + " chars)";
    }

    internal static string FormatSize(long bytes)
    {
        var inv = CultureInfo.InvariantCulture;
        if (bytes < 1024)
            return bytes.ToString(inv) + " B";
        if (bytes < 1024 * 1024)
            return (bytes / 1024.0).ToString("0.#", inv) + " KB";
        return (bytes / (1024.0 * 1024.0)).ToString("0.#", inv) + " MB";
    }
}
