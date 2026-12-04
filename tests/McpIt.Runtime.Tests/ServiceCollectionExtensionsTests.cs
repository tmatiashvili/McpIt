using System;
using Microsoft.Extensions.DependencyInjection;

namespace McpIt.Runtime.Tests;

public class ServiceCollectionExtensionsTests
{
    [Fact]
    public void AddMcpEndpoints_with_no_configuration_registers_invoker()
    {
        var services = new ServiceCollection();
        services.AddMcpEndpoints(); // auto-detect base address; no config required
        using var provider = services.BuildServiceProvider();
        var invoker = provider.GetService<IMcpEndpointInvoker>();
        Assert.NotNull(invoker);
    }

    [Fact]
    public void AddMcpEndpoints_with_explicit_base_address_registers_invoker()
    {
        var services = new ServiceCollection();
        services.AddMcpEndpoints(o => o.BaseAddress = new Uri("http://localhost"));
        using var provider = services.BuildServiceProvider();
        var invoker = provider.GetService<IMcpEndpointInvoker>();
        Assert.NotNull(invoker);
    }

    [Fact]
    public void AddMcpEndpoints_accepts_SerializerOptions_without_a_TypeInfoResolver_when_reflection_is_enabled()
    {
        // #12: options without a resolver are valid; bodies fall back to reflection-based metadata.
        var services = new ServiceCollection();
        services.AddMcpEndpoints(o =>
            o.SerializerOptions = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        using var provider = services.BuildServiceProvider();
        Assert.NotNull(provider.GetService<IMcpEndpointInvoker>());
    }

    [Fact]
    public void AddMcpEndpoints_throws_when_forwarding_authorization_without_base_address()
    {
        var services = new ServiceCollection();
        Assert.Throws<InvalidOperationException>(() =>
            services.AddMcpEndpoints(o => o.ForwardAuthorization = true));
    }

    [Fact]
    public void AddMcpEndpoints_throws_when_forwarding_headers_without_base_address()
    {
        var services = new ServiceCollection();
        Assert.Throws<InvalidOperationException>(() =>
            services.AddMcpEndpoints(o => o.ForwardedHeaders.Add("X-Api-Key")));
    }

    [Fact]
    public void AddMcpEndpoints_allows_forwarding_with_explicit_base_address()
    {
        var services = new ServiceCollection();
        services.AddMcpEndpoints(o =>
        {
            o.BaseAddress = new Uri("https://localhost:5001/");
            o.ForwardAuthorization = true;
        });
        using var provider = services.BuildServiceProvider();
        Assert.NotNull(provider.GetService<IMcpEndpointInvoker>());
    }

    [Fact]
    public void AddMcpEndpoints_allows_ForwardClientAddress_without_base_address()
    {
        // Only the caller's own address is sent (no credentials), so no pinned host is required.
        var services = new ServiceCollection();
        services.AddMcpEndpoints(o => o.ForwardClientAddress = true);
        using var provider = services.BuildServiceProvider();
        Assert.NotNull(provider.GetService<IMcpEndpointInvoker>());
    }
}
