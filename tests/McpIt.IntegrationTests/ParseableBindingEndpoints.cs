using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using McpIt;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;

namespace McpIt.IntegrationTests.ParseableBinding;

// (#33) Endpoints for ParseableBindingTests: types ASP.NET Core binds from one string through
// their own parser, on every kind of endpoint. Each echoes what model binding gave it, so the
// tests see whether the string the agent passed reached the parser unchanged.

/// <summary>A strongly-typed id as a positional record with a static TryParse and no ToString override.</summary>
public record PbRecId(int Value)
{
    public static bool TryParse(string? s, out PbRecId id)
    {
        var ok = int.TryParse(s, out var v);
        id = new PbRecId(v);
        return ok;
    }
}

/// <summary>An id that implements IParsable&lt;T&gt; explicitly: it has no public TryParse member.</summary>
public readonly record struct PbExplId(int Value) : IParsable<PbExplId>
{
    static PbExplId IParsable<PbExplId>.Parse(string s, IFormatProvider? provider) => new(int.Parse(s, provider));

    static bool IParsable<PbExplId>.TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out PbExplId result)
    {
        var ok = int.TryParse(s, provider, out var v);
        result = new PbExplId(v);
        return ok;
    }

    public override string ToString() => "not-the-wire-format";
}

/// <summary>A base class whose TryParse(string, out T) serves its derived ids (CRTP).</summary>
public abstract class PbIdBase<T> where T : PbIdBase<T>, new()
{
    public int Value { get; set; }

    public static bool TryParse(string? s, out T result)
    {
        var ok = int.TryParse(s, out var v);
        result = new T { Value = v };
        return ok;
    }
}

/// <summary>An id that inherits its TryParse from PbIdBase.</summary>
public sealed class PbInheritedId : PbIdBase<PbInheritedId> { }

/// <summary>A base class whose TryParse returns the base type: ASP.NET Core still treats derived types as one-string values.</summary>
public class PbTpBase
{
    public string V { get; set; } = "";

    public static bool TryParse(string? s, out PbTpBase result)
    {
        result = new PbTpBase { V = s ?? "" };
        return true;
    }
}

/// <summary>Derives TryParse from PbTpBase.</summary>
public class PbTpDerived : PbTpBase { }

/// <summary>A query object with members parsed from one string.</summary>
public class PbFilter
{
    public PbRecId? Id { get; set; }
    public string? Q { get; set; }
    public PbExplId Ex { get; set; }
    public int Page { get; set; } = 7;
}

/// <summary>[AsParameters] arguments with a member parsed from one string.</summary>
public record PbArgs(PbRecId Id, string? Q);

/// <summary>A paging contract bound by a custom model binder.</summary>
public interface IPbPaging { int Page { get; } }

/// <summary>Reads the paging value by the model name, as the canonical custom binder does.</summary>
public sealed class PbPagingBinder : IModelBinder
{
    private sealed class Paging(int page) : IPbPaging { public int Page { get; } = page; }

    public Task BindModelAsync(ModelBindingContext bindingContext)
    {
        var value = bindingContext.ValueProvider.GetValue(bindingContext.ModelName).FirstValue;
        bindingContext.Result = int.TryParse(value, out var page)
            ? ModelBindingResult.Success(new Paging(page))
            : ModelBindingResult.Failed();
        return Task.CompletedTask;
    }
}

/// <summary>An item of a collection only bound from indexed keys.</summary>
public class PbItem { public string? Name { get; set; } }

/// <summary>A JSON body.</summary>
public class PbDto { public string? Name { get; set; } }

/// <summary>A [FromForm] model with members parsed from one string, nested and in collection items.</summary>
public class PbFormModel
{
    public PbRecId? Id { get; set; }
    public string? Note { get; set; }
    public PbFormInner? Inner { get; set; }
    public List<PbRecId>? Ids { get; set; }
    public List<PbFormRow>? Rows { get; set; }
}

/// <summary>A nested form object.</summary>
public class PbFormInner { public PbRecId? Ref { get; set; } }

/// <summary>A form collection item.</summary>
public class PbFormRow { public PbRecId? Rid { get; set; } public string? N { get; set; } }

/// <summary>Binds itself from the request with BindAsync (minimal APIs), ahead of its TryParse.</summary>
public class PbSelfBound
{
    public int V { get; set; }

    public static bool TryParse(string? s, out PbSelfBound result)
    {
        result = new PbSelfBound { V = int.TryParse(s, out var v) ? v : -1 };
        return true;
    }

    public static ValueTask<PbSelfBound?> BindAsync(HttpContext context, System.Reflection.ParameterInfo parameter) =>
        ValueTask.FromResult<PbSelfBound?>(new PbSelfBound { V = 1000 });
}

/// <summary>A service with no data, registered in DI by the test app.</summary>
public sealed class PbClock { public string Now() => "tick"; }

[ApiController]
public class PbApiController : ControllerBase
{
    /// <summary>Echoes a record id from the query (api controller).</summary>
    /// <param name="id">The id.</param>
    [HttpGet("pb/api/recId")]
    [McpTool(Name = "pb_api_recId")]
    public string RecId(PbRecId id) => $"id{id.Value}";

    /// <summary>Echoes a record id from the route (api controller).</summary>
    /// <param name="id">The id.</param>
    [HttpGet("pb/api/{id}/route")]
    [McpTool(Name = "pb_api_route")]
    public string Route([FromRoute] PbRecId id) => $"id{id.Value}";

    /// <summary>Echoes record ids from the query (api controller).</summary>
    /// <param name="ids">The ids.</param>
    [HttpGet("pb/api/recIds")]
    [McpTool(Name = "pb_api_recIds")]
    public string RecIds([FromQuery] PbRecId[] ids) => string.Join(",", ids.Select(i => i.Value));

    /// <summary>Echoes an id parsed through an explicit IParsable implementation (api controller).</summary>
    /// <param name="id">The id.</param>
    [HttpGet("pb/api/explId")]
    [McpTool(Name = "pb_api_explId")]
    public string ExplId(PbExplId id) => $"id{id.Value}";

    /// <summary>Echoes an optional explicit-IParsable id (api controller).</summary>
    /// <param name="id">The id.</param>
    [HttpGet("pb/api/explIdOptional")]
    [McpTool(Name = "pb_api_explIdOptional")]
    public string ExplIdOptional(PbExplId? id) => id is null ? "none" : $"id{id.Value.Value}";

    /// <summary>Echoes an id whose TryParse is inherited from a base class (api controller).</summary>
    /// <param name="id">The id.</param>
    [HttpGet("pb/api/inherited")]
    [McpTool(Name = "pb_api_inherited")]
    public string Inherited(PbInheritedId id) => $"id{id.Value}";

    /// <summary>Echoes a query object whose members are parsed from strings (api controller).</summary>
    /// <param name="filter">The filter.</param>
    [HttpGet("pb/api/filter")]
    [McpTool(Name = "pb_api_filter")]
    public string Filter([FromQuery] PbFilter filter) => $"{filter.Id?.Value}|{filter.Q}|{filter.Ex.Value}|{filter.Page}|q={Request.QueryString}";

    /// <summary>Echoes a paging value bound by a custom model binder (api controller).</summary>
    /// <param name="paging">The paging value.</param>
    [HttpGet("pb/api/paging")]
    [McpTool(Name = "pb_api_paging")]
    public string Paging([ModelBinder(typeof(PbPagingBinder))] IPbPaging paging) => $"p{paging.Page}";
}

public class PbPlainController : Controller
{
    /// <summary>Echoes a record id from the query (controller without [ApiController]).</summary>
    /// <param name="id">The id.</param>
    [HttpGet("pb/plain/recId")]
    [McpTool(Name = "pb_plain_recId")]
    public string RecId(PbRecId id) => id is null ? "null" : $"id{id.Value}";

    /// <summary>Echoes a record id from the route (controller without [ApiController]).</summary>
    /// <param name="id">The id.</param>
    [HttpGet("pb/plain/{id}/route")]
    [McpTool(Name = "pb_plain_route")]
    public string Route(PbRecId id) => id is null ? "null" : $"id{id.Value}";

    /// <summary>Echoes record ids from the query (controller without [ApiController]).</summary>
    /// <param name="ids">The ids.</param>
    [HttpGet("pb/plain/recIds")]
    [McpTool(Name = "pb_plain_recIds")]
    public string RecIds(List<PbRecId> ids) => string.Join(",", ids.Select(i => i.Value));

    /// <summary>Echoes the query of a derived type whose TryParse returns its base type.</summary>
    /// <param name="value">The value.</param>
    [HttpGet("pb/plain/derived")]
    [McpTool(Name = "pb_plain_derived")]
    public string Derived(PbTpDerived value) => $"{(value is null ? "null" : value.V)}|q={Request.QueryString}";

    /// <summary>Echoes a paging value bound by a custom model binder named by the attribute.</summary>
    /// <param name="paging">The paging value.</param>
    [HttpGet("pb/plain/paging")]
    [McpTool(Name = "pb_plain_paging")]
    public string Paging([ModelBinder(typeof(PbPagingBinder), Name = "p")] IPbPaging paging) => $"p{paging.Page}|q={Request.QueryString}";

    /// <summary>Echoes a form model whose members are parsed from strings.</summary>
    /// <param name="m">The model.</param>
    /// <param name="other">A parsed form value.</param>
    [HttpPost("pb/plain/form")]
    [McpTool(Name = "pb_plain_form", AllowDestructive = true)]
    public string Form([FromForm] PbFormModel m, [FromForm] PbRecId other) =>
        $"{m.Id?.Value}|{m.Note}|{m.Inner?.Ref?.Value}|{string.Join(",", m.Ids?.Select(i => i.Value) ?? [])}|" +
        $"{string.Join(",", m.Rows?.Select(r => r.Rid?.Value + ":" + r.N) ?? [])}|{other?.Value}";

    /// <summary>Echoes an explicit body next to a collection of objects.</summary>
    /// <param name="items">Items, bound only from indexed keys.</param>
    /// <param name="dto">The body.</param>
    [HttpPost("pb/plain/listAndBody")]
    [McpTool(Name = "pb_plain_listAndBody", AllowDestructive = true)]
    public string ListAndBody(List<PbItem> items, [FromBody] PbDto dto) => $"{dto?.Name}|{items?.Count}";
}

public static class PbHandlers
{
    /// <summary>Echoes a record id from the query (minimal-API method group).</summary>
    /// <param name="id">The id.</param>
    [McpTool(Name = "pb_group_recId")]
    public static string RecId(PbRecId id) => $"id{id.Value}";

    /// <summary>Echoes record ids from the query (minimal-API method group).</summary>
    /// <param name="ids">The ids.</param>
    [McpTool(Name = "pb_group_recIds")]
    public static string RecIds(PbRecId[] ids) => string.Join(",", ids.Select(i => i.Value));

    /// <summary>Echoes an id parsed through an explicit IParsable implementation (minimal-API method group).</summary>
    /// <param name="id">The id.</param>
    [McpTool(Name = "pb_group_explId")]
    public static string ExplId(PbExplId id) => $"id{id.Value}";

    /// <summary>Echoes [AsParameters] arguments with a parsed member (minimal-API method group).</summary>
    /// <param name="args">The arguments.</param>
    [McpTool(Name = "pb_group_args")]
    public static string Args([AsParameters] PbArgs args) => $"{args.Id.Value}|{args.Q}";

    /// <summary>Echoes a record id and a registered service (minimal-API method group, POST).</summary>
    /// <param name="id">The id.</param>
    /// <param name="clock">A service from DI.</param>
    /// <param name="request">The request.</param>
    [McpTool(Name = "pb_group_post_recId", AllowDestructive = true)]
    public static string PostRecId(PbRecId id, PbClock clock, HttpRequest request) =>
        $"id{id.Value}|{clock.Now()}|len={request.ContentLength?.ToString() ?? "none"}";

    /// <summary>Echoes a value and a registered service with no data (minimal-API method group, GET).</summary>
    /// <param name="x">A value.</param>
    /// <param name="clock">A service from DI.</param>
    /// <param name="request">The request.</param>
    [McpTool(Name = "pb_group_service")]
    public static string Service(int x, PbClock clock, HttpRequest request) =>
        $"x={x}|{clock.Now()}|len={request.ContentLength?.ToString() ?? "none"}";

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/pb/group/recId", RecId);
        app.MapGet("/pb/group/recIds", RecIds);
        app.MapGet("/pb/group/explId", ExplId);
        app.MapGet("/pb/group/args", Args);
        app.MapPost("/pb/group/post/recId", PostRecId);
        app.MapGet("/pb/group/service", Service);

        app.MapGet("/pb/lambda/selfBound", [McpTool(Name = "pb_lambda_selfBound")] [Description("Echoes a value and a self-bound (BindAsync) value.")] (int x, PbSelfBound t) => $"x={x}|v{t.V}");
        app.MapGet("/pb/lambda/selfBoundQuery", [McpTool(Name = "pb_lambda_selfBoundQuery")] [Description("Echoes a BindAsync type taken from the query with [FromQuery].")] ([FromQuery] PbSelfBound t) => $"v{t.V}");
        app.MapGet("/pb/lambda/{id}/route", [McpTool(Name = "pb_lambda_route")] [Description("Echoes a record id from the route (minimal-API lambda).")] (PbRecId id) => $"id{id.Value}");
        app.MapGet("/pb/lambda/inherited", [McpTool(Name = "pb_lambda_inherited")] [Description("Echoes an id whose TryParse is inherited (minimal-API lambda).")] (PbInheritedId id) => $"id{id.Value}");
    }
}
