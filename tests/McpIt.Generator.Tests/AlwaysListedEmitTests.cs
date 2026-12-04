using System.Linq;
using Microsoft.CodeAnalysis;

namespace McpIt.Generator.Tests;

// [McpTool(AlwaysListed = true)] (#28): carried into the McpItToolCatalog descriptor so
// WithToolSearch keeps the tool in tools/list in search-only mode. Emitted only when true, so
// the catalog of a project that does not use it is unchanged; never part of the manifest hash.
public class AlwaysListedEmitTests
{
    private const string DelegateStub = """

        namespace Microsoft.AspNetCore.Builder
        {
            public static class TestWebApp
            {
                public static object MapGet(this object app, string route, System.Delegate handler) => app;
            }
        }
        """;

    private const string GenericStub = """

        namespace Microsoft.AspNetCore.Builder
        {
            public interface IEndpointRouteBuilder { }
            public static class MinimalApiStubExtensions
            {
                public static void MapGet<THandler>(this IEndpointRouteBuilder b, string p, THandler h) { }
            }
        }
        """;

    private static string EntryFor(GeneratorResult result, string toolName)
    {
        Assert.Empty(result.CompilationDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        var line = result.AllGeneratedSource.Split('\n')
            .SingleOrDefault(l => l.Contains($"new global::McpIt.McpToolDescriptor(\"{toolName}\")", System.StringComparison.Ordinal));
        Assert.True(line is not null, $"No catalog entry for {toolName}:\n{result.AllGeneratedSource}");
        return line!;
    }

    [Fact]
    public void Action_level_AlwaysListed_is_emitted_and_absent_otherwise()
    {
        var src = """
            using McpIt;
            using Microsoft.AspNetCore.Mvc;
            namespace Demo;

            [Route("api/orders")]
            public class OrdersController : ControllerBase
            {
                /// <summary>Gets one order.</summary>
                [HttpGet("{id}")]
                [McpTool(AlwaysListed = true)]
                public string GetOrder(int id) => "ok";

                /// <summary>Lists orders.</summary>
                [HttpGet]
                [McpTool]
                public string ListOrders() => "ok";
            }
            """;

        var result = GeneratorTestHarness.Run(src);

        Assert.EndsWith("Destructive = false, AlwaysListed = true },", EntryFor(result, "getOrder").TrimEnd());
        Assert.DoesNotContain("AlwaysListed", EntryFor(result, "listOrders"));
    }

    [Fact]
    public void Class_level_AlwaysListed_is_a_default_an_action_can_turn_off()
    {
        var src = """
            using McpIt;
            using Microsoft.AspNetCore.Mvc;
            namespace Demo;

            [Route("api/profile")]
            [McpTool(AlwaysListed = true)]
            public class ProfileController : ControllerBase
            {
                /// <summary>Gets the caller's profile.</summary>
                [HttpGet]
                [McpTool]
                public string GetProfile() => "ok";

                /// <summary>Gets the caller's audit log.</summary>
                [HttpGet("audit")]
                [McpTool(AlwaysListed = false)]
                public string GetAuditLog() => "ok";
            }
            """;

        var result = GeneratorTestHarness.Run(src);

        Assert.Contains("AlwaysListed = true", EntryFor(result, "getProfile"));
        Assert.DoesNotContain("AlwaysListed", EntryFor(result, "getAuditLog"));
    }

    [Fact]
    public void Method_group_handler_and_inline_lambda_carry_AlwaysListed()
    {
        var src = """
            using McpIt;
            using Microsoft.AspNetCore.Builder;
            namespace Demo
            {
                public static class Handlers
                {
                    /// <summary>Lists every item in the inventory.</summary>
                    [McpTool(AlwaysListed = true)]
                    public static string ListItems() => "";
                }

                public class AppHost
                {
                    public void Register(IEndpointRouteBuilder app) => app.MapGet("/items", Handlers.ListItems);
                }
            }
            """ + GenericStub;

        Assert.Contains("AlwaysListed = true", EntryFor(GeneratorTestHarness.Run(src), "listItems"));

        var lambdaSrc = """
            using McpIt;
            using Microsoft.AspNetCore.Builder;
            namespace Demo
            {
                public class AppHost
                {
                    public void Register(object app)
                    {
                        app.MapGet("/stock/{sku}",
                            [McpTool(Name = "getStock", AlwaysListed = true)]
                            [System.ComponentModel.Description("Returns the stock level for a SKU.")]
                            (string sku) => sku);
                    }
                }
            }
            """ + DelegateStub;

        Assert.Contains("AlwaysListed = true", EntryFor(GeneratorTestHarness.Run(lambdaSrc), "getStock"));
    }

    // The pipeline falls back to BuildFromLambda only when Roslyn cannot bind the lambda; drive
    // the syntax reader directly.
    [Fact]
    public void BuildFromLambda_reads_AlwaysListed_from_attribute_syntax()
    {
        var src = """
            using McpIt;
            namespace Demo
            {
                public class AppHost
                {
                    public void Register()
                    {
                        System.Func<string, string> a = [McpTool(AlwaysListed = true)] (string sku) => sku;
                        System.Func<int, int> b = [McpTool] (int amount) => amount;
                    }
                }
            }
            """;

        var tree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(src);
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
            "LambdaSyntax",
            [tree],
            GeneratorTestHarness.FrameworkReferences
                .Cast<MetadataReference>()
                .Append(MetadataReference.CreateFromFile(typeof(McpToolAttribute).Assembly.Location)),
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var semanticModel = compilation.GetSemanticModel(tree);
        var lambdas = tree.GetRoot().DescendantNodes()
            .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ParenthesizedLambdaExpressionSyntax>()
            .ToArray();

        Assert.True(ModelBuilder.BuildFromLambda(lambdas[0], "GET", "/stock/{sku}", semanticModel, compilation)!.AlwaysListed);
        Assert.False(ModelBuilder.BuildFromLambda(lambdas[1], "POST", "/stock", semanticModel, compilation)!.AlwaysListed);
    }

    [Fact]
    public void AlwaysListed_does_not_change_the_manifest_hash()
    {
        static string Manifest(string attr)
        {
            var src = $$"""
                using McpIt;
                using Microsoft.AspNetCore.Mvc;
                namespace Demo;

                [Route("api/orders")]
                public class OrdersController : ControllerBase
                {
                    /// <summary>Gets one order.</summary>
                    [HttpGet("{id}")]
                    [McpTool{{attr}}]
                    public string GetOrder(int id) => "ok";
                }
                """;
            var hash = ManifestGeneratorTests.ExtractAggregateHash(
                ManifestGeneratorTests.RunManifest(src).AllGeneratedSource);
            Assert.NotEmpty(hash);
            return hash;
        }

        Assert.Equal(Manifest(""), Manifest("(AlwaysListed = true)"));
    }
}
