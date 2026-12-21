using Xunit;

namespace McpIt.Tool.Tests;

public class ProjectChecksTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("mcpit-checks-");

    private Finding[] Inspect(string items, string? assets = null, string properties = "")
    {
        var app = _root.CreateSubdirectory("App");
        var project = Path.Combine(app.FullName, "App.csproj");
        File.WriteAllText(project, $"<Project><PropertyGroup>{properties}</PropertyGroup><ItemGroup>{items}</ItemGroup></Project>");
        if (assets != null)
            File.WriteAllText(Path.Combine(app.CreateSubdirectory("obj").FullName, "project.assets.json"), assets);
        return ProjectChecks.Inspect(project).ToArray();
    }

    private const string Package = """<PackageReference Include="McpIt" />""";
    private const string Restored = """
        {"libraries":{"McpIt/2.1.0":{"files":["analyzers/dotnet/cs/McpIt.Generator.dll"]}}}
        """;

    [Fact]
    public void Source_references_and_inherited_docs_pass()
    {
        File.WriteAllText(Path.Combine(_root.FullName, "Directory.Build.props"),
            "<Project><PropertyGroup><GenerateDocumentationFile>true</GenerateDocumentationFile></PropertyGroup></Project>");
        var results = Inspect("""
            <ProjectReference Include="..\src\McpIt\McpIt.csproj" />
            <ProjectReference Include="..\src\McpIt.Generator\McpIt.Generator.csproj"
                OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
            """);
        Assert.Equal(3, results.Length);
        Assert.All(results, f => Assert.Equal("pass", f.Severity));
    }

    [Fact]
    public void Restored_package_passes_but_project_can_disable_inherited_docs()
    {
        File.WriteAllText(Path.Combine(_root.FullName, "Directory.Build.props"),
            "<Project><PropertyGroup><GenerateDocumentationFile>true</GenerateDocumentationFile></PropertyGroup></Project>");
        var results = Inspect(Package, Restored, "<GenerateDocumentationFile>false</GenerateDocumentationFile>");
        Assert.Contains(results, f => f.Code == "MCPD002" && f.Severity == "pass");
        Assert.Contains(results, f => f.Code == "MCPD003" && f.Severity == "warning");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("invalid")]
    [InlineData("{}")]
    public void Inconclusive_restore_is_a_warning(string? assets)
    {
        var results = Inspect(Package, assets);
        Assert.Contains(results, f => f.Code == "MCPD002" && f.Severity == "warning" && f.Fix != null);
    }

    [Theory]
    [InlineData("""<PackageReference Include="McpIt" ExcludeAssets="analyzers" />""")]
    [InlineData("""<PackageReference Include="McpIt"><IncludeAssets>compile;runtime</IncludeAssets></PackageReference>""")]
    public void Excluded_analyzers_fail_even_when_restored(string items)
    {
        Assert.Contains(Inspect(items, Restored), f => f.Code == "MCPD002" && f.Severity == "error");
    }

    [Fact]
    public void Unrelated_analyzer_does_not_count()
    {
        var results = Inspect(Package,
            """{"libraries":{"McpIt/1":{"files":["lib/net8.0/McpIt.dll"]},"Other/1":{"files":["analyzers/McpIt.Generator.dll"]}}}""");
        Assert.Contains(results, f => f.Code == "MCPD002" && f.Severity == "error");
    }

    [Fact]
    public void Missing_reference_is_actionable()
    {
        Assert.Contains(Inspect(""), f => f.Code == "MCPD001" && f.Severity == "error" && f.Fix != null);
    }

    public void Dispose() => _root.Delete(recursive: true);
}
