using System;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace McpIt;

/// <summary>
/// Loopback invoker contract. The generated tool classes depend on this interface so they
/// remain decoupled from the <see cref="HttpClientMcpEndpointInvoker"/> implementation.
/// </summary>
public interface IMcpEndpointInvoker
{
    /// <summary>Invokes the loopback endpoint with a pre-serialized JSON body string.</summary>
    Task<string> InvokeAsync(
        string httpMethod,
        string relativePath,
        string? queryString,
        string? jsonBody,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Invokes the loopback endpoint, serializing <paramref name="body"/> to JSON before sending.
    /// </summary>
    /// <param name="httpMethod">The HTTP verb (GET, POST, etc.).</param>
    /// <param name="relativePath">The path relative to the base address.</param>
    /// <param name="queryString">Optional query string (without the leading <c>?</c>).</param>
    /// <param name="body">The body object to serialize, or <c>null</c> when there is no body.</param>
    /// <param name="bodyType">The declared <see cref="Type"/> of <paramref name="body"/>. When <c>null</c>, no body is sent.</param>
    /// <param name="cancellationToken">Propagated cancellation token.</param>
    /// <remarks>
    /// The default interface implementation serializes the body reflectively via
    /// <see cref="JsonSerializer.Serialize(object?,Type,JsonSerializerOptions?)"/> with
    /// <see cref="JsonSerializerDefaults.Web"/> (camelCase, matching the tool's input schema), which is not
    /// Native-AOT or trim safe. Supply a <see cref="McpEndpointsOptions.SerializerOptions"/> instance
    /// backed by a source-generated <c>JsonSerializerContext</c> to use the reflection-free code path
    /// in <see cref="HttpClientMcpEndpointInvoker"/>. Custom <see cref="IMcpEndpointInvoker"/>
    /// implementations that override this member and avoid reflection are exempt from the warning.
    /// <para>
    /// Generated tools for actions with file uploads or <c>[FromForm]</c> arguments pass a
    /// <see cref="McpFormBody"/> with <paramref name="bodyType"/> <c>typeof(McpFormBody)</c>. The default
    /// implementation cannot send it and throws <see cref="NotSupportedException"/>; a custom invoker
    /// that supports such tools sends <see cref="McpFormBody.ToMultipartContent"/> itself.
    /// </para>
    /// </remarks>
    [RequiresUnreferencedCode(
        "The default body-serialization path uses JsonSerializer.Serialize(object, Type) which is " +
        "not trim safe. Set McpEndpointsOptions.SerializerOptions with a source-generated " +
        "JsonSerializerContext to use the reflection-free path in HttpClientMcpEndpointInvoker.")]
    [RequiresDynamicCode(
        "The default body-serialization path uses JsonSerializer.Serialize(object, Type) which " +
        "requires dynamic code generation. Set McpEndpointsOptions.SerializerOptions with a " +
        "source-generated JsonSerializerContext to use the reflection-free path in HttpClientMcpEndpointInvoker.")]
    Task<string> InvokeAsync(
        string httpMethod,
        string relativePath,
        string? queryString,
        object? body,
        Type? bodyType,
        CancellationToken cancellationToken = default)
    {
        // A form body cannot be sent through the JSON-string member; serializing it as JSON would
        // send the endpoint something it never binds.
        if (body is McpFormBody)
            throw new NotSupportedException(
                "This tool sends multipart/form-data (file uploads or [FromForm] arguments), which the " +
                GetType().FullName + " invoker does not support. Override the object-body InvokeAsync or " +
                "InvokeToolAsync and send McpFormBody.ToMultipartContent(...), or use HttpClientMcpEndpointInvoker.");
        string? jsonBody = (body is null || bodyType is null)
            ? null
            : JsonSerializer.Serialize(body, bodyType, McpItJson.WebDefaults);
        return InvokeAsync(httpMethod, relativePath, queryString, jsonBody, cancellationToken);
    }

    /// <summary>
    /// Invokes the loopback endpoint and returns the MCP tool result the agent receives. Generated
    /// tools call this member.
    /// </summary>
    /// <param name="httpMethod">The HTTP verb (GET, POST, etc.).</param>
    /// <param name="relativePath">The path relative to the base address.</param>
    /// <param name="queryString">Optional query string (without the leading <c>?</c>).</param>
    /// <param name="body">The body object to serialize, or <c>null</c> when there is no body.</param>
    /// <param name="bodyType">The declared <see cref="Type"/> of <paramref name="body"/>. When <c>null</c>, no body is sent.</param>
    /// <param name="output">The tool's <c>[McpToolOutput]</c> shaping, or <c>null</c>.</param>
    /// <param name="cancellationToken">The MCP request's cancellation token.</param>
    /// <remarks>
    /// <see cref="HttpClientMcpEndpointInvoker"/> returns a non-2xx answer as an error result with
    /// status, reason and body (see <see cref="McpEndpointsOptions.ErrorDetail"/>). The default
    /// implementation, used by custom invokers written before this member existed, calls the
    /// object-body <c>InvokeAsync</c> overload and returns its text, shaped by
    /// <paramref name="output"/>, as a successful result, as generated tools did before; a JSON
    /// answer is also returned as <c>structuredContent</c> when <paramref name="output"/> asks for it.
    /// <para>
    /// Both apply the tool's <see cref="McpToolOutputShape.Timeout"/> (<c>[McpTool(TimeoutSeconds)]</c>,
    /// 1.8.0+): the token passed on is linked to <paramref name="cancellationToken"/> and also cancels
    /// when the limit elapses, which then surfaces as an <c>McpException</c> naming the limit. A custom
    /// invoker honours it as long as it passes the token to its HTTP call.
    /// </para>
    /// </remarks>
    [RequiresUnreferencedCode(
        "The default body-serialization path uses JsonSerializer.Serialize(object, Type) which is " +
        "not trim safe. Set McpEndpointsOptions.SerializerOptions with a source-generated " +
        "JsonSerializerContext to use the reflection-free path in HttpClientMcpEndpointInvoker.")]
    [RequiresDynamicCode(
        "The default body-serialization path uses JsonSerializer.Serialize(object, Type) which " +
        "requires dynamic code generation. Set McpEndpointsOptions.SerializerOptions with a " +
        "source-generated JsonSerializerContext to use the reflection-free path in HttpClientMcpEndpointInvoker.")]
    async Task<CallToolResult> InvokeToolAsync(
        string httpMethod,
        string relativePath,
        string? queryString,
        object? body,
        Type? bodyType,
        McpToolOutputShape? output,
        CancellationToken cancellationToken = default)
    {
        // The tool's own limit (#27), as in HttpClientMcpEndpointInvoker: a linked token, so the MCP
        // request's cancellation still propagates as a cancellation.
        var limit = LoopbackTimeout.Of(output);
        using var toolCts = LoopbackTimeout.Start(limit, cancellationToken);
        string text;
        try
        {
            text = await InvokeAsync(httpMethod, relativePath, queryString, body, bodyType, toolCts?.Token ?? cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (toolCts is { IsCancellationRequested: true } && !cancellationToken.IsCancellationRequested)
        {
            throw new McpException(LoopbackTimeout.ToolLimitMessage(httpMethod, relativePath.TrimStart('/'), limit!.Value), ex);
        }
        return McpToolResults.FromText(text, mediaType: null, output);
    }
}
