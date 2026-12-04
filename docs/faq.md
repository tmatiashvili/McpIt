# McpIt FAQ

Answers to the questions developers ask when they want AI agents to call an existing ASP.NET Core API over the Model Context Protocol (MCP). Every answer reflects McpIt 1.9.0 (current NuGet release) unless marked otherwise.

- Package: [`McpIt` on NuGet](https://www.nuget.org/packages/McpIt)
- Source: [github.com/norequest/McpIt](https://github.com/norequest/McpIt)
- Comparison with alternatives: [comparison.md](comparison.md)

---

## Getting started

### How do I expose my existing ASP.NET Core Web API as MCP tools?

1. Install the package:

   ```bash
   dotnet add package McpIt
   ```

2. Register the MCP server and the McpIt invoker in `Program.cs`, and map the MCP endpoint:

   ```csharp
   using McpIt;

   var builder = WebApplication.CreateBuilder(args);
   builder.Services.AddControllers();

   builder.Services.AddMcpServer()
       .WithHttpTransport(o => o.Stateless = true)
       .WithToolsFromAssembly();

   builder.Services.AddMcpEndpoints();

   var app = builder.Build();
   app.MapControllers();
   app.MapMcp("/mcp");
   app.Run();
   ```

3. Mark each endpoint you want agents to use:

   ```csharp
   /// <summary>Gets an order by its id.</summary>
   /// <param name="id">The numeric order id.</param>
   [HttpGet("{id}")]
   [McpTool(Name = "getOrder")]
   public ActionResult<Order> GetOrder(int id) { ... }
   ```

Build and run. The tools are listed by `tools/list` at `/mcp`.

### How do I turn a controller action into an MCP tool?

Put `[McpTool]` on the action. The tool name defaults to the camelCase method name, without a trailing `Async` when the method returns `Task`/`ValueTask` (kept if dropping it would collide with another tool's name); set `Name` to choose it. The XML `<summary>` becomes the tool description and each `<param>` becomes a parameter description. Placing `[McpTool]` on the controller class only sets defaults (for example `NamePrefix`) and does not expose anything on its own.

### How do I turn a minimal-API endpoint into an MCP tool?

Three shapes are supported:

```csharp
// 1. Named method-group handler
public static class ThingHandlers
{
    /// <summary>Gets a thing by its id.</summary>
    [McpTool(Name = "getThing")]
    public static string GetThing(int id) => $"thing-{id}";
}

// 2. MapGroup prefix chain (nested groups work too): route becomes /api/things/{id}
var g = app.MapGroup("/api");
g.MapGet("/things/{id}", ThingHandlers.GetThing);

// 3. Inline lambda: name auto-derived as "get_ping_name" unless you set Name
app.MapGet("/ping/{name}",
    [McpTool]
    [Description("Returns a greeting for the given name.")]
    (string name) => $"pong: {name}");
```

Lambdas have no XML doc comments, so use `[Description]` for their description.

### How do I connect Claude Code, VS Code or Cursor to the tools?

Run your app and point the client at the `/mcp` URL (replace the port with your app's).

```bash
claude mcp add --transport http my-api http://localhost:5000/mcp
```

```jsonc
// VS Code: .vscode/mcp.json
{ "servers": { "my-api": { "type": "http", "url": "http://localhost:5000/mcp" } } }
```

Cursor and other clients accept a Streamable HTTP server URL in their MCP configuration in the same way.

---

## What McpIt is and is not

### Is McpIt an MCP server?

No. It is a library. Your ASP.NET Core app becomes the MCP server through Microsoft's official [`ModelContextProtocol.AspNetCore`](https://www.nuget.org/packages/ModelContextProtocol.AspNetCore) SDK. McpIt generates the tool classes that server exposes.

### Do I still need the official MCP C# SDK?

It is already there: `McpIt` depends on `ModelContextProtocol.AspNetCore` (1.4.0 at the time of McpIt 1.4.0) and brings it in transitively. Anything the SDK offers (hand-written `[McpServerTool]` classes, prompts, resources) can live in the same app next to the generated tools.

### What exactly does the source generator produce?

For each `[McpTool]` endpoint, a static class marked `[McpServerToolType]` with a method marked `[McpServerTool(Name, Title, ReadOnly, Destructive, Idempotent, OpenWorld)]` (the hints come from the HTTP verb or the `[McpTool]` overrides; `OpenWorld` is `false` unless set). Its parameters mirror the endpoint's route, query and body parameters, with `[Description]` and DataAnnotations copied over. A parameter ASP.NET Core treats as optional (a default value, a nullable type, or a reference type in a `#nullable disable` context) keeps its default, or gets `= null`, so it is not in the schema's `required` list and the agent can leave it out. It also emits `McpIt.Generated.McpItManifest` (tool names, a JSON manifest and an aggregate SHA-256 hash) and, from 1.5.0, `McpIt.Generated.McpItToolCatalog` (an `internal` build-time list of tool descriptors).

### Does McpIt need an OpenAPI or Swagger document?

No. It reads your C# source at compile time. It does not read, generate or depend on OpenAPI.

### Does McpIt use runtime reflection?

Tool discovery is done at compile time by the generator, not by scanning controllers at runtime. At run time, request bodies are serialized reflectively unless you supply a `JsonSerializerContext`, and the SDK's `WithToolsFromAssembly()` registration uses reflection. See [Does McpIt support Native AOT?](#does-mcpit-support-native-aot).

### How does a tool call reach my endpoint?

The generated tool calls `IMcpEndpointInvoker`, which sends a loopback HTTP request to your own app through a typed `HttpClient`. Your endpoint handles it like any other request, so routing, model binding, filters, validation, middleware and authorization all run. By default the base address is detected from the incoming MCP request; set `BaseAddress` to pin it (required when forwarding credentials).

### Where does the tool put each argument: route, query string or body?

Where your endpoint binds it. Binding attributes (`[FromRoute]`, `[FromQuery]`, `[FromBody]`, `[FromForm]`, `[AsParameters]`) decide on their own, and simple values without one are query values. For a collection or object without an attribute, McpIt (from the release after 1.8.0, [#32](https://github.com/tmatiashvili/McpIt/issues/32)) follows the endpoint kind: on an `[ApiController]` controller (class, base class or assembly) `int[]`, `List<int>`, `IEnumerable<int>` and objects are the JSON body on every verb; on a controller without `[ApiController]` collections are repeated query keys (`ids=1&ids=2`) and an object's properties are query pairs; on a minimal API arrays are query values on GET/DELETE and the JSON body on POST/PUT/PATCH, while `List<T>` and objects are the body. Types bound from one string (a static `TryParse`, a `[TypeConverter]` on controllers, `StringValues`) are query values everywhere. Since [#33](https://github.com/tmatiashvili/McpIt/issues/33) a type the endpoint parses itself (static `TryParse` declared or inherited, `IParsable<T>` including explicit implementations, `[TypeConverter]` on controllers) is a `string` argument (`string[]` for collections, also inside `[FromQuery]`/`[AsParameters]` objects) that is sent verbatim: an agent passes `"5"` for a strongly-typed `OrderId`, and its `ToString()` no longer matters. Parameters the endpoint gets from DI or the HTTP context (`[FromServices]`, `IOptions<T>`, `ILogger<T>`, other non-collection interfaces, `HttpContext`, `ClaimsPrincipal`, `CancellationToken`, and `IEnumerable<T>` on minimal APIs) are not tool arguments and nothing is sent for them. A GET or DELETE tool that ends up with a JSON body raises the Info diagnostic `MCPGEN008`: add `[FromQuery]` to move the value to the query string, or `[FromBody]` to keep it in the body.

---

## Security

### Are all my endpoints exposed to agents?

No. Only endpoints marked `[McpTool]` become tools.

### How do I avoid exposing a destructive endpoint by accident?

POST, PUT, PATCH and DELETE endpoints are marked destructive in the MCP tool annotations, and the build emits warning `MCPGEN002` until you acknowledge the endpoint with `[McpTool(AllowDestructive = true)]`. GET is marked read-only and idempotent.

### My POST search is labelled destructive. How do I mark it read-only?

Set `[McpTool(ReadOnly = true)]` (1.9.0+, [#36](https://github.com/tmatiashvili/McpIt/issues/36)). The tool becomes `readOnlyHint: true`, `destructiveHint: false` and `idempotentHint: true` (unless you set `Idempotent`), and `MCPGEN002` is not reported. Use it for POST endpoints that only read: searches, price calculations, previews, lookups by a list of ids. For a write that only adds (creating a draft), set `Destructive = false` instead. `Idempotent` and `OpenWorld` set those hints too. On a controller class these properties are defaults for its actions. `ReadOnly = true` together with `AllowDestructive = true` or `Destructive = true` on the same attribute is build error `MCPGEN009`. The hints are not part of the manifest hash.

### My API requires a Bearer token or an API key. How do agents authenticate?

Forward the credentials the MCP client sent to `/mcp`:

```csharp
builder.Services.AddMcpEndpoints(o =>
{
    o.BaseAddress = new Uri("https://localhost:5001/");   // required when forwarding
    o.ForwardAuthorization = true;                         // copy Authorization
    o.ForwardedHeaders.Add("X-Api-Key");                   // and any other named headers
});
```

Forwarding without a pinned `BaseAddress` throws at startup, because an auto-detected host comes from the client-controlled `Host` header. A 401 or 403 reaches the agent as a tool error with the status and body.

### What does the agent see when an endpoint fails or returns a file?

A non-2xx answer becomes a tool error (`isError: true`) with text such as `HTTP 404 Not Found: {...}`. Set `AddMcpEndpoints(o => o.ErrorDetail = McpErrorDetail.Status)` to leave error bodies out, or `McpErrorDetail.None` to hide the status too. An image comes back as MCP image content, audio as audio content, and other binary types (PDF, Excel, `application/octet-stream`) as an embedded resource with a base64 blob, up to `MaxBinaryBytes` (1 MiB by default); larger files are described in one line instead. A loopback call that exceeds `Timeout` (100 s by default) returns an error saying the endpoint may still complete it. Give one slow tool its own limit with `[McpTool(TimeoutSeconds = 300)]` (1.8.0+); `Timeout` stays the upper bound, so raise it too (or set `Timeout.InfiniteTimeSpan`).

### Can an agent call an endpoint that takes a file upload?

Yes. An `IFormFile`, `IFormFileCollection`/`IFormFile[]`/`List<IFormFile>` or `[FromForm]` model argument becomes a file argument `{ "fileName", "contentType", "contentBase64" }` (or an array of them, or an object generated from the model), and the tool posts `multipart/form-data` with the part names model binding reads. `McpEndpointsOptions.MaxUploadBytes` (10 MiB by default) caps the files of one call; invalid base64 is a tool error. Minimal-API form handlers need `.DisableAntiforgery()`, since the loopback call carries no antiforgery token.

Since 1.8.0 a `[FromForm]` model may hold files in nested objects (sent as `Attachment.File`) and collections of objects (sent as `Items[0].Name`, `Items[0].File`), as MVC model binding reads them. A file may also be named by `resourceUri` instead of `contentBase64`, but only when the app sets `McpEndpointsOptions.FileResolver`: McpIt never fetches a URI itself, and the resolver is responsible for allowing only its own resources (fetching arbitrary URLs would be SSRF). Without a resolver a `resourceUri` is a tool error. There is no built-in resolver for the MCP server's own resources; resolve them in your `FileResolver` from the store the resource handler reads.

### My per-IP rate limits and IP rules see every agent as 127.0.0.1

Tools call your endpoints over loopback, so the endpoint sees the app itself as the client. Set `o.ForwardClientAddress = true` (1.6.1+): McpIt appends the MCP caller's address to `X-Forwarded-For`, and `app.UseForwardedHeaders()` (with `ForwardedHeaders = ForwardedHeaders.XForwardedFor`; loopback is a known proxy by default) restores it as `RemoteIpAddress`. See the README's [Client IP section](../README.md#client-ip-rate-limits-and-ip-rules).

### Can I require an OAuth scope per tool?

Yes: `[McpTool(RequiredScope = "orders:write")]`. Before calling the endpoint, the generated tool reads every claim whose type is literally `scope` or `scp`, splits each value on spaces, and looks for an exact match. When the scope is missing it returns `{"error":"forbidden","tool":"...","requiredScope":"..."}`.

With JwtBearer, the default inbound claim mapping renames `scp` to a long URI claim type the gate does not read, so set `options.MapInboundClaims = false`.

### How do I detect that the tool surface changed between deploys?

Serve the generated manifest with `app.MapMcpManifest(McpIt.Generated.McpItManifest.Json)` (default `GET /mcp/manifest`) and compare `aggregateHash` against a value stored in CI. The hash covers each tool's name, description, verb, route and parameter names and types. It does not cover parameter descriptions, `Title`, annotations, `RequiredScope`, validation constraints or output shaping, so treat it as a drift check rather than full tool-poisoning protection. Inline-lambda tools are left out of the manifest, named minimal-API handlers contribute an empty verb and route, and API-versioned routes are stored as the raw template.

---

## Token cost and output size

### How do I stop large API responses from flooding the model's context?

```csharp
[McpToolOutput(Fields = new[] { "id", "customer.name", "lines[].sku" }, MaxItems = 20, MaxLength = 2000)]
```

`Fields` projects the JSON response (top-level names, dot paths, `[]` array markers), `MaxItems` keeps the first N elements when the response root is a JSON array (nested arrays are not capped), `MaxLength` truncates the result. Malformed JSON passes through untouched. Shaping turns the tool's `outputSchema` and `structuredContent` off, because the shaped answer no longer matches the result type.

### Do tools declare an output schema and return structured content?

Yes, when McpIt can tell the endpoint's success type (1.7.0+): `Task<Order>`, `ActionResult<Order>`, `Ok<Order>` / `Results<Ok<Order>, NotFound>`, or `[ProducesResponseType(typeof(Order), 200)]` on an `IActionResult` / `IResult`. The tool lists `Order` as its `outputSchema`, and a 2xx JSON answer comes back as `structuredContent` plus the same JSON as text. A collection is wrapped as `{"result": [...]}`, since structured content must be an object. Strings, primitives, files, dictionaries and untyped `IActionResult` actions get no schema. Opt out with `[McpTool(StructuredOutput = false)]`. The manifest hash does not cover the output schema. See the README's [Output schema and structured content](../README.md#output-schema-and-structured-content).

### How do I measure how many tokens my tool definitions cost?

```bash
dotnet tool install -g McpIt.TokenReport.Tool
mcp-token-report http://localhost:5000/mcp --budget 2000
```

It reads any MCP server (or a saved `tools/list` JSON), prints per-tool and total estimated tokens, and exits non-zero over budget. Counts come from an offline heuristic, so they are estimates for comparison, not billing figures.

---

## Platform and compatibility

### Which .NET versions are supported?

.NET 8, 9 and 10. The generator loads on the .NET 8, 9 and 10 SDK compilers.

### Does McpIt support Native AOT?

Not fully yet. The `McpIt` runtime library is marked `IsAotCompatible` and builds with trim and AOT analyzer warnings treated as errors. But every generated tool (GET included) calls `IMcpEndpointInvoker.InvokeToolAsync(..., object?, Type?, ...)`, which is annotated `[RequiresUnreferencedCode]`/`[RequiresDynamicCode]`, so your app gets IL2026/IL3050 warnings under trim or AOT analysis. `AddControllers()` (MVC) is not AOT-compatible either.

What helps today: supply a source-generated `JsonSerializerContext` through `AddMcpEndpoints(o => o.SerializerOptions = ...)` so request bodies are serialized without reflection at runtime. Start the options from `JsonSerializerDefaults.Web` to keep the camelCase names the tool schema shows. Options without a `TypeInfoResolver` also work, through reflection; with reflection disabled, `AddMcpEndpoints` throws at startup until you set one. The repository also has a manual AOT publish script (`benchmarks/aot-publish-smoke.sh`); it is not run by CI.

### Does it work with API versioning?

Yes, URL-segment versioning with `Asp.Versioning` or the legacy `Microsoft.AspNetCore.Mvc.Versioning`. A `{version:apiVersion}` route token is resolved at build time from `[MapToApiVersion]` / `[ApiVersion]`, and versioned tools get a suffix such as `info_v1` and `info_v2`. Warning `MCPGEN003` flags a token that cannot be resolved.

### Which MCP transport does it use?

Whatever you configure on the official SDK. The documented and tested setup is Streamable HTTP via `WithHttpTransport(...)` and `app.MapMcp("/mcp")` inside your web app.

### Can I trace tool calls?

Yes. McpIt emits OpenTelemetry spans named `mcpit.endpoint.invoke` from the `ActivitySource` `"McpIt"`. Subscribe with `.AddSource("McpIt")`.

---

## Discovery features (1.5.0)


### How do I help an agent pick the right tool when I expose many endpoints?

McpIt 1.5.0 adds `Category`, `Keywords` and `Priority` to `[McpTool]`, a generated catalog `McpIt.Generated.McpItToolCatalog.Tools`, an offline BM25 `search_tools` meta-tool, and discovery documents (`/llms.txt`, an MCP Server Card at `/mcp/server-card` and `/.well-known/ai-catalog.json`):

```csharp
builder.Services.AddMcpServer()
    .WithHttpTransport(o => o.Stateless = true)
    .WithToolsFromAssembly()
    .WithToolSearch(McpItToolCatalog.Tools);

app.MapMcpDiscovery(McpItToolCatalog.Tools, o => o.ServerName = "com.example/orders");   // ServerName is required
```

`McpItToolCatalog` is `internal`, one per assembly with tools, so this works when the `[McpTool]` endpoints are in the same project as `Program.cs`; for tools in a class library, expose `McpItToolCatalog.Tools` from that library through a public static property and pass that in. Info diagnostics `MCPGEN004` (description has fewer than four words or only repeats the tool's name or title) and `MCPGEN005` (parameter without description) flag weak descriptions. See the README section "Help agents find the right tool (1.5.0)".

### `search_tools` is registered, but `tools/list` still returns every tool. How do I make it smaller?

That is the default (`ToolSearchMode.ListAll`): `search_tools` is added next to your tools. For a large API, switch to search-only mode (1.7.0+):

```csharp
.WithToolSearch(McpItToolCatalog.Tools, o =>
{
    o.Mode = ToolSearchMode.SearchOnly;
    o.AlwaysListed.Add("getProfile");   // optional: catalog tools to keep listed
    o.EnableCallTool = true;            // optional: call_tool(name, arguments)
});
```

`tools/list` then returns `search_tools`, `call_tool` when enabled, the pinned tools and any tool outside the catalog. Search results include each tool's `inputSchema`, and `tools/call` accepts every tool by name, listed or not. Enable `call_tool` for clients that refuse to call a tool they did not see in `tools/list`; it dispatches through the server's own `tools/call` pipeline, so request filters, scope gates and tracing still apply.

### How do I keep a tool listed in search-only mode without naming it in `Program.cs`?

Mark the endpoint with `[McpTool(AlwaysListed = true)]` (1.8.0+). `WithToolSearch` pins it in addition to the names in `o.AlwaysListed`, and the pin follows a rename. On a controller class it pins every tool of that class unless an action sets `AlwaysListed = false`. It has no effect in the default list-all mode and does not change the manifest hash.

### Can a tool found with `search_tools` show up in `tools/list`?

Yes, with `o.Mode = ToolSearchMode.Dynamic` (1.8.0+). After each search the found tools join that session's `tools/list` and the server sends `notifications/tools/list_changed`, so the client refreshes its list and sees each tool with its own schema and annotations. Each session keeps at most `o.MaxDiscoveredTools` found tools (default 20, least recently found leaves first), and other sessions are not affected. It needs stateful sessions: with `WithHttpTransport(o => o.Stateless = true)` the server fails at startup with a message saying so; use `SearchOnly` there. The per-session set is kept in memory for live sessions only (registered when the session starts, dropped when it ends), for at most 10,000 sessions at once; beyond that a new session gets the search-only list.


---

## Licensing

### Is McpIt free for commercial use?

Yes. It is MIT licensed.
