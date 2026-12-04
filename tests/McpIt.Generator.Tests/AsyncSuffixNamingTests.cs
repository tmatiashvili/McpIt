using System.Text.RegularExpressions;

namespace McpIt.Generator.Tests;

/// <summary>
/// Derived tool names and titles drop a trailing "Async" on Task/ValueTask-returning methods,
/// mirroring MVC's SuppressAsyncSuffixInActionNames (issue #8). An explicit Name/Title is used
/// verbatim, and a stripped name that collides with another tool's name keeps the suffix.
/// </summary>
public class AsyncSuffixNamingTests
{
    private const string MinimalApiStub = """

        namespace Microsoft.AspNetCore.Builder
        {
            public interface IEndpointRouteBuilder { }
            public static class MinimalApiStubExtensions
            {
                public static void MapGet<THandler>(this IEndpointRouteBuilder b, string p, THandler h) { }
            }
        }
        """;

    private static string[] ToolNames(string generated) =>
        Regex.Matches(generated, @"McpServerTool\(Name = ""([^""]*)""")
            .Select(m => m.Groups[1].Value)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

    private static string[] ManifestToolNames(string generated)
    {
        var match = Regex.Match(generated, @"ToolNames\s*=\s*new string\[\]\s*\{([^}]*)\}");
        Assert.True(match.Success, "McpItManifest.ToolNames not found");
        return Regex.Matches(match.Groups[1].Value, @"""([^""]*)""").Select(m => m.Groups[1].Value).ToArray();
    }

    private static void AssertNoErrors(GeneratorResult result) =>
        Assert.Empty(result.CompilationDiagnostics
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Select(d => d.ToString()));

    [Fact]
    public void Issue8_repro_prefix_and_async_task_strip_name_and_title()
    {
        const string source = """
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Mvc;
            using McpIt;

            [ApiController]
            [Route("api/[controller]")]
            [McpTool(NamePrefix = "catalogue_")]
            public class CatalogueController : ControllerBase
            {
                /// <summary>Lists the supported countries.</summary>
                [HttpGet("GetCountries")]
                [McpTool]
                public async Task<string> GetCountriesAsync()
                {
                    await Task.Yield();
                    return "KZ";
                }
            }
            """;

        var result = GeneratorTestHarness.Run(source);

        AssertNoErrors(result);
        Assert.Equal(new[] { "catalogue_getCountries" }, ToolNames(result.AllGeneratedSource));
        Assert.Contains("Title = \"Get Countries\"", result.AllGeneratedSource);
        Assert.DoesNotContain("Async\"", result.AllGeneratedSource);

        var manifest = ManifestGeneratorTests.RunManifest(source);
        Assert.Equal(new[] { "catalogue_getCountries" }, ManifestToolNames(manifest.AllGeneratedSource));
    }

    [Theory]
    [InlineData("Task", "Task.CompletedTask")]
    [InlineData("Task<string>", "Task.FromResult(\"ok\")")]
    [InlineData("ValueTask", "default")]
    [InlineData("ValueTask<string>", "new ValueTask<string>(\"ok\")")]
    public void Async_suffix_is_stripped_for_task_returns(string returnType, string body)
    {
        var result = GeneratorTestHarness.Run($$"""
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Mvc;
            using McpIt;

            [Route("api/orders")]
            public class OrdersController : ControllerBase
            {
                /// <summary>Loads an order by id.</summary>
                [McpTool][HttpGet("{id}")]
                public {{returnType}} LoadOrderAsync(int id) => {{body}};
            }
            """);

        AssertNoErrors(result);
        Assert.Equal(new[] { "loadOrder" }, ToolNames(result.AllGeneratedSource));
        Assert.Contains("Title = \"Load Order\"", result.AllGeneratedSource);
    }

    [Fact]
    public void Async_suffix_is_kept_for_non_task_return()
    {
        const string source = """
            using Microsoft.AspNetCore.Mvc;
            using McpIt;

            [Route("api/jobs")]
            public class JobsController : ControllerBase
            {
                /// <summary>Processes the job queue.</summary>
                [McpTool][HttpPost("process")]
                public string ProcessAsync() => "ok";
            }
            """;

        var result = GeneratorTestHarness.Run(source);

        AssertNoErrors(result);
        Assert.Equal(new[] { "processAsync" }, ToolNames(result.AllGeneratedSource));
        Assert.Contains("Title = \"Process Async\"", result.AllGeneratedSource);
        Assert.Equal(new[] { "processAsync" },
            ManifestToolNames(ManifestGeneratorTests.RunManifest(source).AllGeneratedSource));
    }

    [Fact]
    public void Method_named_just_Async_is_not_stripped_to_empty()
    {
        var result = GeneratorTestHarness.Run("""
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Mvc;
            using McpIt;

            [Route("api/x")]
            public class XController : ControllerBase
            {
                /// <summary>Runs the thing.</summary>
                [McpTool][HttpGet]
                public Task<string> Async() => Task.FromResult("ok");
            }
            """);

        Assert.Equal(new[] { "async" }, ToolNames(result.AllGeneratedSource));
    }

    [Fact]
    public void Explicit_name_and_title_are_used_verbatim()
    {
        const string source = """
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Mvc;
            using McpIt;

            [Route("api/orders")]
            [McpTool(NamePrefix = "shop_")]
            public class OrdersController : ControllerBase
            {
                /// <summary>Loads an order by id.</summary>
                [McpTool(Name = "loadOrderAsync", Title = "Load Order Async")][HttpGet("{id}")]
                public Task<string> LoadOrderAsync(int id) => Task.FromResult("ok");
            }
            """;

        var result = GeneratorTestHarness.Run(source);

        AssertNoErrors(result);
        Assert.Equal(new[] { "loadOrderAsync" }, ToolNames(result.AllGeneratedSource));
        Assert.Contains("Title = \"Load Order Async\"", result.AllGeneratedSource);
        Assert.Equal(new[] { "loadOrderAsync" },
            ManifestToolNames(ManifestGeneratorTests.RunManifest(source).AllGeneratedSource));
    }

    [Fact]
    public void Explicit_title_with_derived_name_strips_only_the_name()
    {
        var result = GeneratorTestHarness.Run("""
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Mvc;
            using McpIt;

            [Route("api/orders")]
            public class OrdersController : ControllerBase
            {
                /// <summary>Loads an order by id.</summary>
                [McpTool(Title = "Fetch One Order")][HttpGet("{id}")]
                public Task<string> LoadOrderAsync(int id) => Task.FromResult("ok");
            }
            """);

        Assert.Equal(new[] { "loadOrder" }, ToolNames(result.AllGeneratedSource));
        Assert.Contains("Title = \"Fetch One Order\"", result.AllGeneratedSource);
    }

    [Fact]
    public void Stripped_name_colliding_with_another_tool_keeps_the_suffix()
    {
        const string source = """
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Mvc;
            using McpIt;

            [Route("api/catalogue")]
            [McpTool(NamePrefix = "catalogue_")]
            public class CatalogueController : ControllerBase
            {
                /// <summary>Lists the supported countries from the cache.</summary>
                [McpTool][HttpGet("cached")]
                public string GetCountries() => "ok";

                /// <summary>Lists the supported countries from the database.</summary>
                [McpTool][HttpGet("fresh")]
                public Task<string> GetCountriesAsync() => Task.FromResult("ok");

                /// <summary>Lists the supported currencies.</summary>
                [McpTool][HttpGet("currencies")]
                public Task<string> GetCurrenciesAsync() => Task.FromResult("ok");
            }
            """;

        var result = GeneratorTestHarness.Run(source);

        AssertNoErrors(result);
        var expected = new[] { "catalogue_getCountries", "catalogue_getCountriesAsync", "catalogue_getCurrencies" };
        Assert.Equal(expected, ToolNames(result.AllGeneratedSource));
        Assert.Contains("Title = \"Get Countries Async\"", result.AllGeneratedSource);
        Assert.Contains("Title = \"Get Currencies\"", result.AllGeneratedSource);

        // The tool catalog and the manifest agree with the emitted tool names.
        Assert.Contains("McpToolDescriptor(\"catalogue_getCountriesAsync\")", result.AllGeneratedSource);
        Assert.Contains("McpToolDescriptor(\"catalogue_getCurrencies\")", result.AllGeneratedSource);
        Assert.Equal(expected, ManifestToolNames(ManifestGeneratorTests.RunManifest(source).AllGeneratedSource));
    }

    [Fact]
    public void Stripped_name_colliding_with_an_explicit_name_keeps_the_suffix()
    {
        var result = GeneratorTestHarness.Run("""
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Mvc;
            using McpIt;

            [Route("api/a")]
            public class AController : ControllerBase
            {
                /// <summary>Syncs everything.</summary>
                [McpTool(Name = "sync")][HttpPost("all")]
                public string SyncEverything() => "ok";
            }

            [Route("api/b")]
            public class BController : ControllerBase
            {
                /// <summary>Syncs one thing.</summary>
                [McpTool][HttpPost("one")]
                public Task SyncAsync() => Task.CompletedTask;
            }
            """);

        AssertNoErrors(result);
        Assert.Equal(new[] { "sync", "syncAsync" }, ToolNames(result.AllGeneratedSource));
    }

    [Fact]
    public void Minimal_api_method_group_handler_strips_async_suffix()
    {
        var result = GeneratorTestHarness.Run("""
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Builder;
            using McpIt;

            public static class Handlers
            {
                /// <summary>Gets an item by id.</summary>
                [McpTool]
                public static Task<string> GetItemAsync(int id) => Task.FromResult("ok");

                /// <summary>Counts the items.</summary>
                [McpTool]
                public static int CountAsync() => 0;
            }

            public static class AppHost
            {
                public static void Register(IEndpointRouteBuilder app)
                {
                    app.MapGet("/items/{id}", Handlers.GetItemAsync);
                    app.MapGet("/items/count", Handlers.CountAsync);
                }
            }
            """ + MinimalApiStub);

        AssertNoErrors(result);
        Assert.Equal(new[] { "countAsync", "getItem" }, ToolNames(result.AllGeneratedSource));
        Assert.Contains("Title = \"Get Item\"", result.AllGeneratedSource);
    }

    [Fact]
    public void Stripped_name_fingerprints_like_the_unsuffixed_method()
    {
        // Same surface except the method name's Async suffix: once stripped, both derive "loadOrder"
        // and fingerprint identically, so the AggregateHash differs from the 1.5.1 (suffixed) one.
        static string Source(string methodName) => $$"""
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Mvc;
            using McpIt;

            [Route("api/orders")]
            public class OrdersController : ControllerBase
            {
                /// <summary>Loads an order by id.</summary>
                [McpTool][HttpGet("{id}")]
                public Task<string> {{methodName}}(int id) => Task.FromResult("ok");
            }
            """;

        static string Hash(string generated) =>
            Regex.Match(generated, @"AggregateHash\s*=\s*""([0-9a-f]{64})""").Groups[1].Value;

        var stripped = Hash(ManifestGeneratorTests.RunManifest(Source("LoadOrderAsync")).AllGeneratedSource);
        var plain = Hash(ManifestGeneratorTests.RunManifest(Source("LoadOrder")).AllGeneratedSource);

        Assert.NotEmpty(stripped);
        Assert.Equal(plain, stripped);
    }
}
