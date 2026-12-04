using System.Collections.Immutable;
using Basic.Reference.Assemblies;
using McpIt;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace McpIt.Generator.Tests;

public sealed record GeneratorResult(
    ImmutableArray<Diagnostic> Diagnostics,
    ImmutableArray<Diagnostic> CompilationDiagnostics,
    string AllGeneratedSource);

public static class GeneratorTestHarness
{
    // BCL reference assemblies matching the test's own target framework.
#if NET8_0
    public static IEnumerable<PortableExecutableReference> FrameworkReferences => Net80.References.All;
#elif NET9_0
    public static IEnumerable<PortableExecutableReference> FrameworkReferences => Net90.References.All;
#else
    public static IEnumerable<PortableExecutableReference> FrameworkReferences => Net100.References.All;
#endif

    public static GeneratorResult Run(string source) => RunWithCompilation(source).Result;

    // Also returns the output compilation (input + generated sources) so a test can emit and
    // load it, e.g. to inspect the MCP input schema the SDK builds from a generated tool.
    public static (GeneratorResult Result, Compilation Output) RunWithCompilation(string source)
    {
        var parseOptions = new CSharpParseOptions(documentationMode: DocumentationMode.Parse);
        var syntaxTree = CSharpSyntaxTree.ParseText(source, parseOptions, path: "Input.cs");

        var extraTypes = new[]
        {
            typeof(McpToolAttribute),
            typeof(ModelContextProtocol.Server.McpServerToolAttribute),
            typeof(Microsoft.AspNetCore.Mvc.ControllerBase),
            typeof(Microsoft.AspNetCore.Mvc.HttpGetAttribute),
            typeof(Microsoft.AspNetCore.Mvc.RouteAttribute),
            typeof(Microsoft.AspNetCore.Mvc.ApiControllerAttribute),
            typeof(Microsoft.AspNetCore.Mvc.FromBodyAttribute),
            // IActionResult lives in Mvc.Abstractions; lets test actions return it.
            typeof(Microsoft.AspNetCore.Mvc.IActionResult),
            typeof(McpIt.IMcpEndpointInvoker),
            // Required so generated scope-gated tools that reference IHttpContextAccessor compile.
            typeof(Microsoft.AspNetCore.Http.IHttpContextAccessor),
            // Minimal-API typed results (Ok<T>, Results<...>) and IResult, for #22 output schemas.
            typeof(Microsoft.AspNetCore.Http.HttpResults.Ok<>),
            typeof(Microsoft.AspNetCore.Http.IResult),
            // File uploads (#23): IFormFile / IFormFileCollection and [FromForm].
            typeof(Microsoft.AspNetCore.Http.IFormFile),
            typeof(Microsoft.AspNetCore.Mvc.FromFormAttribute),
            typeof(Microsoft.AspNetCore.Mvc.BindPropertyAttribute),
            // #32: StringValues and the HTTP-context types a handler can take.
            typeof(Microsoft.Extensions.Primitives.StringValues),
            typeof(Microsoft.AspNetCore.Http.HttpContext),
        };

        var extraRefs = extraTypes
            .Select(t => t.Assembly.Location)
            .Distinct()
            .Select(loc => (MetadataReference)MetadataReference.CreateFromFile(loc));

        var references = FrameworkReferences.Concat(extraRefs).ToArray();

        var compilation = CSharpCompilation.Create(
            assemblyName: "Tests.Generated",
            syntaxTrees: [syntaxTree],
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var driver = CSharpGeneratorDriver.Create(
            generators: [new McpToolGenerator().AsSourceGenerator()],
            parseOptions: parseOptions);

        var ranDriver = driver.RunGeneratorsAndUpdateCompilation(
            compilation, out var outputCompilation, out var diagnostics);

        var generated = string.Join(
            "\n\n",
            outputCompilation.SyntaxTrees
                .Where(t => t.FilePath != "Input.cs")
                .Select(t => t.ToString()));

        var compilationDiagnostics = outputCompilation.GetDiagnostics();

        return (new GeneratorResult(diagnostics, compilationDiagnostics, generated), outputCompilation);
    }
}
