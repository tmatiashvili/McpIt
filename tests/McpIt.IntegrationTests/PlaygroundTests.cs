using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;

namespace McpIt.IntegrationTests;

public class PlaygroundTests
{
    private static WebApplication CreateApp()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        return builder.Build();
    }

    [Fact]
    public async Task Playground_is_opt_in()
    {
        await using var app = CreateApp();
        await app.StartAsync();
        using var client = app.GetTestClient();
        using var response = await client.GetAsync("/mcp/playground");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Embedded_page_uses_a_fresh_nonce_and_disallows_framing_and_caching()
    {
        await using var app = CreateApp();
        app.MapMcpPlayground();
        await app.StartAsync();
        using var client = app.GetTestClient();
        using var first = await client.GetAsync("/mcp/playground");
        first.EnsureSuccessStatusCode();
        var html = await first.Content.ReadAsStringAsync();
        Assert.Equal("text/html", first.Content.Headers.ContentType?.MediaType);
        Assert.True(first.Headers.CacheControl?.NoStore);
        Assert.Equal("DENY", Assert.Single(first.Headers.GetValues("X-Frame-Options")));
        var csp = Assert.Single(first.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("connect-src 'self'", csp);
        Assert.Contains("frame-ancestors 'none'", csp);
        Assert.DoesNotContain("unsafe-inline", csp);
        var nonce = csp.Split("script-src 'nonce-")[1].Split('\'')[0];
        Assert.NotEmpty(nonce);
        Assert.Contains($"style-src 'nonce-{nonce}'", csp);
        Assert.Contains($"nonce=\"{nonce}\"", html);
        Assert.Contains("\"/mcp\"", html);
        foreach (var key in new[] { "APP", "CLIENT", "STYLE", "NONCE", "ENDPOINT" })
            Assert.DoesNotContain("{{" + key + "}}", html);
        Assert.DoesNotContain(nonce, await client.GetStringAsync("/mcp/playground"));
    }

    [Fact]
    public async Task Custom_mapping_honors_path_base_and_encodes_the_endpoint_attribute()
    {
        await using var app = CreateApp();
        app.UsePathBase("/tenant");
        app.UseRouting();
        app.MapMcpPlayground("/try", "/tools/a&b\"x");
        await app.StartAsync();
        using var client = app.GetTestClient();
        var html = await client.GetStringAsync("/tenant/try");
        Assert.Contains("/tenant/tools/a&amp;b&quot;x", html);
        using var response = await client.GetAsync("/mcp/playground");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Mapping_accepts_authorization_conventions()
    {
        await using var app = CreateApp();
        app.MapMcpPlayground().RequireAuthorization("operators");
        var endpoint = Assert.Single(((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints));
        Assert.Equal("operators", endpoint.Metadata.GetMetadata<IAuthorizeData>()?.Policy);
    }

    [Theory]
    [InlineData("")]
    [InlineData("mcp")]
    [InlineData("https://example.org/mcp")]
    [InlineData("//example.org/mcp")]
    [InlineData("/\\example.org/mcp")]
    [InlineData("/\texample.org/mcp")]
    [InlineData("/mcp?debug")]
    [InlineData("/mcp#section")]
    public async Task Invalid_target_is_rejected_during_mapping(string path)
    {
        await using var app = CreateApp();
        var error = Assert.Throws<ArgumentException>(() => app.MapMcpPlayground(mcpPath: path));
        Assert.Equal("mcpPath", error.ParamName);
    }
}
