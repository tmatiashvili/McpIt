using System.ComponentModel;
using McpIt;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpIt.IntegrationTests.Timeouts
{
    // Turned into MCP tools by the McpIt generator running over this test project (#27).
    [ApiController]
    [Route("timeouts")]
    [McpTool(TimeoutSeconds = 1)]
    public class TimeoutBookingsController : ControllerBase
    {
        /// <summary>Books with a supplier that answers after 5 seconds.</summary>
        [HttpGet("slow")]
        [McpTool(Name = "timeout_slowBooking")]
        public async Task<string> Slow(CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            return "booked";
        }

        /// <summary>Books with a supplier that answers at once.</summary>
        [HttpGet("fast")]
        [McpTool(Name = "timeout_fastBooking")]
        public string Fast() => "booked";
    }

    [McpServerToolType]
    public sealed class TimeoutProbeTools
    {
        [McpServerTool(Name = "timeout_probe"), Description("Calls GET {path} with a per-tool timeout of {milliseconds} ms.")]
        public static Task<CallToolResult> Probe(
            IMcpEndpointInvoker invoker, string path, int milliseconds, CancellationToken cancellationToken = default)
            => invoker.InvokeToolAsync("GET", path, null, null, null,
                new McpToolOutputShape(null, null, null) { Timeout = TimeSpan.FromMilliseconds(milliseconds) },
                cancellationToken);
    }
}

namespace McpIt.IntegrationTests
{
    using McpIt.IntegrationTests.Timeouts;
    using McpIt.IntegrationTests.Timeouts.Generated;

    // #27 end to end: a Kestrel app with the real MCP endpoint, called through the SDK's client.
    public class ToolTimeoutTests
    {
        private static async Task<(WebApplication App, McpClient Client)> StartAsync(Action<McpEndpointsOptions> configure)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            builder.Services.AddControllers().AddApplicationPart(typeof(ToolTimeoutTests).Assembly);
            builder.Services.AddMcpEndpoints(configure);
            builder.Services.AddMcpServer()
                .WithHttpTransport(o => o.Stateless = true)
                .WithTools([typeof(TimeoutBookingsController_Slow_Tool), typeof(TimeoutBookingsController_Fast_Tool), typeof(TimeoutProbeTools)]);

            var app = builder.Build();
            app.MapControllers();
            app.MapGet("/probe/slow", async (CancellationToken ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
                return "late";
            });
            app.MapMcp("/mcp");
            await app.StartAsync();

            var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri(new Uri(app.Urls.First()), "/mcp"),
                TransportMode = HttpTransportMode.StreamableHttp,
            });
            var client = await McpClient.CreateAsync(transport);
            return (app, client);
        }

        private static string TextOf(CallToolResult result) =>
            Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

        [Fact]
        public async Task A_class_level_TimeoutSeconds_abandons_the_slow_call_and_tells_the_agent()
        {
            var (app, client) = await StartAsync(_ => { });
            await using var _ = app;
            await using var __ = client;

            var started = DateTime.UtcNow;
            var result = await client.CallToolAsync("timeout_slowBooking", new Dictionary<string, object?>());

            Assert.True(result.IsError);
            var text = TextOf(result);
            Assert.Contains("GET /timeouts/slow", text);
            Assert.Contains("did not answer within 1 s", text);
            Assert.Contains("[McpTool(TimeoutSeconds)]", text);
            Assert.Contains("may still complete", text);
            Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(4), "the 1 s tool limit did not apply");
        }

        [Fact]
        public async Task A_tool_that_answers_within_its_TimeoutSeconds_succeeds()
        {
            var (app, client) = await StartAsync(_ => { });
            await using var _ = app;
            await using var __ = client;

            var result = await client.CallToolAsync("timeout_fastBooking", new Dictionary<string, object?>());

            Assert.NotEqual(true, result.IsError);
            Assert.Equal("booked", TextOf(result));
        }

        [Fact]
        public async Task A_per_tool_limit_applies_when_the_HttpClient_timeout_is_infinite()
        {
            var (app, client) = await StartAsync(o => o.Timeout = Timeout.InfiniteTimeSpan);
            await using var _ = app;
            await using var __ = client;

            var result = await client.CallToolAsync("timeout_probe",
                new Dictionary<string, object?> { ["path"] = "probe/slow", ["milliseconds"] = 200 });

            Assert.True(result.IsError);
            var text = TextOf(result);
            Assert.Contains("did not answer within 200 ms", text);
            Assert.Contains("[McpTool(TimeoutSeconds)]", text);
        }

        [Fact]
        public async Task The_HttpClient_timeout_caps_a_longer_per_tool_limit()
        {
            var (app, client) = await StartAsync(o => o.Timeout = TimeSpan.FromMilliseconds(200));
            await using var _ = app;
            await using var __ = client;

            var result = await client.CallToolAsync("timeout_probe",
                new Dictionary<string, object?> { ["path"] = "probe/slow", ["milliseconds"] = 5000 });

            Assert.True(result.IsError);
            var text = TextOf(result);
            Assert.Contains("did not answer within 200 ms (McpEndpointsOptions.Timeout", text);
            Assert.Contains("5 s", text);
        }
    }
}
