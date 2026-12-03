namespace McpIt.Generator.Tests;

/// <summary>
/// MVC route tokens ([controller], [action], [area]) must be expanded in the loopback path,
/// otherwise the generated tool calls "/api/%5Bcontroller%5D/..." and gets a 404 (issue #7).
/// </summary>
public class RouteTokenTests
{
    [Fact]
    public void Controller_token_is_replaced_with_class_name_without_suffix()
    {
        var result = GeneratorTestHarness.Run("""
            using Microsoft.AspNetCore.Mvc;
            using McpIt;

            [ApiController]
            [Route("api/[controller]")]
            public class CatalogueController : ControllerBase
            {
                /// <summary>Lists the supported countries.</summary>
                [HttpGet("GetCountries")]
                [McpTool(Name = "getCountries")]
                public IActionResult GetCountries() => Ok(new[] { "KZ", "TR" });
            }
            """);

        Assert.Contains("\"api/Catalogue/GetCountries\"", result.AllGeneratedSource);
        Assert.DoesNotContain("[controller]", result.AllGeneratedSource);
    }

    [Fact]
    public void Controller_token_is_case_insensitive()
    {
        var result = GeneratorTestHarness.Run("""
            using Microsoft.AspNetCore.Mvc;
            using McpIt;

            [Route("api/[Controller]")]
            public class OrdersController : ControllerBase
            {
                /// <summary>Gets an order by id.</summary>
                [McpTool][HttpGet("{id}")]
                public string Get(int id) => "ok";
            }
            """);

        Assert.Contains("\"api/Orders/\"", result.AllGeneratedSource);
        Assert.DoesNotContain("[Controller]", result.AllGeneratedSource);
    }

    [Fact]
    public void Versioning_ControllerName_attribute_overrides_class_name()
    {
        var result = GeneratorTestHarness.Run("""
            using Microsoft.AspNetCore.Mvc;
            using Asp.Versioning;
            using McpIt;

            [ControllerName("catalog")]
            [Route("api/[controller]")]
            public class CatalogueController : ControllerBase
            {
                /// <summary>Lists the supported countries.</summary>
                [McpTool][HttpGet("countries")]
                public string Countries() => "ok";
            }

            namespace Asp.Versioning
            {
                [System.AttributeUsage(System.AttributeTargets.Class)]
                public sealed class ControllerNameAttribute : System.Attribute
                {
                    public ControllerNameAttribute(string name) { }
                }
            }
            """);

        Assert.Empty(result.CompilationDiagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).Select(d => d.ToString()));
        Assert.Contains("\"api/catalog/countries\"", result.AllGeneratedSource);
    }

    [Fact]
    public void Action_token_uses_method_name_without_async_suffix()
    {
        var result = GeneratorTestHarness.Run("""
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Mvc;
            using McpIt;

            [Route("api/[controller]/[action]")]
            public class ReportsController : ControllerBase
            {
                /// <summary>Builds the daily report.</summary>
                [McpTool][HttpGet]
                public Task<string> DailyAsync() => Task.FromResult("ok");
            }
            """);

        Assert.Contains("\"api/Reports/Daily\"", result.AllGeneratedSource);
        Assert.DoesNotContain("[action]", result.AllGeneratedSource);
    }

    [Fact]
    public void ActionName_attribute_overrides_method_name()
    {
        var result = GeneratorTestHarness.Run("""
            using Microsoft.AspNetCore.Mvc;
            using McpIt;

            [Route("api/[controller]")]
            public class ReportsController : ControllerBase
            {
                /// <summary>Builds the weekly report.</summary>
                [McpTool][HttpGet("[action]")]
                [ActionName("weekly-summary")]
                public string Weekly() => "ok";
            }
            """);

        Assert.Contains("\"api/Reports/weekly-summary\"", result.AllGeneratedSource);
    }

    [Fact]
    public void Area_token_uses_Area_attribute()
    {
        var result = GeneratorTestHarness.Run("""
            using Microsoft.AspNetCore.Mvc;
            using McpIt;

            [Area("Admin")]
            [Route("[area]/[controller]")]
            public class UsersController : ControllerBase
            {
                /// <summary>Lists all users.</summary>
                [McpTool][HttpGet("list")]
                public string List() => "ok";
            }
            """);

        Assert.Contains("\"Admin/Users/list\"", result.AllGeneratedSource);
    }

    [Fact]
    public void Route_on_base_controller_is_inherited_and_expanded_for_derived_class()
    {
        var result = GeneratorTestHarness.Run("""
            using Microsoft.AspNetCore.Mvc;
            using McpIt;

            [ApiController]
            [Route("api/[controller]")]
            public abstract class ApiControllerBase : ControllerBase { }

            public class InvoicesController : ApiControllerBase
            {
                /// <summary>Gets an invoice by id.</summary>
                [McpTool][HttpGet("{id}")]
                public string Get(int id) => "ok";
            }
            """);

        Assert.Contains("\"api/Invoices/\"", result.AllGeneratedSource);
    }

    [Fact]
    public void Escaped_brackets_become_literal_brackets()
    {
        var result = GeneratorTestHarness.Run("""
            using Microsoft.AspNetCore.Mvc;
            using McpIt;

            [Route("api/[controller]")]
            public class TagsController : ControllerBase
            {
                /// <summary>Gets the raw tag list.</summary>
                [McpTool][HttpGet("[[raw]]")]
                public string Raw() => "ok";
            }
            """);

        Assert.Contains("\"api/Tags/[raw]\"", result.AllGeneratedSource);
    }

    [Fact]
    public void Route_tokens_combine_with_api_version_token()
    {
        var result = GeneratorTestHarness.Run("""
            using Microsoft.AspNetCore.Mvc;
            using Asp.Versioning;
            using McpIt;

            [ApiVersion("2.0")]
            [Route("api/v{version:apiVersion}/[controller]")]
            public class AccountController : ControllerBase
            {
                /// <summary>Account info.</summary>
                [McpTool][HttpGet("info")]
                public string Info() => "ok";
            }

            namespace Asp.Versioning
            {
                [System.AttributeUsage(System.AttributeTargets.Class | System.AttributeTargets.Method, AllowMultiple = true)]
                public sealed class ApiVersionAttribute : System.Attribute
                {
                    public ApiVersionAttribute(string version) { }
                }
            }
            """);

        Assert.Contains("api/v2/Account/info", result.AllGeneratedSource);
    }
}
