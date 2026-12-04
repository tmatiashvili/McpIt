using Microsoft.CodeAnalysis;

namespace McpIt.Generator.Tests;

/// <summary>
/// Issue #20: tool and parameter descriptions built from XML doc comments keep the text of
/// &lt;see cref&gt;, &lt;paramref&gt; and friends, and collapse the indentation left by
/// continuation <c>///</c> lines.
/// </summary>
public class DocTextTests
{
    private static string Wrap(string method) => $$"""
        using McpIt;
        using Microsoft.AspNetCore.Mvc;
        namespace Demo
        {
            namespace Services
            {
                public static class CityNames
                {
                    public const int MaxCityUids = 50;
                    public static string Lookup(int id, string lang) => "";
                }
                public class Box<T> { }
            }

            [Route("cities")]
            public class CitiesController : ControllerBase { {{method}} }
        }
        """;

    private static string Desc(string text) =>
        "[global::System.ComponentModel.Description(\"" + text + "\")]";

    [Fact]
    public void Issue_example_keeps_cref_text_and_collapses_indentation()
    {
        var src = Wrap("""
            /// <summary>
            /// The cities named in the request's language - ru from <see cref="Services.CityNames"/>, else the catalogue's
            ///     English name. <c>cityUids</c> = comma-separated ids, at most <see cref="Services.CityNames.MaxCityUids"/>.
            /// </summary>
            [HttpGet]
            [McpTool]
            public string GetCities(string cityUids) => "ok";
            """);

        var generated = GeneratorTestHarness.Run(src).AllGeneratedSource;

        Assert.Contains(Desc(
            "The cities named in the request's language - ru from CityNames, else the catalogue's English name. "
            + "cityUids = comma-separated ids, at most MaxCityUids."), generated);
    }

    [Fact]
    public void Param_description_keeps_paramref_cref_and_langword_and_collapses_whitespace()
    {
        var src = Wrap("""
            /// <summary>Gets cities.</summary>
            /// <param name="cityUids">Comma-separated ids, at most <see cref="Services.CityNames.MaxCityUids"/>;
            ///     ignored when <paramref name="all"/> is true or this is <see langword="null"/>.</param>
            /// <param name="all">Return every city.</param>
            [HttpGet]
            [McpTool]
            public string GetCities(string? cityUids, bool all) => "ok";
            """);

        var generated = GeneratorTestHarness.Run(src).AllGeneratedSource;

        Assert.Contains(Desc(
            "Comma-separated ids, at most MaxCityUids; ignored when all is true or this is null."), generated);
    }

    [Fact]
    public void See_with_inner_text_uses_the_text_and_href_falls_back_to_the_url()
    {
        var src = Wrap("""
            /// <summary>Uses <see cref="Services.CityNames">the city table</see>, see
            /// <see href="https://example.com/docs">the docs</see> or <see href="https://example.com/raw"/>.</summary>
            [HttpGet]
            [McpTool]
            public string GetCities() => "ok";
            """);

        var generated = GeneratorTestHarness.Run(src).AllGeneratedSource;

        Assert.Contains(Desc(
            "Uses the city table, see the docs or https://example.com/raw."), generated);
    }

    [Fact]
    public void Cref_to_generic_type_method_and_unresolved_symbol_uses_the_simple_name()
    {
        var src = Wrap("""
            /// <summary>Wraps <see cref="Services.Box{T}"/> via <seealso cref="Services.CityNames.Lookup(int, string)"/>
            /// and <see cref="Nowhere.Missing.Thing"/>; <typeparamref name="T"/> is ignored here.</summary>
            [HttpGet]
            [McpTool]
            public string GetCities() => "ok";
            """);

        var generated = GeneratorTestHarness.Run(src).AllGeneratedSource;

        Assert.Contains(Desc(
            "Wraps Box via Lookup and Thing; T is ignored here."), generated);
    }

    [Fact]
    public void Para_and_code_blocks_keep_their_text()
    {
        // <para> becomes a line break; the emitter folds line breaks in [Description] to a space.
        var src = Wrap("""
            /// <summary>
            ///   First paragraph.
            ///   <para>Second   paragraph with <code>x = 1</code>.</para>
            /// </summary>
            [HttpGet]
            [McpTool]
            public string GetCities() => "ok";
            """);

        var generated = GeneratorTestHarness.Run(src).AllGeneratedSource;

        Assert.Contains(Desc("First paragraph. Second paragraph with x = 1."), generated);
    }

    [Fact]
    public void Minimal_api_method_group_handler_gets_the_same_cleanup()
    {
        var src = $$"""
            using McpIt;
            using Microsoft.AspNetCore.Builder;

            namespace Demo
            {
                public static class Handlers
                {
                    /// <summary>
                    /// Gets an item, see <see cref="Handlers.GetItem(int)"/>,
                    ///     by <paramref name="id"/>.
                    /// </summary>
                    /// <param name="id">The id, never <see langword="null"/>
                    ///     here.</param>
                    [McpTool]
                    public static string GetItem(int id) => "ok";
                }

                public class AppHost : IEndpointRouteBuilder
                {
                    public void Register(IEndpointRouteBuilder app)
                    {
                        app.MapGet("/items/{id}", Handlers.GetItem);
                    }
                }
            }
            {{MinimalApiGeneratorTests.Stub}}
            """;

        var result = GeneratorTestHarness.Run(src);

        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains(Desc("Gets an item, see GetItem, by id."), result.AllGeneratedSource);
        Assert.Contains(Desc("The id, never null here."), result.AllGeneratedSource);
    }

    [Fact]
    public void Manifest_hash_uses_the_cleaned_description()
    {
        const string multiLine = """
            using McpIt;
            using Microsoft.AspNetCore.Mvc;
            namespace Demo;
            [Route("orders")]
            public class OrdersController : ControllerBase
            {
                /// <summary>
                /// Gets an order by <paramref name="id"/>,
                ///     never <see langword="null"/>.
                /// </summary>
                [HttpGet("{id}")]
                [McpTool]
                public string GetOrder(int id) => "{}";
            }
            """;
        const string plain = """
            using McpIt;
            using Microsoft.AspNetCore.Mvc;
            namespace Demo;
            [Route("orders")]
            public class OrdersController : ControllerBase
            {
                /// <summary>Gets an order by id, never null.</summary>
                [HttpGet("{id}")]
                [McpTool]
                public string GetOrder(int id) => "{}";
            }
            """;

        var hashMultiLine = ManifestGeneratorTests.ExtractAggregateHash(
            ManifestGeneratorTests.RunManifest(multiLine).AllGeneratedSource);
        var hashPlain = ManifestGeneratorTests.ExtractAggregateHash(
            ManifestGeneratorTests.RunManifest(plain).AllGeneratedSource);

        Assert.Equal(64, hashPlain.Length);
        Assert.Equal(hashPlain, hashMultiLine);
    }
}
