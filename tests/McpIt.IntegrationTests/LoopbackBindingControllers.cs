using McpIt;
using Microsoft.AspNetCore.Mvc;

namespace McpIt.IntegrationTests.Binding;

// Controllers turned into MCP tools by the McpIt generator running over this test project.
// Each action echoes what model binding gave it, so LoopbackBindingTests can check the loopback
// request the generated tool made. Used only by LoopbackBindingTests.

[ApiController]
[Route("binding/orders/{orderId:guid}/lines")]
public class BindingOrderLinesController : ControllerBase
{
    /// <summary>Echoes the order id from the controller-level route.</summary>
    /// <param name="orderId">The order id.</param>
    [HttpGet("context")]
    [McpTool(Name = "binding_orderLineContext")]
    public string Context(Guid orderId) => $"order:{orderId}";
}

[ApiController]
public class BindingItemsController : ControllerBase
{
    /// <summary>Echoes the item id from a constrained action route.</summary>
    /// <param name="id">The item id.</param>
    [HttpGet("binding/items/{id:long:min(1)}")]
    [McpTool(Name = "binding_getItem")]
    public string Get(long id) => $"item:{id}";

    /// <summary>Echoes a catch-all path.</summary>
    /// <param name="path">The file path.</param>
    [HttpGet("binding/files/{**path}")]
    [McpTool(Name = "binding_getFile")]
    public string File(string path) => $"file:{path}";

    /// <summary>Echoes optional query parameters (issue #16 repro).</summary>
    /// <param name="onlyHotels">Required flag.</param>
    /// <param name="salesMode">Required sales mode.</param>
    /// <param name="departureCityId">Optional city.</param>
    /// <param name="countryCode">Optional country code.</param>
    /// <param name="page">Optional page.</param>
    [HttpGet("binding/countries")]
    [McpTool(Name = "binding_countries")]
    public string Countries(bool onlyHotels, string salesMode, Guid? departureCityId, string countryCode = "", int page = 1)
        => $"onlyHotels={onlyHotels};salesMode={salesMode};city={departureCityId?.ToString() ?? "-"};country=[{countryCode}];page={page};raw={Request.QueryString}";
}
