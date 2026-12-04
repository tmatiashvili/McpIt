using System;
using Microsoft.Extensions.DependencyInjection;

namespace McpIt;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the loopback invoker that generated MCP tools use to call back into this app's
    /// own endpoints. By default the base address is detected automatically from each incoming
    /// MCP request, so no configuration is required.
    /// </summary>
    /// <param name="services"></param>
    /// <param name="configure">
    /// Optional configuration. Set <see cref="McpEndpointsOptions.BaseAddress"/> to override
    /// auto-detection (e.g. behind a proxy). Use <see cref="McpEndpointsOptions.ForwardAuthorization"/>
    /// or <see cref="McpEndpointsOptions.ForwardedHeaders"/> to forward credentials to protected
    /// endpoints; either of those requires an explicit <see cref="McpEndpointsOptions.BaseAddress"/>
    /// or this method throws. <see cref="McpEndpointsOptions.ForwardClientAddress"/> sends no
    /// credentials and does not require one. Set <see cref="McpEndpointsOptions.ThrowOnUnsuccessfulResponse"/> to
    /// surface non-2xx responses as <see cref="McpEndpointInvocationException"/>.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="McpEndpointsOptions.Timeout"/>, <see cref="McpEndpointsOptions.MaxUploadBytes"/> or
    /// <see cref="McpEndpointsOptions.FileResolveTimeout"/> is zero or negative.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Header forwarding is configured without a pinned <see cref="McpEndpointsOptions.BaseAddress"/>,
    /// or <see cref="McpEndpointsOptions.SerializerOptions"/> has no <c>TypeInfoResolver</c> while
    /// reflection-based JSON serialization is disabled (Native AOT).
    /// </exception>
    public static IServiceCollection AddMcpEndpoints(
        this IServiceCollection services,
        Action<McpEndpointsOptions>? configure = null)
    {
        AddMcpEndpointsCore(services, configure);
        return services;
    }

    /// <summary>
    /// Registers the loopback invoker like <see cref="AddMcpEndpoints(IServiceCollection, Action{McpEndpointsOptions}?)"/>
    /// and hands <paramref name="configureHttpClient"/> the <see cref="IHttpClientBuilder"/> of the
    /// loopback <see cref="System.Net.Http.HttpClient"/> (named <see cref="McpEndpointsOptions.HttpClientName"/>),
    /// so you can add resilience handlers, a primary handler or your own timeouts.
    /// </summary>
    /// <remarks>
    /// Retrying a loopback call repeats the endpoint call. Only add retries for idempotent tools, or
    /// make the retry policy skip POST/PATCH and other non-idempotent requests.
    /// </remarks>
    /// <exception cref="InvalidOperationException">See the other overload.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="McpEndpointsOptions.Timeout"/> is zero or negative.</exception>
    public static IServiceCollection AddMcpEndpoints(
        this IServiceCollection services,
        Action<McpEndpointsOptions>? configure,
        Action<IHttpClientBuilder> configureHttpClient)
    {
        if (configureHttpClient is null)
            throw new ArgumentNullException(nameof(configureHttpClient));
        configureHttpClient(AddMcpEndpointsCore(services, configure));
        return services;
    }

    private static IHttpClientBuilder AddMcpEndpointsCore(IServiceCollection services, Action<McpEndpointsOptions>? configure)
    {
        var options = new McpEndpointsOptions();
        configure?.Invoke(options);

        // Security guard: forwarding credentials to an auto-detected host is unsafe, because the host
        // is derived from the incoming request's client-controlled Host header. Require a pinned
        // BaseAddress so forwarded headers only ever reach a host the app explicitly trusts.
        // ForwardClientAddress is deliberately exempt: it sends only the caller's own address (and the
        // proxy chain it arrived with), never credentials.
        if ((options.ForwardAuthorization || options.ForwardedHeaders.Count > 0) && options.BaseAddress is null)
            throw new InvalidOperationException(
                "McpIt: forwarding request headers (ForwardAuthorization / ForwardedHeaders) requires an " +
                "explicit McpEndpointsOptions.BaseAddress. Host auto-detection reads the client-controlled " +
                "Host header, so a spoofed host could receive the forwarded credentials. Set " +
                "options.BaseAddress to the host you trust (e.g. new Uri(\"https://localhost:5001/\")).");

        // A SerializerOptions without a TypeInfoResolver falls back to reflection-based metadata (#12).
        // When reflection is disabled (Native AOT), that fallback cannot work: fail at startup with the
        // fix instead of on the first tool call.
        if (options.SerializerOptions is { TypeInfoResolver: null } && !System.Text.Json.JsonSerializer.IsReflectionEnabledByDefault)
            throw new InvalidOperationException(McpItJson.MissingResolverMessage(null));

        if (options.Timeout is { } timeout && timeout <= TimeSpan.Zero && timeout != System.Threading.Timeout.InfiniteTimeSpan)
            throw new ArgumentOutOfRangeException(
                nameof(McpEndpointsOptions.Timeout), timeout,
                "McpEndpointsOptions.Timeout must be positive or Timeout.InfiniteTimeSpan.");

        if (options.MaxUploadBytes <= 0)
            throw new ArgumentOutOfRangeException(
                nameof(McpEndpointsOptions.MaxUploadBytes), options.MaxUploadBytes,
                "McpEndpointsOptions.MaxUploadBytes must be positive.");

        if (options.FileResolveTimeout <= TimeSpan.Zero && options.FileResolveTimeout != System.Threading.Timeout.InfiniteTimeSpan)
            throw new ArgumentOutOfRangeException(
                nameof(McpEndpointsOptions.FileResolveTimeout), options.FileResolveTimeout,
                "McpEndpointsOptions.FileResolveTimeout must be positive or Timeout.InfiniteTimeSpan.");

        services.AddHttpContextAccessor();
        services.AddSingleton(options);
        return services.AddHttpClient<IMcpEndpointInvoker, HttpClientMcpEndpointInvoker>(
            McpEndpointsOptions.HttpClientName,
            client =>
            {
                if (options.Timeout is { } t)
                    client.Timeout = t;
            });
    }
}
