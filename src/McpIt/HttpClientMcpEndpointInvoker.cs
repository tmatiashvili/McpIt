using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace McpIt;

public sealed class HttpClientMcpEndpointInvoker : IMcpEndpointInvoker
{
    private readonly HttpClient _http;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly McpEndpointsOptions _options;

    public HttpClientMcpEndpointInvoker(
        HttpClient http,
        IHttpContextAccessor httpContextAccessor,
        McpEndpointsOptions options)
    {
        _http = http;
        _httpContextAccessor = httpContextAccessor;
        _options = options;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Returns the response body as text, whatever its status or content type, unless
    /// <see cref="McpEndpointsOptions.ThrowOnUnsuccessfulResponse"/> is on. Generated tools use
    /// <see cref="InvokeToolAsync"/> instead, which reports failures and binary content properly.
    /// </remarks>
    public async Task<string> InvokeAsync(
        string httpMethod,
        string relativePath,
        string? queryString,
        string? jsonBody,
        CancellationToken cancellationToken = default)
    {
        var response = await SendCoreAsync(httpMethod, relativePath, queryString, JsonContent(jsonBody), alwaysText: true, toolLimit: null, cancellationToken)
            .ConfigureAwait(false);
        ThrowIfConfigured(response);
        return response.Text ?? string.Empty;
    }

    /// <summary>
    /// Calls the endpoint and returns its answer (status, content type, body) without interpreting
    /// it. <see cref="McpEndpointsOptions.ThrowOnUnsuccessfulResponse"/> does not apply.
    /// </summary>
    public Task<McpEndpointResponse> SendAsync(
        string httpMethod,
        string relativePath,
        string? queryString,
        string? jsonBody,
        CancellationToken cancellationToken = default)
        => SendCoreAsync(httpMethod, relativePath, queryString, JsonContent(jsonBody), alwaysText: false, toolLimit: null, cancellationToken);

    /// <summary>
    /// Serializes <paramref name="body"/> like the object-body <c>InvokeAsync</c> overload, calls the
    /// endpoint and returns its answer without interpreting it. A <see cref="McpFormBody"/> is sent as
    /// <c>multipart/form-data</c> (see <see cref="McpFormBody.ToMultipartContent"/>) without reflection.
    /// </summary>
    [RequiresUnreferencedCode(
        "Body serialization falls back to JsonSerializer.Serialize(object, Type) when " +
        "McpEndpointsOptions.SerializerOptions has no TypeInfoResolver. Set SerializerOptions with a source-generated " +
        "JsonSerializerContext to use the reflection-free code path.")]
    [RequiresDynamicCode(
        "Body serialization falls back to JsonSerializer.Serialize(object, Type) when " +
        "McpEndpointsOptions.SerializerOptions has no TypeInfoResolver. Set SerializerOptions with a source-generated " +
        "JsonSerializerContext to use the reflection-free code path.")]
    public Task<McpEndpointResponse> SendAsync(
        string httpMethod,
        string relativePath,
        string? queryString,
        object? body,
        Type? bodyType,
        CancellationToken cancellationToken = default)
        => SendBodyAsync(httpMethod, relativePath, queryString, body, bodyType, toolLimit: null, cancellationToken);

    [RequiresUnreferencedCode("See InvokeAsync(string, string, string?, object?, Type?, CancellationToken).")]
    [RequiresDynamicCode("See InvokeAsync(string, string, string?, object?, Type?, CancellationToken).")]
    private Task<McpEndpointResponse> SendBodyAsync(
        string httpMethod,
        string relativePath,
        string? queryString,
        object? body,
        Type? bodyType,
        TimeSpan? toolLimit,
        CancellationToken cancellationToken, bool toolResult = false)
        => body is McpFormBody form
            ? SendFormAsync(httpMethod, relativePath, queryString, form, alwaysText: false, toolLimit, cancellationToken, toolResult)
            : SendCoreAsync(httpMethod, relativePath, queryString, JsonContent(SerializeBody(body, bodyType)), alwaysText: false, toolLimit, cancellationToken, toolResult);

    /// <inheritdoc/>
    /// <remarks>
    /// A 2xx answer becomes a successful result, shaped by <paramref name="output"/>. A non-2xx answer
    /// becomes an error result (<c>isError: true</c>) whose text follows
    /// <see cref="McpEndpointsOptions.ErrorDetail"/>, or throws <see cref="McpEndpointInvocationException"/>
    /// when <see cref="McpEndpointsOptions.ThrowOnUnsuccessfulResponse"/> is on. See
    /// <see cref="McpToolResults.Create"/>. A <see cref="McpFormBody"/> body (file uploads and
    /// <c>[FromForm]</c> arguments) is sent as <c>multipart/form-data</c>.
    /// <para>
    /// A <see cref="McpToolOutputShape.Timeout"/> (<c>[McpTool(TimeoutSeconds)]</c>) limits this call
    /// through a token linked to <paramref name="cancellationToken"/>; when it elapses the call is
    /// abandoned with an <c>McpException</c> naming the limit. <see cref="McpEndpointsOptions.Timeout"/>
    /// (the <c>HttpClient</c> timeout) stays the upper bound. Cancelling <paramref name="cancellationToken"/>
    /// (the MCP request) still surfaces as an <see cref="OperationCanceledException"/>.
    /// </para>
    /// </remarks>
    [RequiresUnreferencedCode(
        "Body serialization falls back to JsonSerializer.Serialize(object, Type) when " +
        "McpEndpointsOptions.SerializerOptions has no TypeInfoResolver. Set SerializerOptions with a source-generated " +
        "JsonSerializerContext to use the reflection-free code path.")]
    [RequiresDynamicCode(
        "Body serialization falls back to JsonSerializer.Serialize(object, Type) when " +
        "McpEndpointsOptions.SerializerOptions has no TypeInfoResolver. Set SerializerOptions with a source-generated " +
        "JsonSerializerContext to use the reflection-free code path.")]
    public async Task<CallToolResult> InvokeToolAsync(
        string httpMethod,
        string relativePath,
        string? queryString,
        object? body,
        Type? bodyType,
        McpToolOutputShape? output,
        CancellationToken cancellationToken = default)
    {
        var response = await SendBodyAsync(httpMethod, relativePath, queryString, body, bodyType,
                LoopbackTimeout.Of(output), cancellationToken, toolResult: true)
            .ConfigureAwait(false);
        ThrowIfConfigured(response);
        return McpToolResults.Create(response, output, _options);
    }

    private void ThrowIfConfigured(McpEndpointResponse response)
    {
        if (_options.ThrowOnUnsuccessfulResponse && !response.IsSuccessStatusCode)
            throw new McpEndpointInvocationException(
                response.HttpMethod, response.RequestUrl, response.StatusCode, response.Text ?? string.Empty,
                McpToolResults.FormatError(response, _options));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// When <see cref="McpEndpointsOptions.SerializerOptions"/> is non-null the body is serialized
    /// via <c>options.GetTypeInfo(bodyType)</c> + <c>JsonSerializer.Serialize(body, typeInfo)</c>,
    /// a path that is free of <see cref="RequiresUnreferencedCodeAttribute"/> and
    /// <see cref="RequiresDynamicCodeAttribute"/>. When <see cref="McpEndpointsOptions.SerializerOptions"/>
    /// is null the reflective fallback is used with <see cref="JsonSerializerDefaults.Web"/>
    /// (camelCase), the same naming as the tool's input schema. This override is annotated to satisfy IL2046
    /// (the interface member carries <see cref="RequiresUnreferencedCodeAttribute"/>).
    /// </remarks>
    [RequiresUnreferencedCode(
        "Body serialization falls back to JsonSerializer.Serialize(object, Type) when " +
        "McpEndpointsOptions.SerializerOptions is null. Set SerializerOptions with a source-generated " +
        "JsonSerializerContext to use the reflection-free code path.")]
    [RequiresDynamicCode(
        "Body serialization falls back to JsonSerializer.Serialize(object, Type) when " +
        "McpEndpointsOptions.SerializerOptions is null. Set SerializerOptions with a source-generated " +
        "JsonSerializerContext to use the reflection-free code path.")]
    public Task<string> InvokeAsync(
        string httpMethod,
        string relativePath,
        string? queryString,
        object? body,
        Type? bodyType,
        CancellationToken cancellationToken = default)
        => body is McpFormBody form
            ? InvokeFormAsync(httpMethod, relativePath, queryString, form, cancellationToken)
            : InvokeAsync(httpMethod, relativePath, queryString, SerializeBody(body, bodyType), cancellationToken);

    private async Task<string> InvokeFormAsync(
        string httpMethod, string relativePath, string? queryString, McpFormBody form, CancellationToken cancellationToken)
    {
        var response = await SendFormAsync(httpMethod, relativePath, queryString, form, alwaysText: true, toolLimit: null, cancellationToken)
            .ConfigureAwait(false);
        ThrowIfConfigured(response);
        return response.Text ?? string.Empty;
    }

    private static Func<HttpContent?> JsonContent(string? jsonBody) =>
        () => jsonBody is null ? null : new StringContent(jsonBody, Encoding.UTF8, "application/json");

    // The multipart body is built (and resource URIs resolved, 1.8.0+) before the request: invalid
    // base64, an oversized upload or a failed resolve throws McpException (a tool error with the
    // reason) and nothing is sent.
    private async Task<McpEndpointResponse> SendFormAsync(
        string httpMethod, string relativePath, string? queryString, McpFormBody form, bool alwaysText,
        TimeSpan? toolLimit, CancellationToken cancellationToken, bool toolResult = false)
    {
        using var content = await form.ToMultipartContentAsync(_options, _httpContextAccessor.HttpContext, cancellationToken)
            .ConfigureAwait(false);
        return await SendCoreAsync(httpMethod, relativePath, queryString, () => content, alwaysText, toolLimit, cancellationToken, toolResult)
            .ConfigureAwait(false);
    }

    [RequiresUnreferencedCode("See InvokeAsync(string, string, string?, object?, Type?, CancellationToken).")]
    [RequiresDynamicCode("See InvokeAsync(string, string, string?, object?, Type?, CancellationToken).")]
    private string? SerializeBody(object? body, Type? bodyType)
    {
        string? jsonBody = null;

        if (body is not null && bodyType is not null)
        {
            if (_options.SerializerOptions is { TypeInfoResolver: not null } serOpts)
            {
                // AOT-clean path: user supplied a JsonSerializerContext-backed options instance.
                // JsonSerializerOptions.GetTypeInfo and JsonSerializer.Serialize(object?, JsonTypeInfo)
                // carry no [RequiresUnreferencedCode] / [RequiresDynamicCode] attributes.
                jsonBody = SerializeBodyWithOptions(body, bodyType, serOpts);
            }
            else if (_options.SerializerOptions is { } optionsWithoutResolver)
            {
                // Options without a TypeInfoResolver (typically set only to change naming): GetTypeInfo
                // would throw NotSupportedException, so use reflection-based metadata with the user's
                // settings, as JsonSerializer itself does (#12).
                jsonBody = SerializeBodyReflective(body, bodyType, optionsWithoutResolver);
            }
            else
            {
                // Reflective fallback: no options supplied. Isolated in a separate annotated method
                // so the rest of this class (and the McpIt project with IsAotCompatible=true)
                // stays analyzer-clean. The outer method is also annotated (IL2046 compliance),
                // so calling the annotated helper here produces no additional diagnostic.
                jsonBody = SerializeBodyReflective(body, bodyType, McpItJson.WebDefaults);
            }
        }

        return jsonBody;
    }

    /// <summary>
    /// AOT-clean serialization path. Uses <see cref="JsonSerializerOptions.GetTypeInfo"/> to
    /// retrieve a <see cref="System.Text.Json.Serialization.Metadata.JsonTypeInfo"/> from the
    /// user-supplied (typically source-generated) resolver, then serializes without reflection.
    /// Neither <c>GetTypeInfo</c> nor <c>JsonSerializer.Serialize(object?, JsonTypeInfo)</c>
    /// carries <see cref="RequiresUnreferencedCodeAttribute"/> or
    /// <see cref="RequiresDynamicCodeAttribute"/>.
    /// </summary>
    private static string SerializeBodyWithOptions(object body, Type bodyType, JsonSerializerOptions serOpts)
    {
        var typeInfo = serOpts.GetTypeInfo(bodyType);
        return JsonSerializer.Serialize(body, typeInfo);
    }

    /// <summary>
    /// Reflective serialization fallback used when <see cref="McpEndpointsOptions.SerializerOptions"/>
    /// is not configured, or is configured without a <c>TypeInfoResolver</c>. Isolated here so the
    /// enclosing class and all other methods stay analyzer-clean under IsAotCompatible=true. This
    /// method is only reached at runtime when the consumer has not supplied a source-generated
    /// <c>JsonSerializerContext</c>. When reflection-based serialization is disabled
    /// (<c>JsonSerializerIsReflectionEnabledByDefault=false</c>, the Native-AOT default) it throws an
    /// <see cref="InvalidOperationException"/> that names the fix instead of STJ's generic error.
    /// </summary>
    [RequiresUnreferencedCode(
        "Reflective JsonSerializer.Serialize(object, Type) may fail under trimming. " +
        "Set McpEndpointsOptions.SerializerOptions with a source-generated JsonSerializerContext " +
        "to eliminate this code path entirely.")]
    [RequiresDynamicCode(
        "Reflective JsonSerializer.Serialize(object, Type) requires dynamic code generation. " +
        "Set McpEndpointsOptions.SerializerOptions with a source-generated JsonSerializerContext " +
        "to eliminate this code path entirely.")]
    private static string SerializeBodyReflective(object body, Type bodyType, JsonSerializerOptions serOpts)
    {
        if (!JsonSerializer.IsReflectionEnabledByDefault)
            throw new InvalidOperationException(McpItJson.MissingResolverMessage(bodyType));
        return JsonSerializer.Serialize(body, bodyType, serOpts);
    }

    /// <summary>
    /// Copies the configured allowlist of headers (plus <c>Authorization</c> when
    /// <see cref="McpEndpointsOptions.ForwardAuthorization"/> is set) from the in-flight MCP request
    /// onto the loopback request, so protected endpoints still authenticate, and adds the caller's
    /// address when <see cref="McpEndpointsOptions.ForwardClientAddress"/> is set. No-op when there is
    /// no active HttpContext or nothing is configured to forward.
    /// </summary>
    private void ForwardHeaders(HttpRequestMessage request)
    {
        if (!_options.ForwardAuthorization && _options.ForwardedHeaders.Count == 0 && !_options.ForwardClientAddress)
            return;

        var context = _httpContextAccessor.HttpContext;
        if (context is null)
            return;

        var incoming = context.Request.Headers;
        foreach (var name in _options.ForwardedHeaders)
        {
            // ForwardClientAddress owns these two headers; copying them here as well would duplicate the chain.
            if (_options.ForwardClientAddress && IsClientAddressHeader(name))
                continue;
            CopyHeader(incoming, request, name);
        }

        // ForwardAuthorization is shorthand for adding "Authorization" to the allowlist; skip it if the
        // allowlist already covers it (ForwardedHeaders is case-insensitive) so it is not forwarded twice.
        if (_options.ForwardAuthorization && !_options.ForwardedHeaders.Contains("Authorization"))
            CopyHeader(incoming, request, "Authorization");

        if (_options.ForwardClientAddress)
            ForwardClientAddress(context, request);
    }

    private const string XForwardedFor = "X-Forwarded-For";
    private const string XRealIp = "X-Real-IP";

    private static bool IsClientAddressHeader(string name) =>
        string.Equals(name, XForwardedFor, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, XRealIp, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Appends the observed peer address of the MCP request to the incoming <c>X-Forwarded-For</c>
    /// chain and passes <c>X-Real-IP</c> through. Trust decisions are left to the app's
    /// <c>ForwardedHeadersMiddleware</c>; nothing is added when the remote address is unknown.
    /// </summary>
    private static void ForwardClientAddress(HttpContext context, HttpRequestMessage request)
    {
        var remote = context.Connection.RemoteIpAddress;
        if (remote is null)
            return;
        if (remote.IsIPv4MappedToIPv6)
            remote = remote.MapToIPv4();

        var incoming = context.Request.Headers;
        var chain = new List<string>();
        if (incoming.TryGetValue(XForwardedFor, out var existing))
        {
            foreach (var value in existing)
            {
                if (!string.IsNullOrWhiteSpace(value))
                    chain.Add(value!.Trim());
            }
        }
        chain.Add(remote.ToString());

        request.Headers.TryAddWithoutValidation(XForwardedFor, string.Join(", ", chain));

        CopyHeader(incoming, request, XRealIp);
    }

    private static void CopyHeader(IHeaderDictionary incoming, HttpRequestMessage request, string name)
    {
        if (incoming.TryGetValue(name, out var values) && values.Count > 0)
            request.Headers.TryAddWithoutValidation(name, (IEnumerable<string?>)values);
    }

    /// <summary>
    /// Resolves the absolute base URL for loopback calls: the explicitly configured
    /// <see cref="McpEndpointsOptions.BaseAddress"/> when set, otherwise the scheme + host of the
    /// in-flight MCP request (auto-detection).
    /// </summary>
    private string ResolveBaseUrl()
    {
        if (_options.BaseAddress is not null)
            return _options.BaseAddress.ToString().TrimEnd('/');

        var req = _httpContextAccessor.HttpContext?.Request
            ?? throw new InvalidOperationException(
                "McpIt could not determine the host automatically because there is no active " +
                "HttpContext (the tool was invoked outside of an HTTP request). Set " +
                "McpEndpointsOptions.BaseAddress explicitly in AddMcpEndpoints(...).");

        return $"{req.Scheme}://{req.Host.Value}{req.PathBase.Value}";
    }

    /// <summary>
    /// Shared HTTP dispatch core. Every public entry point funnels here after body serialization.
    /// Preserves the Wave-2 OpenTelemetry activity instrumentation. With <paramref name="alwaysText"/>
    /// the body is always decoded as text (the legacy string API); otherwise only textual media types
    /// are (see <see cref="McpEndpointResponse.IsTextMediaType"/>). <paramref name="toolLimit"/> is the
    /// tool's own time limit (#27), applied through a token linked to <paramref name="cancellationToken"/>.
    /// </summary>
    private async Task<McpEndpointResponse> SendCoreAsync(
        string httpMethod,
        string relativePath,
        string? queryString,
        Func<HttpContent?> createContent,
        bool alwaysText,
        TimeSpan? toolLimit,
        CancellationToken cancellationToken, bool toolResult = false)
    {
        var baseUrl = ResolveBaseUrl();
        var path = relativePath.TrimStart('/');
        var url = $"{baseUrl}/{path}";
        if (!string.IsNullOrEmpty(queryString))
            url += "?" + queryString;

        // Start an activity around the loopback call. StartActivity returns null when no
        // listener is attached, so this path is zero-cost in production when tracing is off.
        using var activity = McpItActivitySource.Source.StartActivity(
            "mcpit.endpoint.invoke", ActivityKind.Client);

        if (activity is not null)
        {
            activity.SetTag("http.request.method", httpMethod);
            // Include only the path (not query string or base URL) to avoid exposing secrets.
            if (_options.IncludeTracePath)
            {
                var end = path.AsSpan().IndexOfAny('?', '#');
                activity.SetTag("url.path", "/" + (end < 0 ? path : path[..end]));
            }
        }

        var started = EndpointMetrics.Start();
        var outcome = "error";
        int? status = null;
        CancellationTokenSource? toolCts = null;
        try
        {
            using var request = new HttpRequestMessage(new HttpMethod(httpMethod), url);
            request.Content = createContent();

            ForwardHeaders(request);

            // The tool's own limit (#27): a linked token, so the MCP request's cancellation still flows
            // through and the HttpClient timeout stays the upper bound.
            toolCts = LoopbackTimeout.Start(toolLimit, cancellationToken);

            // ResponseHeadersRead ends HttpClient's timer at the headers. Carry the same
            // deadline through body reads, including responses without Content-Length.
            using var clientCts = toolResult && _http.Timeout != Timeout.InfiniteTimeSpan
                ? LoopbackTimeout.Start(_http.Timeout, toolCts?.Token ?? cancellationToken)
                : null;
            var token = clientCts?.Token ?? toolCts?.Token ?? cancellationToken;
            using var response = await _http.SendAsync(request,
                toolResult ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead,
                token).ConfigureAwait(false);
            status = (int)response.StatusCode;
            var result = await ReadResponseAsync(response, httpMethod, path, url, activity, alwaysText, toolResult, token)
                .ConfigureAwait(false);
            outcome = response.IsSuccessStatusCode ? "success" : "http_error";
            return result;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // Not the caller's cancellation, so the tool's limit or HttpClient.Timeout elapsed. Without
            // this the agent sees only "An error occurred invoking"; McpException's message is passed
            // to the client.
            outcome = "timeout";
            activity?.SetStatus(ActivityStatusCode.Error, outcome);
            throw new McpException(
                toolCts is { IsCancellationRequested: true }
                    ? LoopbackTimeout.ToolLimitMessage(httpMethod, path, toolLimit!.Value)
                    : LoopbackTimeout.ClientLimitMessage(httpMethod, path, _http.Timeout, toolLimit),
                ex);
        }
        catch (OperationCanceledException)
        {
            // Caller cancellation is not a failure of the endpoint.
            outcome = "canceled";
            throw;
        }
        catch (Exception ex)
        {
            if (status is null && ex is HttpRequestException { StatusCode: { } code })
            {
                status = (int)code;
                activity?.SetTag("http.response.status_code", status.Value);
            }
            activity?.SetStatus(ActivityStatusCode.Error, "error");
            throw;
        }
        finally
        {
            toolCts?.Dispose();
            activity?.SetTag("mcpit.outcome", outcome);
            EndpointMetrics.Record(started, httpMethod, status, outcome);
        }
    }

    private async Task<McpEndpointResponse> ReadResponseAsync(HttpResponseMessage response,
        string httpMethod, string path, string url, Activity? activity, bool alwaysText,
        bool toolResult, CancellationToken cancellationToken)
    {
        var statusCode = (int)response.StatusCode;
        activity?.SetTag("http.response.status_code", statusCode);
        // Status Error when the call fails the tool (an error result or the configured exception);
        // the legacy string API without ThrowOnUnsuccessfulResponse passes the body through as before.
        if (!response.IsSuccessStatusCode && (!alwaysText || _options.ThrowOnUnsuccessfulResponse))
            activity?.SetStatus(ActivityStatusCode.Error, $"HTTP {statusCode}");

        var mediaType = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
        string? text = null;
        ReadOnlyMemory<byte> bytes = default;
        long? omittedSize = null;
        bool truncated = false;
        var textual = alwaysText || McpEndpointResponse.IsTextMediaType(mediaType);
        var error = !response.IsSuccessStatusCode;
        var limit = _http.MaxResponseContentBufferSize;
        var successText = toolResult && textual && !error;
        if (successText && _options.MaxTextBytes >= 0)
            limit = Math.Min(limit, _options.MaxTextBytes);

        McpException TextLimitExceeded() => new(
            $"Text response exceeds McpEndpointsOptions.MaxTextBytes ({limit} bytes). Request fewer results or use pagination.");

        if (successText && limit < _http.MaxResponseContentBufferSize && response.Content.Headers.ContentLength > limit)
            throw TextLimitExceeded();
        if (toolResult && !textual)
            limit = Math.Min(limit, error ? 0 : Math.Max(0, _options.MaxBinaryBytes));
        if (toolResult && error && !_options.ThrowOnUnsuccessfulResponse)
        {
            if (_options.ErrorDetail != McpErrorDetail.StatusAndBody)
                limit = 0;
            else if (textual && _options.MaxErrorBodyLength >= 0)
                // Keep exact character counts for ordinary errors, even with a small display limit.
                limit = Math.Min(limit, Math.Max(65536L, 4L * _options.MaxErrorBodyLength + 8));
        }

        if (!toolResult || (textual && limit == int.MaxValue))
        {
            if (textual)
                text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            else
                bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }
        else if (!textual && response.Content.Headers.ContentLength is long length && length > limit)
        {
            if (limit == _http.MaxResponseContentBufferSize)
                throw new HttpRequestException("Response exceeds HttpClient.MaxResponseContentBufferSize.");
            omittedSize = length;
        }
        else if (textual && error && limit == 0)
            text = string.Empty;
        else
        {
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[Math.Min(16384L, limit + 1)];
            while (buffer.Length <= limit)
            {
                int count = await stream.ReadAsync(chunk.AsMemory(0,
                    (int)Math.Min(chunk.Length, limit + 1 - buffer.Length)), cancellationToken).ConfigureAwait(false);
                if (count == 0)
                    break;
                buffer.Write(chunk, 0, count);
            }

            truncated = buffer.Length > limit;
            if (truncated && successText && limit < _http.MaxResponseContentBufferSize)
                throw TextLimitExceeded();
            if (truncated && limit == _http.MaxResponseContentBufferSize)
                throw new HttpRequestException("Response exceeds HttpClient.MaxResponseContentBufferSize.");
            if (textual)
            {
                using var content = new ByteArrayContent(buffer.GetBuffer(), 0, (int)buffer.Length);
                content.Headers.ContentType = response.Content.Headers.ContentType;
                text = await content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (truncated)
                omittedSize = buffer.Length;
            else
                bytes = buffer.GetBuffer().AsMemory(0, (int)buffer.Length);
        }

        return new McpEndpointResponse
        {
            HttpMethod = httpMethod,
            RequestPath = "/" + path,
            RequestUrl = url,
            StatusCode = statusCode,
            ReasonPhrase = response.ReasonPhrase,
            MediaType = mediaType,
            Text = text,
            Body = bytes,
            OmittedBinarySize = omittedSize,
            Truncated = truncated,
        };
    }
}
