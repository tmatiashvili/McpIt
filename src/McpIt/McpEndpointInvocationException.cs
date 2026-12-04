using System;
using ModelContextProtocol;

namespace McpIt;

/// <summary>
/// Thrown by the loopback invoker when a generated tool's call into an endpoint returns a non-2xx
/// status and <see cref="McpEndpointsOptions.ThrowOnUnsuccessfulResponse"/> is enabled. Carries the
/// status code and response body for server-side code.
/// <para>
/// It derives from <see cref="McpException"/>, whose message the MCP SDK passes to the client, so
/// the agent receives an error result with this message (for example
/// <c>HTTP 401 Unauthorized: ...</c>, following <see cref="McpEndpointsOptions.ErrorDetail"/>)
/// instead of the SDK's generic "An error occurred invoking".
/// </para>
/// </summary>
public sealed class McpEndpointInvocationException : McpException
{
    /// <summary>Creates the exception with the message <c>Loopback call {method} returned HTTP {status}.</c></summary>
    public McpEndpointInvocationException(string httpMethod, string requestUrl, int statusCode, string responseBody)
        // The URL is deliberately kept out of the message: it can contain query-string secrets and the
        // message often lands in logs. It remains available on RequestUrl for callers that want it.
        : this(httpMethod, requestUrl, statusCode, responseBody, $"Loopback call {httpMethod} returned HTTP {statusCode}.")
    {
    }

    /// <summary>
    /// Creates the exception with an explicit <paramref name="message"/>, which the MCP SDK passes to
    /// the agent. Keep secrets (the URL's query string, internals of the body) out of it.
    /// </summary>
    public McpEndpointInvocationException(string httpMethod, string requestUrl, int statusCode, string responseBody, string message)
        : base(message)
    {
        HttpMethod = httpMethod;
        RequestUrl = requestUrl;
        StatusCode = statusCode;
        ResponseBody = responseBody;
    }

    /// <summary>The HTTP method of the failed loopback call.</summary>
    public string HttpMethod { get; }

    /// <summary>
    /// The absolute URL of the failed loopback call. May contain query-string data, so avoid logging
    /// it verbatim if your routes carry secrets in the query string.
    /// </summary>
    public string RequestUrl { get; }

    /// <summary>The non-2xx HTTP status code returned by the endpoint.</summary>
    public int StatusCode { get; }

    /// <summary>The raw response body returned by the endpoint.</summary>
    public string ResponseBody { get; }
}
