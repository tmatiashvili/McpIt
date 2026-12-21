using System.Text.Json;

namespace McpIt.Tool.Tests;

public class CatalogCommandTests
{
    [Fact]
    public async Task RouteChangeIsReportedSeparatelyFromSchemaBreaks()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var before = Path.Combine(directory.FullName, "before.json");
            var after = Path.Combine(directory.FullName, "after.json");
            await File.WriteAllTextAsync(before, """{"tools":[{"name":"get","route":"/old"}]}""");
            await File.WriteAllTextAsync(after, """{"tools":[{"name":"get","route":"/new"}]}""");
            var output = new StringWriter();
            Assert.Equal(0, await CatalogCommand.RunAsync(
                ["diff", before, after, "--json", "--fail-on-breaking-change"], output, TextWriter.Null));
            using var result = JsonDocument.Parse(output.ToString());
            var change = result.RootElement.GetProperty("metadata")[0];
            Assert.Equal("get", change.GetProperty("tool").GetString());
            Assert.Equal("route", change.GetProperty("fields")[0].GetString());
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData("export", "--project")]
    [InlineData("diff", "baseline.json")]
    [InlineData("export", "--unknown")]
    public async Task InvalidArgumentsFailBeforeBuild(string command, string argument)
    {
        Assert.Equal(2, await CatalogCommand.RunAsync([command, argument], TextWriter.Null, TextWriter.Null));
    }
}
