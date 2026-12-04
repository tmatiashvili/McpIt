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

[ApiController]
public class BindingOrdersController : ControllerBase
{
    /// <summary>Echoes top-level collection, bool and date query parameters (issue #25 repro).</summary>
    /// <param name="ids">Order ids.</param>
    /// <param name="tags">Tags.</param>
    /// <param name="open">Only open orders.</param>
    /// <param name="since">Changed since.</param>
    [HttpGet("binding/orders")]
    [McpTool(Name = "binding_ordersByIds")]
    public string ByIds([FromQuery] int[] ids, [FromQuery(Name = "tag")] List<string>? tags = null,
        bool? open = null, DateTimeOffset? since = null) =>
        $"ids={string.Join(",", ids)};tags={string.Join("|", tags ?? [])};open={open?.ToString() ?? "-"};" +
        $"since={since?.ToString("O") ?? "-"};raw={Request.QueryString}";
}

public class DateOptionsRequest
{
    public bool IsFrom { get; set; }
    public string? CountryCode { get; set; }
    public int Year { get; set; }
    public int Month { get; set; }
    public int[]? Days { get; set; }
    [FromQuery(Name = "cabin_class")] public string? Cabin { get; set; }
}

[ApiController]
public class BindingFlightsController : ControllerBase
{
    /// <summary>Echoes a complex [FromQuery] object (issue #15 repro).</summary>
    /// <param name="request">The date options.</param>
    [HttpGet("binding/flights/date-options")]
    [McpTool(Name = "binding_dateOptions")]
    public string DateOptions([FromQuery] DateOptionsRequest request) =>
        $"isFrom={request.IsFrom};country={request.CountryCode ?? "-"};year={request.Year};month={request.Month};" +
        $"days={string.Join(",", request.Days ?? [])};cabin={request.Cabin ?? "-"};body={Request.ContentLength ?? 0}";
}

/// <summary>[AsParameters] arguments for <see cref="BindingHandlers.Stock"/>.</summary>
public record struct StockRequest(int ShopId, string? Q, [FromQuery(Name = "p")] int Page);

public static class BindingHandlers
{
    /// <summary>Echoes an [AsParameters] argument (issue #15).</summary>
    /// <param name="request">The stock query.</param>
    [McpTool(Name = "binding_stock")]
    public static string Stock([Microsoft.AspNetCore.Http.AsParameters] StockRequest request) =>
        $"shop={request.ShopId};q={request.Q ?? "-"};page={request.Page}";
}

/// <summary>The [FromForm] model of the #23 issue example.</summary>
public class UploadRequest
{
    /// <summary>The order the document belongs to.</summary>
    public Guid OrderId { get; set; }

    /// <summary>Document title.</summary>
    public string? Title { get; set; }

    /// <summary>The document.</summary>
    public Microsoft.AspNetCore.Http.IFormFile? File { get; set; }
}

// File uploads (#23): each action echoes the bytes, file name, content type and form fields it got.
[ApiController]
public class BindingUploadsController : ControllerBase
{
    private static async Task<string> Describe(Microsoft.AspNetCore.Http.IFormFile? file)
    {
        if (file is null) return "none";
        using var stream = new MemoryStream();
        await file.CopyToAsync(stream);
        return $"{file.Name}:{file.FileName}:{file.ContentType}:{System.Text.Encoding.UTF8.GetString(stream.ToArray())}";
    }

    /// <summary>Stores one file in a folder.</summary>
    /// <param name="folder">Target folder.</param>
    /// <param name="file">The file.</param>
    /// <param name="note">A form field next to the file.</param>
    [HttpPost("binding/uploads/{folder}")]
    [McpTool(Name = "binding_uploadFile", AllowDestructive = true)]
    public async Task<string> UploadFile(string folder, Microsoft.AspNetCore.Http.IFormFile file, [FromForm] string? note) =>
        $"folder={folder};note={note ?? "-"};form={Request.HasFormContentType};file={await Describe(file)}";

    /// <summary>Stores several files.</summary>
    /// <param name="files">The files.</param>
    [HttpPost("binding/uploads/batch")]
    [McpTool(Name = "binding_uploadFiles", AllowDestructive = true)]
    public async Task<string> UploadFiles(Microsoft.AspNetCore.Http.IFormFileCollection files)
    {
        var parts = new List<string>();
        foreach (var f in files) parts.Add(await Describe(f));
        return string.Join("|", parts);
    }

    /// <summary>Attaches a document to an order (the #23 issue example).</summary>
    /// <param name="request">The document and its order.</param>
    [HttpPost("binding/orders/documents")]
    [McpTool(Name = "binding_attachDocument", AllowDestructive = true)]
    public async Task<string> Upload([FromForm] UploadRequest request) =>
        $"order={request.OrderId};title={request.Title ?? "-"};file={await Describe(request.File)}";
}

/// <summary>(#30) A nested object holding a file.</summary>
public class ClaimAttachment
{
    /// <summary>What the file shows.</summary>
    public string? Caption { get; set; }

    /// <summary>The photo.</summary>
    public Microsoft.AspNetCore.Http.IFormFile? File { get; set; }
}

/// <summary>(#30) A [FromForm] model with a file in a nested object.</summary>
public class ClaimRequest
{
    /// <summary>Claim title.</summary>
    public string? Title { get; set; }

    /// <summary>The attachment.</summary>
    public ClaimAttachment? Attachment { get; set; }
}

/// <summary>(#30) One item of a batch, with an optional file.</summary>
public class BatchItem
{
    /// <summary>Item name.</summary>
    public string? Name { get; set; }

    /// <summary>Item file.</summary>
    public Microsoft.AspNetCore.Http.IFormFile? File { get; set; }
}

/// <summary>(#30) One order line, without files.</summary>
public class BatchLine
{
    /// <summary>Stock keeping unit.</summary>
    public string? Sku { get; set; }

    /// <summary>Quantity.</summary>
    public int Qty { get; set; }
}

/// <summary>(#30) A [FromForm] model with collections of objects.</summary>
public class BatchRequest
{
    /// <summary>Batch number.</summary>
    public int Batch { get; set; }

    /// <summary>Items, each with an optional file.</summary>
    public List<BatchItem>? Items { get; set; }

    /// <summary>Order lines.</summary>
    public BatchLine[]? Lines { get; set; }
}

// (#30) Files in nested objects and collections of objects, as MVC model binding reads them.
[ApiController]
public class BindingNestedUploadsController : ControllerBase
{
    private static async Task<string> Describe(Microsoft.AspNetCore.Http.IFormFile? file)
    {
        if (file is null) return "none";
        using var stream = new MemoryStream();
        await file.CopyToAsync(stream);
        return $"{file.Name}:{file.FileName}:{System.Text.Encoding.UTF8.GetString(stream.ToArray())}";
    }

    /// <summary>Files a claim with a photo in a nested attachment.</summary>
    /// <param name="request">The claim.</param>
    [HttpPost("binding/claims")]
    [McpTool(Name = "binding_fileClaim", AllowDestructive = true)]
    public async Task<string> FileClaim([FromForm] ClaimRequest request) =>
        $"title={request.Title ?? "-"};caption={request.Attachment?.Caption ?? "-"};file={await Describe(request.Attachment?.File)}";

    /// <summary>Uploads a batch of items and order lines.</summary>
    /// <param name="request">The batch.</param>
    [HttpPost("binding/batches")]
    [McpTool(Name = "binding_uploadBatch", AllowDestructive = true)]
    public async Task<string> UploadBatch([FromForm] BatchRequest request)
    {
        var items = new List<string>();
        foreach (var item in request.Items ?? []) items.Add($"{item.Name}={await Describe(item.File)}");
        var lines = (request.Lines ?? []).Select(l => $"{l.Sku}x{l.Qty}");
        return $"batch={request.Batch};items=[{string.Join("|", items)}];lines=[{string.Join("|", lines)}]";
    }
}
