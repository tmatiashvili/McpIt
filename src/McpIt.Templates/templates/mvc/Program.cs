using McpIt;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddMcpServer()
    .WithHttpTransport(options => options.Stateless = true)
    .WithToolsFromAssembly();
builder.Services.AddMcpEndpoints();

var app = builder.Build();

app.MapControllers();
app.MapMcp("/mcp");
if (app.Environment.IsDevelopment())
    app.MapMcpPlayground();

app.Run();
