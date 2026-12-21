using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace McpIt;

/// <summary>Opt-in browser playground for a same-origin MCP endpoint.</summary>
public static class McpPlaygroundEndpoint
{
    /// <summary>
    /// Serves the embedded playground at <paramref name="pattern"/>. The browser connects to
    /// <paramref name="mcpPath"/> relative to the application's path base. The MCP endpoint
    /// must be mapped separately and enforce its own authorization.
    /// </summary>
    /// <returns>A convention builder for configuring the playground, including authorization.</returns>
    public static IEndpointConventionBuilder MapMcpPlayground(
        this IEndpointRouteBuilder endpoints,
        string pattern = "/mcp/playground",
        string mcpPath = "/mcp")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        ArgumentNullException.ThrowIfNull(mcpPath);
        if (!IsLocalPath(mcpPath))
            throw new ArgumentException("Use a same-origin path starting with a single slash, without a query or fragment.", nameof(mcpPath));

        var template = Resource("index.html")
            .Replace("{{STYLE}}", Resource("style.css"))
            .Replace("{{CLIENT}}", Resource("client.js"))
            .Replace("{{APP}}", Resource("app.js"));

        RequestDelegate handler = context =>
        {
            var response = context.Response;
            var endpoint = context.Request.PathBase.ToUriComponent() + mcpPath;
            if (!IsLocalPath(endpoint))
            {
                response.StatusCode = StatusCodes.Status400BadRequest;
                return System.Threading.Tasks.Task.CompletedTask;
            }

            var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
            response.ContentType = "text/html; charset=utf-8";
            response.Headers.CacheControl = "no-store";
            response.Headers["X-Frame-Options"] = "DENY";
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.Headers["Referrer-Policy"] = "no-referrer";
            response.Headers["Content-Security-Policy"] =
                $"default-src 'none'; script-src 'nonce-{nonce}'; style-src 'nonce-{nonce}'; " +
                "connect-src 'self'; img-src 'self' data:; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

            var html = template.Replace("{{NONCE}}", nonce)
                .Replace("{{ENDPOINT}}", HtmlEncoder.Default.Encode(endpoint));
            return response.WriteAsync(html, context.RequestAborted);
        };
        return endpoints.MapGet(pattern, handler);
    }

    private static bool IsLocalPath(string path)
    {
        if (!path.StartsWith("/", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
            return false;
        foreach (var c in path)
            if (c is '\\' or '?' or '#' || char.IsControl(c))
                return false;
        return true;
    }

    private static string Resource(string name)
    {
        using var stream = typeof(McpPlaygroundEndpoint).Assembly.GetManifestResourceStream("McpIt.Playground." + name)
            ?? throw new InvalidOperationException($"Missing embedded playground resource '{name}'.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
