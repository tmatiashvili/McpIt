using Xunit;

namespace McpIt.Tool.Tests;

public class SourceChecksTests
{
    [Theory]
    [InlineData("WithToolsFromAssembly()")]
    [InlineData("WithTools<MyTool>()")]
    public void Reads_fluent_registration_and_handlers_across_files(string registration)
    {
        var findings = Inspect($$"""
            builder.Services.AddMcpServer().WithHttpTransport().{{registration}};
            builder.Services.AddMcpEndpoints();
            app.MapMcp("/mcp");
            app.MapGet("/", [McpTool] () => "hello");
            """, """
            [McpTool]
            class OrdersController
            {
                [global::McpIt.McpToolAttribute(Name = "orders")]
                public int Get() => 1;
            }
            """);
        Assert.Equal(6, findings.Length);
        Assert.All(findings, f => Assert.Equal("pass", f.Severity));
        Assert.Contains("2 [McpTool]", findings.Single(f => f.Code == "MCPD106").Message);
    }

    [Fact]
    public void Skips_strings_comments_class_defaults_and_unrelated_calls()
    {
        var findings = Inspect("""
            // services.AddMcpServer().WithHttpTransport().WithToolsFromAssembly();
            var example = "services.AddMcpEndpoints(); app.MapMcp(); [McpTool]";
            app.MapMcpDiscovery();
            builder.WithToolSearch();
            [McpTool] class Defaults {}
            """);
        Assert.Equal(6, findings.Length);
        Assert.All(findings, f =>
        {
            Assert.Equal("warning", f.Severity);
            Assert.False(string.IsNullOrWhiteSpace(f.Fix));
        });
    }

    private static Finding[] Inspect(params string[] sources)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var files = sources.Select((source, index) =>
            {
                var file = Path.Combine(folder.FullName, $"{index}.cs");
                File.WriteAllText(file, source);
                return file;
            }).ToArray();
            return SourceChecks.Inspect(files).ToArray();
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
