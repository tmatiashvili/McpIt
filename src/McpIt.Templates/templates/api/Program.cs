using McpIt;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddMcpServer()
    .WithHttpTransport(options => options.Stateless = true)
    .WithToolsFromAssembly();
builder.Services.AddMcpEndpoints();

var app = builder.Build();
app.MapGet("/orders/{id}", Orders.GetOrder);
app.MapMcp("/mcp");

if (app.Environment.IsDevelopment())
    app.MapMcpPlayground();

app.Run();

/// <summary>Sample order endpoints.</summary>
public static class Orders
{
    /// <summary>Gets a sample order by its numeric identifier.</summary>
    /// <param name="id">The order number to look up.</param>
    [McpTool(Name = "getOrder")]
    public static string GetOrder(int id) => $"order-{id}";
}
