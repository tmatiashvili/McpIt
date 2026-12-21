using System;
using System.Collections.Generic;

namespace McpIt;

public sealed class McpEndpointsOptions
{
    /// <summary>
    /// Name of the <see cref="System.Net.Http.HttpClient"/> the loopback invoker is built from
    /// (a typed client registered by <c>AddMcpEndpoints</c>). Configure it by name, for example
    /// <c>services.AddHttpClient(McpEndpointsOptions.HttpClientName).AddStandardResilienceHandler()</c>,
    /// or use the <c>AddMcpEndpoints(configure, configureHttpClient)</c> overload.
    /// </summary>
    public const string HttpClientName = nameof(IMcpEndpointInvoker);

    /// <summary>
    /// Include the resolved URL path on McpIt endpoint spans (default true).
    /// Disable when route values may contain sensitive identifiers. This setting
    /// does not affect separate HTTP client or ASP.NET Core instrumentation.
    /// </summary>
    public bool IncludeTracePath { get; set; } = true;

    /// <summary>
    /// How long a loopback call may take before it fails. <c>null</c> (the default) keeps
    /// <see cref="System.Net.Http.HttpClient.Timeout"/>'s 100 seconds. Must be positive or
    /// <see cref="System.Threading.Timeout.InfiniteTimeSpan"/>; <c>AddMcpEndpoints</c> throws
    /// <see cref="ArgumentOutOfRangeException"/> otherwise.
    /// <para>
    /// A timeout reaches the agent as a tool error saying the endpoint did not answer in time and
    /// may still complete. It does not stop the endpoint: a write (a booking, a payment) can commit
    /// after the agent was told the call failed, and a retry can then repeat it. Give slow write
    /// endpoints a timeout longer than they take, and make them idempotent where you can. The MCP
    /// request's cancellation (<c>notifications/cancelled</c>) also cancels the loopback call.
    /// </para>
    /// </summary>
    public TimeSpan? Timeout { get; set; }

    /// <summary>
    /// Optional explicit base address for the loopback calls the generated tools make
    /// (e.g. <c>https://localhost:5001/</c>).
    /// <para>
    /// When <c>null</c> (the default), the base address is detected automatically from the
    /// incoming MCP request (its scheme + host), so no configuration is needed. Set this only
    /// when auto-detection is not appropriate, for example behind a proxy that rewrites the host
    /// or when tools are invoked outside of an HTTP request.
    /// </para>
    /// </summary>
    public Uri? BaseAddress { get; set; }

    /// <summary>
    /// When <c>true</c>, the incoming MCP request's <c>Authorization</c> header is copied onto the
    /// loopback call so a protected endpoint (Basic, Bearer, etc.) still authenticates. Convenience
    /// shortcut for adding <c>"Authorization"</c> to <see cref="ForwardedHeaders"/>.
    /// <para>
    /// Default <c>false</c>: no headers are forwarded, matching pre-1.2.0 behavior. Forwarding only
    /// works when the tool is invoked inside an HTTP request (so there is an incoming request to copy
    /// from) and the MCP client supplied the credentials.
    /// </para>
    /// </summary>
    public bool ForwardAuthorization { get; set; }

    /// <summary>
    /// Allowlist of header names copied verbatim from the incoming MCP request to each loopback call.
    /// Matching is case-insensitive. Use for API keys, cookies, tenant headers, or any auth scheme
    /// (<c>options.ForwardedHeaders.Add("X-Api-Key")</c>). Empty by default.
    /// </summary>
    public ICollection<string> ForwardedHeaders { get; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// When <c>true</c>, each loopback call carries the MCP caller's network address, so per-IP rate
    /// limiters, IP allow/block lists and audit logs in the app see the real caller instead of
    /// <c>127.0.0.1</c>/<c>::1</c>.
    /// <para>
    /// McpIt appends the incoming MCP request's <c>HttpContext.Connection.RemoteIpAddress</c> (the peer
    /// it actually observed) to the <c>X-Forwarded-For</c> chain using standard semantics: the incoming
    /// chain, if any, followed by <c>", "</c> and the peer address. An incoming <c>X-Real-IP</c> header is
    /// passed through unchanged. McpIt never decides which of these values to trust: the incoming chain
    /// and <c>X-Real-IP</c> are client-supplied and are forwarded as-is, exactly as a reverse proxy would.
    /// Trust stays with the app's <c>ForwardedHeadersMiddleware</c>
    /// (<c>app.UseForwardedHeaders(...)</c> with <c>ForwardedHeaders = ForwardedHeaders.XForwardedFor</c>),
    /// which only honours the header when the immediate peer is a known proxy. The loopback request comes
    /// from <c>127.0.0.1</c> or <c>::1</c>, which <c>ForwardedHeadersOptions</c> trusts by default
    /// (<c>KnownProxies</c>/<c>KnownNetworks</c>); keep loopback trusted if you replace those lists.
    /// </para>
    /// <para>
    /// When the MCP request itself already passed through <c>UseForwardedHeaders</c>,
    /// <c>RemoteIpAddress</c> is the client address that middleware resolved, so the loopback resolves
    /// to the same client with the default <c>ForwardLimit</c> of 1. IPv4-mapped IPv6 addresses are
    /// written as IPv4. Nothing is added when there is no active HttpContext (the tool was invoked
    /// outside an HTTP request) or the remote address is unknown.
    /// </para>
    /// <para>
    /// Default <c>false</c>, so existing apps see no change. Unlike <see cref="ForwardAuthorization"/>
    /// and <see cref="ForwardedHeaders"/>, this does not require <see cref="BaseAddress"/>: it sends no
    /// credentials, only addresses describing the caller, and an auto-detected host is derived from the
    /// caller's own <c>Host</c> header. When on, <c>X-Forwarded-For</c> and <c>X-Real-IP</c> in
    /// <see cref="ForwardedHeaders"/> are handled by this option instead of copied verbatim, so the
    /// chain is never duplicated.
    /// </para>
    /// </summary>
    public bool ForwardClientAddress { get; set; }

    /// <summary>
    /// When <c>true</c>, a loopback call that returns a non-2xx status throws
    /// <see cref="McpEndpointInvocationException"/> (carrying the status code and response body)
    /// instead of returning an error result.
    /// <para>
    /// Default <c>false</c>. Generated tools already return a non-2xx answer as an error result
    /// (<c>isError: true</c>) whose text follows <see cref="ErrorDetail"/>, so most apps do not need
    /// this. Turn it on when server-side code (an MCP call filter, a custom tool calling
    /// <see cref="IMcpEndpointInvoker.InvokeAsync(string, string, string?, string?, System.Threading.CancellationToken)"/>)
    /// should see the failure as an exception. The exception is an
    /// <see cref="ModelContextProtocol.McpException"/>, so the SDK passes its message (also following
    /// <see cref="ErrorDetail"/>) to the agent as an error result.
    /// </para>
    /// </summary>
    public bool ThrowOnUnsuccessfulResponse { get; set; }

    /// <summary>
    /// How much of a failed (non-2xx) answer the agent sees. Default
    /// <see cref="McpErrorDetail.StatusAndBody"/>: <c>HTTP 400 Bad Request: {body}</c>, so the agent
    /// can tell a 401 from a 404, read a validation message and fix its call. Use
    /// <see cref="McpErrorDetail.Status"/> or <see cref="McpErrorDetail.None"/> when error bodies
    /// can contain internals (stack traces, developer exception pages, SQL).
    /// </summary>
    public McpErrorDetail ErrorDetail { get; set; } = McpErrorDetail.StatusAndBody;

    /// <summary>
    /// Maximum number of characters of an error body shown to the agent with
    /// <see cref="McpErrorDetail.StatusAndBody"/>; longer bodies are cut and marked as truncated.
    /// Default 2000. A negative value means no limit.
    /// </summary>
    public int MaxErrorBodyLength { get; set; } = 2000;

    /// <summary>
    /// Maximum bytes read for successful text and JSON answers from generated tools, before
    /// output shaping. Defaults to 8 MiB. Zero permits only empty bodies. A negative value
    /// disables this limit but still respects HttpClient.MaxResponseContentBufferSize.
    /// </summary>
    public int MaxTextBytes { get; set; } = 8 * 1024 * 1024;

    /// <summary>
    /// Largest binary answer, in bytes, a generated tool returns to the agent. Default 1 MiB
    /// (1,048,576 bytes).
    /// <para>
    /// A successful answer whose <c>Content-Type</c> is not textual is returned as MCP content
    /// instead of being decoded as text: <c>image/*</c> as an image block, <c>audio/*</c> as an audio
    /// block, anything else (PDF, office formats, <c>application/octet-stream</c>) as an embedded
    /// resource with a base64 blob and its MIME type. Base64 adds a third to the size and the result
    /// lands in the model's context, so a larger body is replaced by a short text naming its type and
    /// size. Set <c>0</c> to never return binary content, only that text.
    /// </para>
    /// </summary>
    public int MaxBinaryBytes { get; set; } = 1024 * 1024;

    /// <summary>
    /// Largest total size, in bytes, of the files an agent uploads in one tool call (the decoded
    /// <see cref="McpFileArgument.ContentBase64"/> of all file arguments, plus content read through
    /// <see cref="FileResolver"/> for <see cref="McpFileArgument.ResourceUri"/>). Default 10 MiB
    /// (<see cref="McpFormBody.DefaultMaxUploadBytes"/>).
    /// <para>
    /// The size is computed from the base64 length before anything is decoded; a larger call fails
    /// with a tool error and no request reaches the endpoint. The endpoint's own limits
    /// (<c>FormOptions.MultipartBodyLengthLimit</c>, Kestrel's <c>MaxRequestBodySize</c>,
    /// <c>[RequestSizeLimit]</c>) still apply to the loopback request, and the MCP request that carries
    /// the base64 text is limited by the MCP endpoint's own request size limit. Must be positive;
    /// <c>AddMcpEndpoints</c> throws <see cref="ArgumentOutOfRangeException"/> otherwise.
    /// </para>
    /// </summary>
    public long MaxUploadBytes { get; set; } = McpFormBody.DefaultMaxUploadBytes;

    /// <summary>
    /// (1.8.0+) Reads the files agents name by <see cref="McpFileArgument.ResourceUri"/> instead of
    /// sending base64. <c>null</c> (the default) refuses resource URIs: such a call fails with a tool
    /// error saying they are not enabled, and nothing is fetched.
    /// <para>
    /// McpIt never fetches a URI by itself. The resolver is the allow-list: it decides which URIs
    /// (schemes, hosts, ids) it serves and whether the caller may read them, and returns <c>null</c>
    /// for anything else. Do not pass the URI to an <c>HttpClient</c> unchecked: an agent could then
    /// make the server request internal addresses (SSRF). Content it returns is read up to the
    /// remaining <see cref="MaxUploadBytes"/> and sent as the file part without base64.
    /// </para>
    /// <para>
    /// The resolver has <see cref="FileResolveTimeout"/> for each file. A timeout or an exception
    /// fails the call with a short tool error that does not include the exception's message (an
    /// <see cref="ModelContextProtocol.McpException"/> the resolver throws is passed through as is).
    /// </para>
    /// </summary>
    public McpFileResolver? FileResolver { get; set; }

    /// <summary>
    /// (1.8.0+) How long <see cref="FileResolver"/> may take to return and read one file. Default 30
    /// seconds. Must be positive or <see cref="System.Threading.Timeout.InfiniteTimeSpan"/>;
    /// <c>AddMcpEndpoints</c> throws <see cref="ArgumentOutOfRangeException"/> otherwise.
    /// </summary>
    public TimeSpan FileResolveTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The JSON options loopback request bodies are serialized with. Set it to change property
    /// naming or converters, or to make the body path reflection-free with a source-generated
    /// context (typically
    /// <c>new JsonSerializerOptions(JsonSerializerDefaults.Web) { TypeInfoResolver = MyJsonContext.Default }</c>).
    /// <para>
    /// When <c>null</c> (the default), bodies are serialized reflectively with
    /// <see cref="System.Text.Json.JsonSerializerDefaults.Web"/>: camelCase property names, the same
    /// names the tool's input schema shows the agent. This is zero-config but not AOT clean. Options
    /// you supply are used as they are, so start from <c>JsonSerializerDefaults.Web</c> to keep
    /// camelCase; <c>new JsonSerializerOptions()</c> sends PascalCase names.
    /// </para>
    /// <para>
    /// A <c>TypeInfoResolver</c> is optional. With one (a source-generated context), bodies are
    /// serialized through <c>GetTypeInfo</c> without reflection. Without one, McpIt falls back to
    /// reflection-based metadata (<c>DefaultJsonTypeInfoResolver</c>) with your settings, as
    /// <c>JsonSerializer</c> does. In an app where reflection-based serialization is disabled
    /// (Native AOT, <c>JsonSerializerIsReflectionEnabledByDefault=false</c>) the resolver is required,
    /// and <c>AddMcpEndpoints</c> throws at startup when it is missing.
    /// </para>
    /// </summary>
    /// <remarks>
    /// The request body is the only place McpIt serializes user data outbound. All other runtime paths
    /// (output shaping, query string building) are already reflection-free.
    /// </remarks>
    public System.Text.Json.JsonSerializerOptions? SerializerOptions { get; set; }
}
