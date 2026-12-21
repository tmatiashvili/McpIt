namespace McpIt.Tool.Tests;

public class SourceExclusionTests
{
    [Theory]
    [InlineData("Samples/Example.cs;Samples/Nested/Example.cs")]
    [InlineData(@"Samples\**\*.cs")]
    [InlineData("Other.cs; ./Samples/** ")]
    [InlineData("**/Exampl?.cs")]
    public void Excluded_examples_cannot_supply_missing_registration(string remove)
    {
        var findings = Inspect($"<Compile Remove=\"{remove}\" />");
        Assert.Contains(findings, f => f.Code == "MCPD101" && f.Severity == "warning");
        Assert.Contains(findings, f => f.Code == "MCPD106" && f.Severity == "warning");
        Assert.Contains(findings, f => f.Code == "MCPD105" && f.Severity == "pass");
        Assert.DoesNotContain(findings, f => f.Code == "MCPD108");
    }

    [Fact]
    public void Single_star_preserves_nested_sources()
    {
        var findings = Inspect("""<Compile Remove="Samples/*.cs" />""");
        Assert.Contains(findings, f => f.Code == "MCPD101" && f.Severity == "warning");
        Assert.Contains(findings, f => f.Code == "MCPD106" && f.Severity == "pass");
    }

    [Theory]
    [InlineData("""<Compile Remove="$(Samples)/**/*.cs" />""")]
    [InlineData("""<Compile Remove="Samples/**" Condition="'$(Configuration)' == 'Release'" />""")]
    public void Unresolved_exclusions_warn_without_silently_hiding_sources(string item)
    {
        var findings = Inspect(item);
        Assert.Contains(findings, f => f.Code == "MCPD108" && f.Severity == "warning");
        Assert.Contains(findings, f => f.Code == "MCPD101" && f.Severity == "pass");
    }

    private static Finding[] Inspect(string item)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var project = Path.Combine(root.FullName, "App.csproj");
            File.WriteAllText(project, $"<Project><ItemGroup>{item}</ItemGroup></Project>");
            File.WriteAllText(Path.Combine(root.FullName, "Program.cs"), "app.MapMcp();");
            var examples = root.CreateSubdirectory("Samples");
            File.WriteAllText(Path.Combine(examples.FullName, "Example.cs"), "services.AddMcpServer();");
            var nested = examples.CreateSubdirectory("Nested");
            File.WriteAllText(Path.Combine(nested.FullName, "Example.cs"), "[McpTool] int Get() => 1;");
            return SourceChecks.InspectProject(project).ToArray();
        }
        finally
        {
            root.Delete(true);
        }
    }
}
