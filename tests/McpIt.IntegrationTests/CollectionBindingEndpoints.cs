using System.ComponentModel;
using McpIt;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace McpIt.IntegrationTests.CollectionBinding;

// (#32) Endpoints for CollectionBindingTests: every kind of endpoint (an [ApiController]
// controller, a controller without [ApiController], a minimal-API method group and a minimal-API
// lambda) x GET/POST x a collection parameter WITHOUT a binding attribute. Each echoes what model
// binding gave it ("null" for a null collection), so the tests see whether the generated tool sent
// the values where ASP.NET Core binds them. Tool names: cb_<kind>_<verb>_<type>.
//
// Left out because ASP.NET Core itself can never bind them from the request (checked on .NET 8
// and .NET 10):
//   - minimal API, GET/DELETE, List<T> or an object: "Body was inferred but the method does not
//     allow inferred body parameters" when the endpoint is built (startup / first request).
//   - minimal API, IEnumerable<T> on any method: resolved from DI (IServiceProviderIsService
//     reports IEnumerable<> as a service), never from the request.

public class CbFilter
{
    public string? Name { get; set; }
    public int Page { get; set; }
}

internal static class Echo
{
    public static string Of<T>(IEnumerable<T>? values) => values is null ? "null" : string.Join(",", values);
    public static string Of(CbFilter? filter) => filter is null ? "null" : $"{filter.Name}:{filter.Page}";
}

[ApiController]
public class CbApiController : ControllerBase
{
    /// <summary>Echoes int[] ids (api controller, GET).</summary>
    /// <param name="ids">The ids.</param>
    [HttpGet("cb/api/get/intArr")]
    [McpTool(Name = "cb_api_get_intArr")]
    public string GetIntArr(int[] ids) => Echo.Of(ids);

    /// <summary>Echoes List&lt;int&gt; ids (api controller, GET).</summary>
    /// <param name="ids">The ids.</param>
    [HttpGet("cb/api/get/list")]
    [McpTool(Name = "cb_api_get_list")]
    public string GetList(List<int> ids) => Echo.Of(ids);

    /// <summary>Echoes IEnumerable&lt;int&gt; ids (api controller, GET).</summary>
    /// <param name="ids">The ids.</param>
    [HttpGet("cb/api/get/enumerable")]
    [McpTool(Name = "cb_api_get_enumerable")]
    public string GetEnumerable(IEnumerable<int> ids) => Echo.Of(ids);

    /// <summary>Echoes string[] ids (api controller, GET).</summary>
    /// <param name="ids">The ids.</param>
    [HttpGet("cb/api/get/strArr")]
    [McpTool(Name = "cb_api_get_strArr")]
    public string GetStrArr(string[] ids) => Echo.Of(ids);

    /// <summary>Echoes Guid[] ids (api controller, GET).</summary>
    /// <param name="ids">The ids.</param>
    [HttpGet("cb/api/get/guidArr")]
    [McpTool(Name = "cb_api_get_guidArr")]
    public string GetGuidArr(Guid[] ids) => Echo.Of(ids);

    /// <summary>Echoes int[]? ids (api controller, GET).</summary>
    /// <param name="ids">The ids.</param>
    [HttpGet("cb/api/get/nullableArr")]
    [McpTool(Name = "cb_api_get_nullableArr")]
    public string GetNullableArr(int[]? ids) => Echo.Of(ids);

    /// <summary>Echoes a filter object (api controller, GET).</summary>
    /// <param name="filter">The filter.</param>
    [HttpGet("cb/api/get/object")]
    [McpTool(Name = "cb_api_get_object")]
    public string GetObject(CbFilter filter) => Echo.Of(filter);

    /// <summary>Echoes int[] ids (api controller, POST).</summary>
    /// <param name="ids">The ids.</param>
    [HttpPost("cb/api/post/intArr")]
    [McpTool(Name = "cb_api_post_intArr", AllowDestructive = true)]
    public string PostIntArr(int[] ids) => Echo.Of(ids);

    /// <summary>Echoes List&lt;int&gt; ids (api controller, POST).</summary>
    /// <param name="ids">The ids.</param>
    [HttpPost("cb/api/post/list")]
    [McpTool(Name = "cb_api_post_list", AllowDestructive = true)]
    public string PostList(List<int> ids) => Echo.Of(ids);

    /// <summary>Echoes IEnumerable&lt;int&gt; ids (api controller, POST).</summary>
    /// <param name="ids">The ids.</param>
    [HttpPost("cb/api/post/enumerable")]
    [McpTool(Name = "cb_api_post_enumerable", AllowDestructive = true)]
    public string PostEnumerable(IEnumerable<int> ids) => Echo.Of(ids);

    /// <summary>Echoes string[] ids (api controller, POST).</summary>
    /// <param name="ids">The ids.</param>
    [HttpPost("cb/api/post/strArr")]
    [McpTool(Name = "cb_api_post_strArr", AllowDestructive = true)]
    public string PostStrArr(string[] ids) => Echo.Of(ids);

    /// <summary>Echoes Guid[] ids (api controller, POST).</summary>
    /// <param name="ids">The ids.</param>
    [HttpPost("cb/api/post/guidArr")]
    [McpTool(Name = "cb_api_post_guidArr", AllowDestructive = true)]
    public string PostGuidArr(Guid[] ids) => Echo.Of(ids);

    /// <summary>Echoes int[]? ids (api controller, POST).</summary>
    /// <param name="ids">The ids.</param>
    [HttpPost("cb/api/post/nullableArr")]
    [McpTool(Name = "cb_api_post_nullableArr", AllowDestructive = true)]
    public string PostNullableArr(int[]? ids) => Echo.Of(ids);

    /// <summary>Echoes a filter object (api controller, POST).</summary>
    /// <param name="filter">The filter.</param>
    [HttpPost("cb/api/post/object")]
    [McpTool(Name = "cb_api_post_object", AllowDestructive = true)]
    public string PostObject(CbFilter filter) => Echo.Of(filter);

}

public class CbPlainController : ControllerBase
{
    /// <summary>Echoes int[] ids (plain controller, GET).</summary>
    /// <param name="ids">The ids.</param>
    [HttpGet("cb/plain/get/intArr")]
    [McpTool(Name = "cb_plain_get_intArr")]
    public string GetIntArr(int[] ids) => Echo.Of(ids);

    /// <summary>Echoes List&lt;int&gt; ids (plain controller, GET).</summary>
    /// <param name="ids">The ids.</param>
    [HttpGet("cb/plain/get/list")]
    [McpTool(Name = "cb_plain_get_list")]
    public string GetList(List<int> ids) => Echo.Of(ids);

    /// <summary>Echoes IEnumerable&lt;int&gt; ids (plain controller, GET).</summary>
    /// <param name="ids">The ids.</param>
    [HttpGet("cb/plain/get/enumerable")]
    [McpTool(Name = "cb_plain_get_enumerable")]
    public string GetEnumerable(IEnumerable<int> ids) => Echo.Of(ids);

    /// <summary>Echoes string[] ids (plain controller, GET).</summary>
    /// <param name="ids">The ids.</param>
    [HttpGet("cb/plain/get/strArr")]
    [McpTool(Name = "cb_plain_get_strArr")]
    public string GetStrArr(string[] ids) => Echo.Of(ids);

    /// <summary>Echoes Guid[] ids (plain controller, GET).</summary>
    /// <param name="ids">The ids.</param>
    [HttpGet("cb/plain/get/guidArr")]
    [McpTool(Name = "cb_plain_get_guidArr")]
    public string GetGuidArr(Guid[] ids) => Echo.Of(ids);

    /// <summary>Echoes int[]? ids (plain controller, GET).</summary>
    /// <param name="ids">The ids.</param>
    [HttpGet("cb/plain/get/nullableArr")]
    [McpTool(Name = "cb_plain_get_nullableArr")]
    public string GetNullableArr(int[]? ids) => Echo.Of(ids);

    /// <summary>Echoes a filter object (plain controller, GET).</summary>
    /// <param name="filter">The filter.</param>
    [HttpGet("cb/plain/get/object")]
    [McpTool(Name = "cb_plain_get_object")]
    public string GetObject(CbFilter filter) => Echo.Of(filter);

    /// <summary>Echoes int[] ids (plain controller, POST).</summary>
    /// <param name="ids">The ids.</param>
    [HttpPost("cb/plain/post/intArr")]
    [McpTool(Name = "cb_plain_post_intArr", AllowDestructive = true)]
    public string PostIntArr(int[] ids) => Echo.Of(ids);

    /// <summary>Echoes List&lt;int&gt; ids (plain controller, POST).</summary>
    /// <param name="ids">The ids.</param>
    [HttpPost("cb/plain/post/list")]
    [McpTool(Name = "cb_plain_post_list", AllowDestructive = true)]
    public string PostList(List<int> ids) => Echo.Of(ids);

    /// <summary>Echoes IEnumerable&lt;int&gt; ids (plain controller, POST).</summary>
    /// <param name="ids">The ids.</param>
    [HttpPost("cb/plain/post/enumerable")]
    [McpTool(Name = "cb_plain_post_enumerable", AllowDestructive = true)]
    public string PostEnumerable(IEnumerable<int> ids) => Echo.Of(ids);

    /// <summary>Echoes string[] ids (plain controller, POST).</summary>
    /// <param name="ids">The ids.</param>
    [HttpPost("cb/plain/post/strArr")]
    [McpTool(Name = "cb_plain_post_strArr", AllowDestructive = true)]
    public string PostStrArr(string[] ids) => Echo.Of(ids);

    /// <summary>Echoes Guid[] ids (plain controller, POST).</summary>
    /// <param name="ids">The ids.</param>
    [HttpPost("cb/plain/post/guidArr")]
    [McpTool(Name = "cb_plain_post_guidArr", AllowDestructive = true)]
    public string PostGuidArr(Guid[] ids) => Echo.Of(ids);

    /// <summary>Echoes int[]? ids (plain controller, POST).</summary>
    /// <param name="ids">The ids.</param>
    [HttpPost("cb/plain/post/nullableArr")]
    [McpTool(Name = "cb_plain_post_nullableArr", AllowDestructive = true)]
    public string PostNullableArr(int[]? ids) => Echo.Of(ids);

    /// <summary>Echoes a filter object (plain controller, POST).</summary>
    /// <param name="filter">The filter.</param>
    [HttpPost("cb/plain/post/object")]
    [McpTool(Name = "cb_plain_post_object", AllowDestructive = true)]
    public string PostObject(CbFilter filter) => Echo.Of(filter);

}

public static class CbHandlers
{
    /// <summary>Echoes int[] ids (minimal-API method group, GET).</summary>
    /// <param name="ids">The ids.</param>
    [McpTool(Name = "cb_group_get_intArr")]
    public static string GetIntArr(int[] ids) => Echo.Of(ids);

    /// <summary>Echoes string[] ids (minimal-API method group, GET).</summary>
    /// <param name="ids">The ids.</param>
    [McpTool(Name = "cb_group_get_strArr")]
    public static string GetStrArr(string[] ids) => Echo.Of(ids);

    /// <summary>Echoes Guid[] ids (minimal-API method group, GET).</summary>
    /// <param name="ids">The ids.</param>
    [McpTool(Name = "cb_group_get_guidArr")]
    public static string GetGuidArr(Guid[] ids) => Echo.Of(ids);

    /// <summary>Echoes int[]? ids (minimal-API method group, GET).</summary>
    /// <param name="ids">The ids.</param>
    [McpTool(Name = "cb_group_get_nullableArr")]
    public static string GetNullableArr(int[]? ids) => Echo.Of(ids);

    /// <summary>Echoes int[] ids (minimal-API method group, POST).</summary>
    /// <param name="ids">The ids.</param>
    [McpTool(Name = "cb_group_post_intArr", AllowDestructive = true)]
    public static string PostIntArr(int[] ids) => Echo.Of(ids);

    /// <summary>Echoes List&lt;int&gt; ids (minimal-API method group, POST).</summary>
    /// <param name="ids">The ids.</param>
    [McpTool(Name = "cb_group_post_list", AllowDestructive = true)]
    public static string PostList(List<int> ids) => Echo.Of(ids);

    /// <summary>Echoes string[] ids (minimal-API method group, POST).</summary>
    /// <param name="ids">The ids.</param>
    [McpTool(Name = "cb_group_post_strArr", AllowDestructive = true)]
    public static string PostStrArr(string[] ids) => Echo.Of(ids);

    /// <summary>Echoes Guid[] ids (minimal-API method group, POST).</summary>
    /// <param name="ids">The ids.</param>
    [McpTool(Name = "cb_group_post_guidArr", AllowDestructive = true)]
    public static string PostGuidArr(Guid[] ids) => Echo.Of(ids);

    /// <summary>Echoes int[]? ids (minimal-API method group, POST).</summary>
    /// <param name="ids">The ids.</param>
    [McpTool(Name = "cb_group_post_nullableArr", AllowDestructive = true)]
    public static string PostNullableArr(int[]? ids) => Echo.Of(ids);

    /// <summary>Echoes a filter object (minimal-API method group, POST).</summary>
    /// <param name="filter">The filter.</param>
    [McpTool(Name = "cb_group_post_object", AllowDestructive = true)]
    public static string PostObject(CbFilter filter) => Echo.Of(filter);

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/cb/group/get/intArr", GetIntArr);
        app.MapGet("/cb/group/get/strArr", GetStrArr);
        app.MapGet("/cb/group/get/guidArr", GetGuidArr);
        app.MapGet("/cb/group/get/nullableArr", GetNullableArr);
        app.MapPost("/cb/group/post/intArr", PostIntArr);
        app.MapPost("/cb/group/post/list", PostList);
        app.MapPost("/cb/group/post/strArr", PostStrArr);
        app.MapPost("/cb/group/post/guidArr", PostGuidArr);
        app.MapPost("/cb/group/post/nullableArr", PostNullableArr);
        app.MapPost("/cb/group/post/object", PostObject);

        app.MapGet("/cb/lambda/get/intArr", [McpTool(Name = "cb_lambda_get_intArr")] [Description("Echoes int[] ids (minimal-API lambda, GET).")] (int[] ids) => Echo.Of(ids));
        app.MapGet("/cb/lambda/get/strArr", [McpTool(Name = "cb_lambda_get_strArr")] [Description("Echoes string[] ids (minimal-API lambda, GET).")] (string[] ids) => Echo.Of(ids));
        app.MapGet("/cb/lambda/get/guidArr", [McpTool(Name = "cb_lambda_get_guidArr")] [Description("Echoes Guid[] ids (minimal-API lambda, GET).")] (Guid[] ids) => Echo.Of(ids));
        app.MapGet("/cb/lambda/get/nullableArr", [McpTool(Name = "cb_lambda_get_nullableArr")] [Description("Echoes int[]? ids (minimal-API lambda, GET).")] (int[]? ids) => Echo.Of(ids));
        app.MapPost("/cb/lambda/post/intArr", [McpTool(Name = "cb_lambda_post_intArr", AllowDestructive = true)] [Description("Echoes int[] ids (minimal-API lambda, POST).")] (int[] ids) => Echo.Of(ids));
        app.MapPost("/cb/lambda/post/list", [McpTool(Name = "cb_lambda_post_list", AllowDestructive = true)] [Description("Echoes List<int> ids (minimal-API lambda, POST).")] (List<int> ids) => Echo.Of(ids));
        app.MapPost("/cb/lambda/post/strArr", [McpTool(Name = "cb_lambda_post_strArr", AllowDestructive = true)] [Description("Echoes string[] ids (minimal-API lambda, POST).")] (string[] ids) => Echo.Of(ids));
        app.MapPost("/cb/lambda/post/guidArr", [McpTool(Name = "cb_lambda_post_guidArr", AllowDestructive = true)] [Description("Echoes Guid[] ids (minimal-API lambda, POST).")] (Guid[] ids) => Echo.Of(ids));
        app.MapPost("/cb/lambda/post/nullableArr", [McpTool(Name = "cb_lambda_post_nullableArr", AllowDestructive = true)] [Description("Echoes int[]? ids (minimal-API lambda, POST).")] (int[]? ids) => Echo.Of(ids));
        app.MapPost("/cb/lambda/post/object", [McpTool(Name = "cb_lambda_post_object", AllowDestructive = true)] [Description("Echoes a filter object (minimal-API lambda, POST).")] (CbFilter filter) => Echo.Of(filter));
    }
}
