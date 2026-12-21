<div align="center">

<img src="assets/icon.png" width="120" alt="McpIt" />

# McpIt

**Expose your existing ASP.NET Core Web API to AI agents as MCP tools. Add one `[McpTool]` attribute to a controller action or minimal-API handler; a source generator writes the MCP tool for you at build time.**

[![NuGet](https://img.shields.io/nuget/v/McpIt.svg)](https://www.nuget.org/packages/McpIt)
[![Downloads](https://img.shields.io/nuget/dt/McpIt.svg)](https://www.nuget.org/packages/McpIt)
[![CI](https://github.com/tmatiashvili/McpIt/actions/workflows/ci.yml/badge.svg)](https://github.com/tmatiashvili/McpIt/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

</div>

---

McpIt is a .NET library (a Roslyn source generator plus a small runtime) that turns the ASP.NET Core endpoints you already have into [Model Context Protocol](https://modelcontextprotocol.io) (MCP) tools that Claude, ChatGPT, GitHub Copilot, Cursor and other MCP clients can call.

- **Input:** controller actions and minimal-API handlers marked `[McpTool]`.
- **Output:** at compile time, one static class marked `[McpServerToolType]` per endpoint, containing a `[McpServerTool]` method, built on Microsoft's official [`ModelContextProtocol.AspNetCore`](https://www.nuget.org/packages/ModelContextProtocol.AspNetCore) C# SDK, served at `/mcp` from the same app.
- **No hand-written tool classes, no OpenAPI document, no separate server process.** Tool names, input schemas, descriptions and safety hints come from the code you already wrote: HTTP verb, route, parameters, DataAnnotations and XML doc comments.
- **Targets .NET 8, 9 and 10.** MIT licensed.

---

## Install

```bash
dotnet add package McpIt
```

`McpIt` brings in the official MCP SDK transitively, so you do not need to add `ModelContextProtocol.AspNetCore` yourself. The `[McpTool]`, `[McpToolOutput]` and `[McpToolBody]` attributes ship in the small `McpIt.Abstractions` package, which also comes in transitively.

## Start a new project

Install the project templates once, then create a Minimal API.

```bash
dotnet new install McpIt.Templates
dotnet new mcpit-api -n OrdersApi
dotnet run --project OrdersApi
```

Open [the local playground](http://localhost:5000/mcp/playground), connect and run `getOrder` with `{"id":7}`. Compare the result with [the HTTP endpoint](http://localhost:5000/orders/7).

For a controller-based API, use `dotnet new mcpit-mvc -n OrdersApi` instead. Run the same command to start the app and try `{"id":42}` in the playground. The controller serves [the sample order](http://localhost:5000/api/orders/42).

Both templates default to .NET 10. Pass `--framework net8.0` or `-F net9.0` to target an earlier version. Each app serves MCP at `/mcp` and enables the playground only in Development. The samples allow anonymous access.

To try the templates from a source checkout before publication, run `dotnet new install ./src/McpIt.Templates/templates` at the repository root, then create your app outside the repository.

## 30-second example

To use XML summaries as tool descriptions, enable XML documentation in your project file.

```xml
<PropertyGroup>
  <GenerateDocumentationFile>true</GenerateDocumentationFile>
</PropertyGroup>
```

You can also use `[Description]` on individual actions. For a runnable example, see the [SampleApi walkthrough](samples/SampleApi/README.md).

`Program.cs`:

```csharp
using McpIt;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();

builder.Services.AddMcpServer()
    .WithHttpTransport(o => o.Stateless = true)
    .WithToolsFromAssembly();   // discovers the tools McpIt generated

builder.Services.AddMcpEndpoints();   // invoker the generated tools use to call your endpoints

var app = builder.Build();
app.MapControllers();
app.MapMcp("/mcp");   // MCP server at /mcp; your API stays where it is
app.Run();
```

A controller action, opted in with one attribute:

```csharp
using McpIt;
using Microsoft.AspNetCore.Mvc;

[ApiController]
[Route("orders")]
public class OrdersController : ControllerBase
{
    /// <summary>Gets an order by its id.</summary>
    [HttpGet("{id}")]
    [McpTool(Name = "getOrder")]
    public string GetOrder(int id) => $"order-{id}";
}
```

Your REST API runs unchanged, and an MCP server is now served at `/mcp`. Point any MCP client at it, for example:

```bash
# Claude Code
claude mcp add --transport http my-api http://localhost:5000/mcp
```

```jsonc
// VS Code (.vscode/mcp.json)
{ "servers": { "my-api": { "type": "http", "url": "http://localhost:5000/mcp" } } }
```

---

## How it works

At compile time McpIt generates an MCP tool class for `getOrder`. It reads the action's HTTP verb, route template, parameters, and description, and builds the tool's input schema and safety hints from them. The `id` route parameter becomes a typed tool argument, and the `<summary>` becomes the tool description. Nothing else changes in your project.

To an MCP client, a `tools/list` call now returns the tool:

```json
{
  "tools": [
    {
      "name": "getOrder",
      "title": "Get Order",
      "description": "Gets an order by its id.",
      "inputSchema": {
        "type": "object",
        "properties": { "id": { "type": "integer" } },
        "required": ["id"]
      },
      "annotations": {
        "title": "Get Order",
        "readOnlyHint": true,
        "destructiveHint": false,
        "idempotentHint": true,
        "openWorldHint": false
      }
    }
  ]
}
```

When the agent calls `getOrder`, the generated tool sends a loopback HTTP request to your own app (through a typed `HttpClient` registered by `AddMcpEndpoints`). Your real `GetOrder` action handles it, so routing, model binding, filters, validation, middleware and business logic all run exactly as they do for any other HTTP caller. The response is returned to the agent: text and JSON as text (optionally shaped first with `[McpToolOutput]`), images, audio and files as MCP image, audio and resource content, and a non-2xx answer as a tool error with its status and body (see [Errors, binary answers and timeouts](#errors-binary-answers-and-timeouts)).

Tool discovery is done by the source generator, not by scanning your controllers with reflection at runtime. For what this means for trimming and Native AOT, see [Native AOT](#native-aot).

---

## When to use McpIt vs. the official MCP C# SDK alone

McpIt does not replace the official SDK. It sits on top of it: the SDK serves the MCP protocol and transport, McpIt writes the tool classes.

| Your situation | Use |
|---|---|
| You already have an ASP.NET Core Web API (controllers or minimal APIs) and want agents to call some of its endpoints | **McpIt**: mark the endpoints with `[McpTool]` |
| You want the tool surface to stay in sync with the API as it changes, with build warnings for missing descriptions and unacknowledged destructive endpoints | **McpIt** |
| You are building a new MCP server whose tools are not HTTP endpoints (file system, local processes, a desktop app, a stdio server) | **Official SDK alone**: write `[McpServerToolType]` / `[McpServerTool]` classes |
| You need prompts, resources, sampling or other MCP features beyond tools | **Official SDK** (you can use it alongside McpIt in the same app) |
| Your API is not .NET, or you cannot change its code, and you only have an OpenAPI document | An OpenAPI-to-MCP gateway or proxy, not McpIt |

Without McpIt you write and maintain a parallel `[McpServerTool]` class for every endpoint you want an agent to reach, keeping its parameters, schema, and description in sync with the controller by hand. McpIt removes that layer: the endpoints you already have become the tools.

How McpIt compares with other ways to expose a .NET API over MCP: [docs/comparison.md](https://github.com/tmatiashvili/McpIt/blob/main/docs/comparison.md). Common questions: [FAQ](#faq) and [docs/faq.md](https://github.com/tmatiashvili/McpIt/blob/main/docs/faq.md).

---

## Why McpIt

1. **Build-time generation.** It is a Roslyn source generator, so the tool code exists at compile time, shows up in your IDE, and is checked by the compiler. No runtime scanning of controllers and no OpenAPI document to keep current.
2. **Controllers and minimal APIs.** Both endpoint styles can be exposed with `[McpTool]`, including `MapGroup` prefix chains and inline lambdas.
3. **Your real pipeline runs.** Tool calls go through your actual endpoint, so filters, validation, auth and middleware apply. Credentials can be forwarded, and per-tool OAuth scope gates are built in.
4. **Token-efficient and safe by default.** `[McpToolOutput]` trims responses before they reach the model, HTTP verbs map to MCP safety hints, destructive endpoints need explicit acknowledgement, and a tool-manifest hash lets CI detect tool drift.
5. **Tested.** The test suite covers generation, invocation, output shaping, and the token report.

---

## Features

- **Controllers and minimal APIs.** Mark a controller action or a minimal-API handler method with `[McpTool]` to opt it in. For minimal APIs, put `[McpTool]` on a named handler method or directly on an inline lambda and register it with `MapGet`/`MapPost`/etc.; `MapGroup` prefix chaining is supported. Exposure is opt-in: only annotated endpoints become tools. See [Minimal-API support](#minimal-api-support).
- **Tool names.** `[McpTool]` derives a camelCase name from the method, or set `Name` explicitly. Like MVC's `SuppressAsyncSuffixInActionNames`, a trailing `Async` is dropped from the derived name and title when the method returns `Task`/`ValueTask` (`GetCountriesAsync` becomes `getCountries`, "Get Countries"), unless that would collide with another tool's name. Placed on a controller class, `[McpTool]` sets defaults (such as `NamePrefix`) for that class's annotated actions without exposing anything on its own.
- **Output shaping with `[McpToolOutput]`.** Keep responses lean. `Fields` projects the response to the JSON properties you list: top-level names, dot paths (`"customer.name"` drills into a nested object), and array markers (`"lines[].sku"` projects each array element down to that sub-property). `MaxItems` keeps the first N elements when the response root is a JSON array. `MaxLength` truncates the final result. Shaping order: project, cap, truncate. Malformed JSON passes through untouched.

  ```csharp
  [HttpGet("{id}/lines")]
  [McpTool(Name = "getOrderLines", Title = "Order Lines")]
  [McpToolOutput(Fields = new[] { "id", "customer.name", "lines[].sku" }, MaxLength = 2000)]
  public ActionResult<OrderDetail> GetOrderLines(int id) { ... }
  ```

- **Output schema and structured content.** An action with a typed result (`Task<Order>`, `ActionResult<Order>`, `Ok<Order>`, or `[ProducesResponseType(typeof(Order), 200)]` on an `IActionResult`) lists `Order` as the tool's `outputSchema`, and its JSON answer comes back as `structuredContent` as well as text. Opt out with `[McpTool(StructuredOutput = false)]`. See [Output schema and structured content](#output-schema-and-structured-content).
- **Declared request body with `[McpToolBody]`.** An action that reads `Request.Body` itself (no `[FromBody]` parameter) declares its body type so the tool still gets a typed `body` argument and sends it as JSON. See [Actions that read the request body themselves](#actions-that-read-the-request-body-themselves).
- **File uploads.** Actions taking `IFormFile`, `IFormFileCollection` or a `[FromForm]` model get file arguments (`fileName`, `contentType`, `contentBase64` or, with an app-provided resolver, `resourceUri`), and the tool posts `multipart/form-data` the way model binding reads it. See [File uploads and form posts](#file-uploads-and-form-posts).
- **Per-tool auth scope gate.** `[McpTool(RequiredScope = "orders:write")]` makes the generated tool verify the caller's OAuth scope before the loopback call. A denied check returns a structured JSON error without invoking the endpoint. See [Per-tool auth scope gate](#per-tool-auth-scope-gate).
- **Tool-manifest integrity hash.** At compile time, `McpManifestGenerator` emits `McpIt.Generated.McpItManifest` with `AggregateHash`, `Json`, and `ToolNames`. `app.MapMcpManifest(McpIt.Generated.McpItManifest.Json)` serves it at `GET /mcp/manifest`. Snapshot the hash in CI to detect drift in tool names, descriptions, verbs, routes and parameter types. See [Tool-manifest integrity hash](#tool-manifest-integrity-hash).
- **Safety hints from HTTP verbs.** MCP tool annotations are derived from the verb: GET is read-only and idempotent; POST, PUT, PATCH, and DELETE are flagged destructive (PUT and DELETE also idempotent). Exposing a destructive operation raises a build warning until you acknowledge it with `[McpTool(AllowDestructive = true)]`. A POST that only reads (a search, a quote, a preview) takes `[McpTool(ReadOnly = true)]` instead. See [Safety hints](#safety-hints).
- **MCPGEN diagnostics.** Build-time warnings keep your tool surface honest: `MCPGEN001` when a tool has no description, `MCPGEN002` when a destructive operation is exposed without acknowledgement, `MCPGEN003` when a versioned route token is present but no API version can be resolved, `MCPGEN006` when `[McpToolBody]` is combined with a body parameter. Error `MCPGEN009` when one `[McpTool]` sets `ReadOnly = true` together with `AllowDestructive = true` or `Destructive = true`. Info-level hints: `MCPGEN004`/`MCPGEN005` for thin descriptions, `MCPGEN007` for a POST/PUT/PATCH tool that sends no body, `MCPGEN008` for a GET/DELETE tool that sends an inferred JSON body.
- **API versioning.** URL-segment versioning (`Asp.Versioning` and the legacy `Microsoft.AspNetCore.Mvc.Versioning`) works out of the box. No changes to your controllers are required; see the [API versioning](#api-versioning) section below.
- **Per-parameter descriptions.** XML `<param name="x">...</param>` doc comments on a `[McpTool]` action are emitted as `[Description]` on the generated tool's input parameters and surfaced in the MCP `inputSchema`, so agents see them alongside the type.
- **Validation-constraint schema.** DataAnnotations on action or handler parameters (`[Range]`, `[StringLength]`, `[MinLength]`, `[MaxLength]`, `[RegularExpression]`, `[Required]`) are copied onto the generated tool's input parameters. The MCP SDK surfaces them as JSON Schema constraints (`minimum`, `maximum`, `minLength`, `maxLength`, `pattern`). No extra configuration is needed. See [Validation-constraint schema](#validation-constraint-schema).
- **Tool `Title`.** `[McpTool(Title = "Friendly Name")]` sets the MCP tool `title` field that clients may show in their UI instead of the raw tool name. Without it, McpIt derives a title from the method name, minus a trailing `Async` on `Task`/`ValueTask`-returning methods (inline-lambda tools get an empty title).
- **[OpenTelemetry](#opentelemetry).** Trace loopback calls and tool searches, measure durations, and track outcomes and match counts.
- **Source-generated body serialization.** Provide a `JsonSerializerContext` via `AddMcpEndpoints(o => o.SerializerOptions = ...)` to serialize request bodies without reflection at runtime. Omitting it falls back to reflective serialization. See [Native AOT](#native-aot) for what is and is not AOT-safe.
- **Token-cost report.** The `mcp-token-report` tool measures what your tool list costs the model and can [compare schemas and token budgets](#tool-schema-snapshots-and-token-budgets) against a saved baseline.

---

## Authentication

The generated tools reach your endpoints through a loopback HTTP call to your own app. By default that call carries no headers, so if an endpoint is protected (Basic, Bearer, an API key) the loopback arrives unauthenticated and the endpoint returns 401. Forward the credentials the MCP client already sent:

```csharp
builder.Services.AddMcpEndpoints(options =>
{
    options.BaseAddress = new Uri("https://localhost:5001/");  // required when forwarding (see below)
    options.ForwardAuthorization = true;        // copy the incoming Authorization header
    options.ForwardedHeaders.Add("X-Api-Key");  // and any other headers, by name (case-insensitive)
});
```

`ForwardAuthorization` copies the incoming request's `Authorization` header onto each loopback call; `ForwardedHeaders` is a general allowlist for anything else (API keys, cookies, tenant headers). Both are off by default, so existing apps are unaffected. Forwarding requires that the MCP client authenticated to reach `/mcp` in the first place (so there is an incoming header to copy); for service-to-service credentials independent of the caller, register a `DelegatingHandler` on the typed `IMcpEndpointInvoker` client instead.

**Forwarding requires an explicit `BaseAddress`.** Without forwarding, McpIt auto-detects the loopback host from the incoming request. That host comes from the client-controlled `Host` header, so forwarding credentials to an auto-detected host could leak them to a spoofed host. To prevent that, enabling `ForwardAuthorization` or `ForwardedHeaders` without setting `BaseAddress` throws at startup. Pin `BaseAddress` to the host you trust.

### Client IP, rate limits and IP rules

The loopback call comes from `127.0.0.1` (or `::1`), so by default every MCP caller looks like localhost to your endpoints. Per-IP rate limiters (`Microsoft.AspNetCore.RateLimiting` partitioned by IP, AspNetCoreRateLimit, login or password-reset throttles), IP allow/block lists and audit logs then see one local client, and a limiter that exempts loopback or private addresses lets MCP callers skip brute-force protection entirely. Carry the caller's address on the loopback call:

```csharp
builder.Services.AddMcpEndpoints(o => o.ForwardClientAddress = true);
builder.Services.Configure<ForwardedHeadersOptions>(o =>
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor);   // loopback is a known proxy by default

app.UseForwardedHeaders();   // before rate limiting, auth and logging
```

`ForwardClientAddress` appends the MCP request's `HttpContext.Connection.RemoteIpAddress` to the `X-Forwarded-For` chain (`<incoming chain>, <remote ip>`) and passes an incoming `X-Real-IP` through. McpIt only appends the peer address it observed; it never decides which client-supplied values to trust. That stays with `ForwardedHeadersMiddleware`, which honours `X-Forwarded-For` only when the immediate peer is in `KnownProxies`/`KnownNetworks`. Those trust `127.0.0.1` and `::1` by default; if you replace them, keep loopback in the list or the loopback call's header is ignored. When the MCP request already went through `UseForwardedHeaders` (your app sits behind a proxy), `RemoteIpAddress` is the client that middleware resolved, so the loopback resolves to the same client with the default `ForwardLimit` of 1. Nothing is added when there is no HttpContext or the remote address is unknown.

It is off by default, so existing apps are unchanged. It does not require `BaseAddress`, because it sends no credentials, only addresses that describe the caller. With it on, `X-Forwarded-For` and `X-Real-IP` in `ForwardedHeaders` are handled by `ForwardClientAddress` rather than copied verbatim, so the chain is never duplicated. Before 1.6.1 the only workaround was `ForwardedHeaders.Add("X-Forwarded-For")`, which copies the chain but drops the MCP caller's own address unless a proxy in front already set it.

**`[McpTool]` on `[AllowAnonymous]` actions.** An anonymous endpoint exposed as a tool (login, sign-up, password reset) is reachable by any MCP client. Its IP-based throttling only works with `ForwardClientAddress` (or an equivalent), so turn it on before exposing such actions, or keep them out of the tool surface.

A 401 or 403 from a protected endpoint reaches the agent as a tool error (`HTTP 401 Unauthorized: ...`); see [Errors, binary answers and timeouts](#errors-binary-answers-and-timeouts).

---

## Errors, binary answers and timeouts

### Endpoint errors

A non-2xx answer is returned to the agent as a tool error (`isError: true`) whose text has the status code, the reason phrase and the response body, so the agent can tell a 401 (needs login) from a 404 (wrong id), read a validation message and fix its call, or wait after a 503:

```json
{"content":[{"type":"text","text":"HTTP 400 Bad Request: {\"title\":\"One or more validation errors occurred.\",\"errors\":{\"month\":[\"month must be 1-12\"]}}"}],"isError":true}
```

The body is cut at `MaxErrorBodyLength` characters (default 2000) and is never shaped by `[McpToolOutput]`. If your error pages can contain internals (stack traces, the developer exception page, SQL), show less:

```csharp
builder.Services.AddMcpEndpoints(o =>
{
    o.ErrorDetail = McpErrorDetail.Status;   // "HTTP 500 Internal Server Error", no body
    // McpErrorDetail.None: only "The endpoint call failed."
});
```

`ThrowOnUnsuccessfulResponse = true` throws `McpEndpointInvocationException` (with `StatusCode`, `ResponseBody` and `RequestUrl`) instead, for MCP call filters or other server-side code that wants an exception. It derives from the SDK's `McpException`, so the agent still gets an error result with the same `ErrorDetail` text rather than the SDK's generic "An error occurred invoking".

### Binary answers

The answer's `Content-Type` decides what the agent gets:

| Content-Type | Tool result |
|---|---|
| `text/*`, JSON, XML (`image/svg+xml` too), YAML, CSV, none | text, shaped by `[McpToolOutput]` |
| `image/*` | image content (base64 `data`, `mimeType`) |
| `audio/*` | audio content |
| anything else (`application/pdf`, `application/octet-stream`, office formats) | an embedded resource with a base64 `blob`, the `mimeType` and the URI `mcpit://endpoint/<path>` |

Generated tools limit successful text and JSON responses to 8 MiB before output shaping. Oversized responses fail with a tool error so callers never receive partial JSON. Prefer pagination for large collections. Set `McpEndpointsOptions.MaxTextBytes` to adjust the limit, use zero for empty bodies only, or use a negative value to retain only the HTTP client buffer limit.

Binary answers larger than `MaxBinaryBytes` (default 1 MiB) are replaced by a short text such as `Binary response not returned: application/pdf, 3.2 MB, over the McpEndpointsOptions.MaxBinaryBytes limit of 1 MB.`, since base64 content lands in the model's context. Set `MaxBinaryBytes = 0` to always return that text instead of the bytes.

### Loopback timeouts and resilience

A loopback call fails after `HttpClient`'s 100 seconds unless you set `Timeout` (`Timeout.InfiniteTimeSpan` is allowed). The agent then gets a tool error saying the endpoint did not answer in time and may still complete. Cancelling the MCP request (`notifications/cancelled`) cancels the loopback call too.

```csharp
builder.Services.AddMcpEndpoints(
    o => o.Timeout = TimeSpan.FromMinutes(5),
    http => http.AddStandardResilienceHandler());   // the loopback client's IHttpClientBuilder
```

**Per-tool timeout (1.8.0+).** One slow endpoint does not have to set the limit for every tool. `[McpTool(TimeoutSeconds = 300)]` limits that tool's loopback call; it works on controller actions, minimal-API handlers and lambdas, and on a controller class as the default for its actions (a positive action value wins). `0`, the default, means only `Timeout` applies; negative values are ignored. `Timeout` stays the upper bound, so a per-tool value above it never fires: to let a tool wait longer than 100 s, raise `Timeout` (or set it to `Timeout.InfiniteTimeSpan`) and give the faster tools their own limits.

```csharp
builder.Services.AddMcpEndpoints(o => o.Timeout = Timeout.InfiniteTimeSpan);

[McpTool(TimeoutSeconds = 30)]                 // default for this controller's tools
public class BookingsController : ControllerBase
{
    [HttpPost, McpTool(TimeoutSeconds = 300, AllowDestructive = true)]   // the slow supplier call
    public Task<Booking> Book(BookingRequest request) => ...;
}
```

When the per-tool limit elapses, the agent gets a tool error naming the call and the limit (`did not answer within 5 min (the tool's [McpTool(TimeoutSeconds)] limit)`) with the same may-still-complete warning. Cancelling the MCP request still cancels the call as a cancellation, not a timeout error. The value reaches the invoker as `McpToolOutputShape.Timeout`; a custom `IMcpEndpointInvoker` that relies on the default `InvokeToolAsync` gets the limit through the cancellation token it is passed. `TimeoutSeconds` is not part of the manifest hash.

The loopback `HttpClient` is a typed client named `McpEndpointsOptions.HttpClientName`, so `services.AddHttpClient(McpEndpointsOptions.HttpClientName)` reaches it as well (delegating handlers, a primary handler, Polly).

**A timeout or retry does not undo a write.** When a call times out, the endpoint keeps running: a booking or payment can commit after the agent was told the call failed, and an agent (or a retry handler) that tries again makes it twice. For tools marked `AllowDestructive`, set a `Timeout` longer than the endpoint takes, make the endpoint idempotent (an idempotency key, or a check for an existing record), and keep retry handlers to idempotent requests.

---

## Safety hints

Every tool carries the MCP hints `readOnlyHint`, `destructiveHint`, `idempotentHint` and `openWorldHint`. By default they come from the HTTP verb:

| Verb | readOnly | destructive | idempotent |
|---|---|---|---|
| GET, HEAD | yes | no | yes |
| POST, PATCH | no | yes | no |
| PUT, DELETE | no | yes | yes |

`openWorldHint` is `false`. A destructive tool raises build warning `MCPGEN002` until you acknowledge it with `AllowDestructive = true`.

Many APIs use POST for reads: searches with large filter bodies, price calculations, previews, lookups by a list of ids. Clients that trust the hints block or prompt on such a tool. Correct the hints on `[McpTool]` (1.9.0+):

```csharp
[HttpPost("search")]
[McpTool(ReadOnly = true)]               // readOnly, not destructive, idempotent; no MCPGEN002
public Task<SearchResponse> Search(SearchRequest request) => ...;

[HttpPost("drafts")]
[McpTool(Destructive = false)]           // a write that only adds: not read-only, not destructive, no MCPGEN002
public Task<Draft> CreateDraft(DraftRequest request) => ...;
```

| Property | Effect |
|---|---|
| `ReadOnly = true` | `readOnlyHint: true`, `destructiveHint: false`, `idempotentHint: true` unless `Idempotent` is set. No `MCPGEN002`. |
| `Destructive = false` | Not destructive. A write verb stays not read-only; a GET stays read-only. No `MCPGEN002`. |
| `Destructive = true` | Destructive and not read-only, whatever the verb. Idempotent goes back to the verb's value if a class `ReadOnly = true` had set it. `MCPGEN002` until `AllowDestructive = true`. |
| `Idempotent` | Sets `idempotentHint`. |
| `OpenWorld` | Sets `openWorldHint` (default `false`). |

Only the properties you set override the verb. They work on controller actions, minimal-API handlers and inline lambdas. On a controller class each one is a default for the class's actions, and an action's explicit value wins. Setting `ReadOnly = true` together with `AllowDestructive = true` or `Destructive = true` on the same attribute is build error `MCPGEN009`; a class with `AllowDestructive = true` and an action with `ReadOnly = true` is fine.

The final hints also flow into the [generated catalog](#help-agents-find-the-right-tool-150) (`McpToolDescriptor.ReadOnly`/`Destructive`), `search_tools` results, the served `/llms.txt`, the server card and the read intent of the `search_tools` ranking. They are not part of the [manifest hash](#tool-manifest-integrity-hash).

---

## Per-tool auth scope gate

`[McpTool(RequiredScope = "...")]` makes the generated tool verify the caller's `ClaimsPrincipal` carries that OAuth scope before the loopback call. If the scope is absent the tool returns a structured JSON error immediately, without touching the endpoint.

```csharp
/// <summary>Cancels an order. Requires the "orders:write" scope.</summary>
[HttpDelete("{id}")]
[McpTool(Name = "cancelOrder", AllowDestructive = true, RequiredScope = "orders:write")]
public ActionResult<Order> CancelOrder(int id) { ... }
```

Scope matching reads every claim whose type is literally `scope` or `scp`, splits each value on spaces (so `"read orders:write"` works), and compares each token exactly with the required scope.

With JwtBearer, the default inbound claim mapping renames `scp` to a long URI claim type that the gate does not read, so set `options.MapInboundClaims = false`.

When the check fails, the tool returns a JSON error:

```json
{"error":"forbidden","tool":"cancelOrder","requiredScope":"orders:write"}
```

For a tool with an [output schema](#output-schema-and-structured-content), this text is returned as an error result (`isError: true`), since it does not match the schema.

The runtime helper that the generated code calls is `McpIt.McpScopeGuard`:

- `McpScopeGuard.HasScope(IHttpContextAccessor?, string)`: returns `true` when the current user carries the scope. Returns `true` unconditionally when `requiredScope` is null or empty (no gate). Returns `false` when the accessor, its `HttpContext`, or the `User` is null.
- `McpScopeGuard.Denied(string toolName, string requiredScope)`: returns the stable JSON error string. Built with `Utf8JsonWriter`, so no reflection and AOT-clean.

`IHttpContextAccessor` is registered automatically by `AddMcpEndpoints`, so no extra DI setup is needed.

---

## API versioning

McpIt supports URL-segment API versioning out of the box, for both the modern `Asp.Versioning` package and the legacy `Microsoft.AspNetCore.Mvc.Versioning`. No changes to your controllers are required.

When a route contains a `{version:apiVersion}` token, the generator resolves each endpoint's version from attributes already on your code and bakes a concrete segment into the loopback path it emits. Without this the loopback call would 404 on the literal token.

```csharp
namespace Api.V1;

[ApiController]
[ApiVersion("1.0")]
[Route("v{version:apiVersion}/account")]
public class AccountController : ControllerBase
{
    /// <summary>Returns account info.</summary>
    [HttpGet("info")]
    [McpTool]
    public string Info() => "v1 account info";
}

namespace Api.V2;

[ApiController]
[ApiVersion("2.0")]
[Route("v{version:apiVersion}/account")]
public class AccountController : ControllerBase
{
    /// <summary>Returns account info.</summary>
    [HttpGet("info")]
    [McpTool]
    public string Info() => "v2 account info";
}
```

McpIt generates two distinct tools: `info_v1` (loopback path `/v1/account/info`) and `info_v2` (loopback path `/v2/account/info`). The version suffix keeps names unique so both `Info` actions appear in `tools/list` without collision, even though they share a class name and a method name across the two version namespaces. A single controller can also map several versions with `[MapToApiVersion]` on differently named actions; the resolved version is folded into each derived name the same way.

**Version resolution order per action:** `[MapToApiVersion]` on the method, then `[ApiVersion]` on the method, then `[ApiVersion]` on the controller. When several versions apply, the highest wins.

**Segment format:** a minor version of zero is dropped (`[ApiVersion("1.0")]` produces `/v1/`), matching the common convention. A non-zero minor is preserved (`2.1` produces `/v2.1/`).

**Name suffix opt-out:** set an explicit name with `[McpTool(Name = "myTool")]` or a class-level `NamePrefix`, and McpIt uses that name as-is with no auto-suffix.

**Build warning `MCPGEN003`:** if a route contains `{version:apiVersion}` but no `[ApiVersion]` or `[MapToApiVersion]` can be found on the action or its controller, the build warns rather than silently emitting a tool that would 404.

---

## Minimal-API support

McpIt generates tools for minimal-API handlers alongside controller actions. Three handler shapes are all supported:

- **Named method-group handlers.** `[McpTool]` on a named static or instance method, referenced as a method group in the `MapGet`/`MapPost`/etc. call.
- **`MapGroup` prefix chains.** The generator resolves the chain at compile time and combines every prefix with the route segment. Both direct-chain (`app.MapGroup("/api").MapGet(...)`) and variable form (`var g = app.MapGroup("/api"); g.MapGet(...)`) work, including nested groups.
- **Inline lambdas.** `[McpTool]` placed in the attribute list directly on the lambda expression.

**Inline lambda tool names.** A lambda has no method name, so the tool name is auto-derived as `{verb}_{sanitizedRoute}` (for example, a GET handler on `/ping/{name}` produces tool name `get_ping_name`). Use `[McpTool(Name = "...")]` to set the tool name explicitly and `[McpTool(Title = "...")]` to set the display title (without it, a lambda tool's title is empty).

```csharp
// Named method-group handler: [McpTool] on the method itself.
public static class ThingHandlers
{
    /// <summary>Gets a thing by its id.</summary>
    /// <param name="id">The numeric thing id to retrieve.</param>
    [McpTool(Name = "getThing")]
    public static string GetThing(int id) => $"thing-{id}";
}

// MapGroup prefix chain: generator combines prefix and route -> /api/things/{id}.
var g = app.MapGroup("/api");
g.MapGet("/things/{id}", ThingHandlers.GetThing);

// Inline lambda: [McpTool] in the lambda attribute list.
// Auto-derived tool name: "get_ping_name". Override with Name = "..." if needed.
app.MapGet("/ping/{name}", [McpTool] (string name) => $"pong {name}");
```

Nested `MapGroup` chains work: the generator walks the full chain and concatenates all segments.

---

## Agent skill

The [`skills/mcpit`](skills/mcpit/SKILL.md) skill teaches a coding agent to add McpIt to an ASP.NET Core project: install, `Program.cs` wiring, choosing and annotating endpoints, output trimming, auth forwarding and `MCPGEN` diagnostics. It uses the open Agent Skills format, so it works in Claude Code, Cursor, GitHub Copilot and other agents that load skills.

```bash
# Claude Code
/plugin marketplace add tmatiashvili/McpIt
/plugin install mcpit@mcpit
```

For other agents, copy the `skills/mcpit` folder into the agent's skills directory.

---

## Tool playground

Explore and call tools from a browser in your ASP.NET Core app. Add the playground next to your existing MCP mapping.

```csharp
app.MapMcp("/mcp");
if (app.Environment.IsDevelopment())
    app.MapMcpPlayground();
```

Open `/mcp/playground` on the app's origin. Filter the advertised tools, inspect input and output schemas, then enter arguments in the generated fields or switch to raw JSON. **Run tool** sends a real MCP call. The response panel shows the result, elapsed time and a copy button. When the server sends a tool list change during a call, the playground refreshes the list automatically. Both input modes reject integers outside the JavaScript safe range (±9,007,199,254,740,991) to avoid sending rounded IDs.

The page and browser client are embedded in McpIt. They use the same origin and browser credentials, with no separate frontend build or proxy. For a custom route, use `app.MapMcpPlayground("/try", mcpPath: "/api/mcp")`. Both paths are relative to the app's path base.

The playground is opt-in. Protect the MCP endpoint independently of the page. You can apply `.RequireAuthorization("operators")` to each mapping when that policy is configured. Calls without an explicit read-only hint and calls marked destructive require confirmation. Hints are advisory. Canceling or timing out after 30 seconds stops the browser from waiting, and the server may still finish the operation.

## Export and compare the complete generated tool catalog

Install `McpIt.Tool` with `dotnet tool install -g McpIt.Tool`. Run export on a **trusted project** with the .NET 10 SDK. Export builds the project and loads its assembly, so build targets and assembly initialization can run. It does not start the web host or call any tool.

```bash
mcpit catalog export --project samples/SampleApi --output tools.json
mcpit catalog diff tools.baseline.json tools.json --fail-on-breaking-change --json
mcp-token-report tools.json --baseline tools.baseline.json --markdown
```

Pass a project file or a directory with one project. Export defaults to the current directory and writes JSON to stdout when you omit `--output`. For multi-target projects it prefers net10.0, then the first declared framework.

The versioned snapshot covers all generated tools in the project, including those hidden by SearchOnly and Dynamic discovery. Each entry includes its route, HTTP method, category, keywords, hints, declared pinning (`alwaysListed`), scope, SDK input schema, output schema when available, and estimated token cost. Older generators may mark a scope as unknown. Treat exports as internal API documentation because they can expose routes and authorization requirements.

Runtime configuration, manually registered tools and session visibility are outside the generated catalog. Use a live snapshot to measure what a client actually sees. Catalog diff reports metadata changes separately. Its optional compatibility check covers tool names and schemas, so review scope and route changes separately. Exit codes are 0 for success, 1 for a failed compatibility check and 2 for invalid arguments or operational errors.

---

## Diagnose a project with `mcpit doctor`

Run the diagnostic tool from a checkout with the .NET 10 SDK. It can inspect projects targeting .NET 8, 9 or 10.

```bash
dotnet run --project src/McpIt.Tool -- doctor samples/SampleApi
```

Install [`McpIt.Tool`](https://www.nuget.org/packages/McpIt.Tool) with `dotnet tool install -g McpIt.Tool`. In a directory containing one C# project, run `mcpit doctor` or pass the project path explicitly.

```bash
mcpit doctor src/Orders/Orders.csproj
mcpit doctor src/Orders --endpoint http://localhost:5199/mcp
mcpit doctor src/Orders --strict --json > doctor.json
```

| Checks | What doctor inspects |
| --- | --- |
| MCPD0xx | McpIt references, the source generator analyzer, and XML documentation settings |
| MCPD1xx | C# registration calls, HTTP transport, endpoint mapping and annotated handlers |
| MCPD2xx | With `--endpoint`, live tool discovery, duplicate names, missing descriptions and search mode |

Local checks read the project, nearest `Directory.Build.props`, existing restore metadata and C# syntax. They honor unconditional, project-relative `<Compile Remove="...">` patterns and report `MCPD108` for exclusions that require MSBuild evaluation. They never build or run your project. Run `dotnet restore` first for a package-based app. Conditional compilation, custom imports, linked files and registration in other assemblies can make static findings inconclusive.

The optional endpoint check uses Streamable HTTP with a 15-second timeout. It lists advertised tools without invoking them. Search mode may hide additional tools. Use an endpoint accessible without credentials.

Exit code **0** means the checks passed, **1** means errors were found (or warnings with `--strict`), and **2** indicates invalid arguments or project selection. The JSON report includes findings with check codes, severity, messages and suggested fixes.

## Token report tool

`mcp-token-report` is an offline analyzer that shows how many tokens your `tools/list` surface spends in the model's context. AI agents load every tool's name, description, and input schema before the user asks anything, so a large tool surface is a real, recurring context cost. The tool reads a running MCP server or a saved `tools/list` JSON file, reports per-tool and total token counts, and can gate a build with `--budget`. For reproducible offline checks, pass a complete saved inventory. Live checks connect to the server and follow all pages. Invalid or incomplete inventories fail the check.

```bash
dotnet tool install -g McpIt.TokenReport.Tool

mcp-token-report http://localhost:5199/mcp            # or a saved tools-list.json
mcp-token-report http://localhost:5199/mcp --markdown # Markdown table for CI artifacts
mcp-token-report http://localhost:5199/mcp --budget 2000   # exit 1 if over budget
```

### Tool schema snapshots and token budgets

Save an approved inventory once and commit the JSON file alongside your API. Use the same server configuration and permissions when you compare revisions.

```bash
mcp-token-report http://localhost:5199/mcp --snapshot tools.baseline.json
```

In CI, compare a running endpoint or a complete saved `tools/list` response against that file.

```bash
mcp-token-report tools.current.json --baseline tools.baseline.json \
  --budget 2000 --max-increase 50 --fail-on-schema-change --markdown
```

The report shows each changed tool and the net change across the inventory. Omit the checks to review changes without blocking CI. A failed check exits with code 1.

| Check | When it fails |
| --- | --- |
| `--budget 2000` | The current total exceeds 2,000 estimated tokens. |
| `--max-increase 50` | The current total exceeds the baseline by more than 50 tokens. Savings on one tool can offset growth on another. |
| `--fail-on-schema-change` | A tool was added or removed, or an input or output schema changed. Editing only a tool description passes this check. |
| `--fail-on-breaking-change` | A tool disappears, inputs become more restrictive, or an output guarantee is lost. |

For example, `mcp-token-report tools.json --baseline baseline.json --fail-on-breaking-change --json` reports each potential break with a tool name, JSON Pointer and reason. Adding a tool or optional input passes. Removing an input, requiring a new one, narrowing accepted enum values or widening possible output types can fail. The detector checks nested properties, array items and common constraints. It does not resolve `$ref` or evaluate schema combinators. Changes to patterns and formats are treated conservatively. Use the stricter schema check to review every structural edit.

All checks except `--budget` require `--baseline`. The schema check detects structural differences, including compatible additions. Object key order and tool order are ignored. Array order is preserved. Token estimates cover tool names, descriptions and input schemas. Output schemas are tracked separately and can change without affecting the estimate.

Snapshots use versioned JSON with stable ordering. To review an update, use `--baseline tools.baseline.json --snapshot candidate.json`, inspect the diff, then replace the baseline after approval. The CLI writes the candidate only after all requested checks pass.

---

## Nested and array field projection

`[McpToolOutput(Fields = ...)]` accepts dot paths and array markers in addition to top-level property names.

- **Dot path** (`"customer.name"`): drills into a nested object and keeps only that leaf.
- **Array marker** (`"lines[].sku"`): projects every element of an array down to the named sub-property.
- **`MaxItems`**: when the response root is a JSON array, keeps only its first N elements. It does not cap arrays nested inside an object (such as `lines` below).

Shaping order: project fields, cap items, truncate length. When the root is an array, `Fields` is applied to each element.

```csharp
[HttpGet("{id}/lines")]
[McpTool(Name = "getOrderLines", Title = "Order Lines")]
[McpToolOutput(Fields = new[] { "id", "customer.name", "lines[].sku" }, MaxLength = 2000)]
public ActionResult<OrderDetail> GetOrderLines(int id) { ... }

[HttpGet]
[McpTool(Name = "listOrders")]
[McpToolOutput(Fields = new[] { "id", "status" }, MaxItems = 20)]   // root is an array
public IEnumerable<Order> ListOrders() { ... }
```

Given a response like `{ "id": 1, "customer": { "name": "Ada", "email": "..." }, "lines": [{ "sku": "A1", "qty": 2 }] }`, the projected output is `{ "id": 1, "customer": { "name": "Ada" }, "lines": [{ "sku": "A1" }] }`. The `email` and `qty` fields never reach the model.

---

## Output schema and structured content

Since MCP protocol 2025-06-18 a tool can declare an `outputSchema` and return `structuredContent`, so clients can rely on the shape of the answer instead of parsing text. McpIt does this for every tool whose success type it can tell:

| Endpoint returns | Output schema |
|---|---|
| `T`, `Task<T>`, `ValueTask<T>`, `ActionResult<T>`, `Task<ActionResult<T>>` | `T` |
| `Ok<T>`, `Created<T>`, `Accepted<T>`, `Results<Ok<T>, NotFound, ...>` (minimal APIs) | `T` (when exactly one typed 2xx result) |
| `IActionResult`, `ActionResult`, `IResult` with `[ProducesResponseType(typeof(T), 200)]`, `[ProducesResponseType<T>(201)]` or `[Produces(typeof(T))]` | `T` (the 200 entry, else the single 2xx type) |
| `IActionResult` / `IResult` without those, `void`, `Task` | none |

`T` must be an object (your class, record or struct) or a collection of anything (`List<T>`, `T[]`, `IEnumerable<T>`, ...). A collection is listed and returned as `{"result": [...]}` on every MCP protocol version, so the schema always matches the answer (SDK 2.x would otherwise list a bare array to clients on protocol 2026-07-28 or later). Strings, numbers, dates, `Guid`, `byte[]`, streams and file results, dictionaries, `object`, `JsonElement`, abstract types and types with `[JsonConverter]`/`[JsonPolymorphic]` get no output schema, because McpIt cannot promise their JSON is an object the schema describes.

```csharp
/// <summary>Gets an order by id.</summary>
[HttpGet("{id}")]
[McpTool]
public async Task<ActionResult<Order>> GetOrder(int id) { ... }
```

`tools/list` shows `"outputSchema": {"type":"object","properties":{"id":...,"status":...}}`, and a call returns

```json
{"content":[{"type":"text","text":"{\"id\":7,\"status\":\"paid\"}"}],"structuredContent":{"id":7,"status":"paid"}}
```

The schema is built by the MCP SDK from `typeof(T)` (`[McpServerTool(UseStructuredContent = true, OutputSchemaType = typeof(T))]` on the generated tool) with the same serializer options and schema generation as the input schema, camelCase by default, matching ASP.NET Core's JSON output. If your API uses other JSON naming, pass matching options to `WithTools...(serializerOptions)` or opt out.

- **Text is still there.** The text block holds the same JSON for clients that ignore `structuredContent`.
- **What gets no `structuredContent`:** error answers (`isError: true`), binary answers, non-JSON answers, a `204 No Content`, and a JSON answer of the wrong kind (an array where an object was declared). Those are returned as before. A `RequiredScope` denial of a tool with an output schema is an error result.
- **`[McpToolOutput]` turns it off.** Projected or truncated answers no longer match `T`, so a tool with `Fields`, `MaxItems` or `MaxLength` lists no output schema and returns text only.
- **Opt out** with `[McpTool(StructuredOutput = false)]` for endpoints whose answers vary in shape. On a controller class it sets the default for its actions; an action that sets it wins.
- **Native AOT:** the SDK creates the schema when tools are registered. Where reflection-based JSON is disabled, add the result types to the `JsonSerializerContext` you pass to the SDK's `WithTools...` call (as for `[FromBody]` input types), or opt out.

---

## Where parameters are sent

With `[FromRoute(Name = "id")] int orderId`, the tool accepts `orderId` and fills the route token `{id}`. Controller actions can use `[HttpGet("{id}")]` or pair `[HttpGet]` with `[Route("{id}")]`. Give overloaded actions distinct `[McpTool(Name = "...")]` values.

The generated tool sends each argument where the endpoint binds it. A binding attribute decides on its own: `[FromRoute]` (or a name in the route template) fills the route, `[FromQuery]` the query string (a `[FromQuery]` object is flattened into `Name=value` pairs), `[FromBody]` the JSON body, `[FromForm]` and file parameters a `multipart/form-data` body (see [File uploads and form posts](#file-uploads-and-form-posts)), and `[AsParameters]` the route and query. Simple values (`int`, `string`, `Guid`, `DateTimeOffset`, enums, ...) without an attribute are query values everywhere. For collections and objects without an attribute, McpIt follows the binding of each kind of endpoint (checked against ASP.NET Core 8 and 10):

| Unattributed parameter | `[ApiController]` controller | Controller without `[ApiController]` | Minimal API GET/DELETE | Minimal API POST/PUT/PATCH |
|---|---|---|---|---|
| `int[]`, `string[]`, `Guid[]`, `int[]?` | JSON body | query (`ids=1&ids=2`) | query | JSON body |
| `List<int>`, `IEnumerable<int>` | JSON body | query | `List<T>`: fails at startup; `IEnumerable<T>`: from DI (not a tool argument) | `List<T>`: JSON body; `IEnumerable<T>`: from DI (not a tool argument) |
| object (`Filter filter`) | JSON body | query pairs (`Name=x&Page=3`), optional | fails at startup | JSON body |
| one-string type: static `TryParse`, `IParsable<T>`, `[TypeConverter]` (controllers), `StringValues` | query | query | query (arrays of `TryParse` types too) | query (arrays: JSON body) |

A type the endpoint parses from one string itself (a static `TryParse(string, out T)` or `TryParse(string, IFormatProvider, out T)`, declared or inherited from a base class, `IParsable<T>`/`ISpanParsable<T>` even when implemented explicitly, or on controllers a `[TypeConverter]`) is a **`string` argument** in the tool's schema wherever it goes to the route, the query or a form field, and `string[]` for an array or list of them. The agent writes the value in the type's text form (`"5"` for `record OrderId(int Value)` with a `TryParse`) and McpIt sends it unchanged (URL-escaped; route values are still checked for `.`/`..` segments), so `ToString()` no longer has to round-trip. The same applies to such members of a `[FromQuery]`/`[AsParameters]` object (or an unattributed object on a controller without `[ApiController]`): the tool then takes a generated mirror of the object whose parsed members are strings and whose other members are nullable unless required. Members of a `[FromForm]` model are string fields of its mirror the same way (`Id`, `Inner.Ref`, `Rows[0].Rid`). A minimal-API type with a static `BindAsync` binds itself from the request (ahead of its `TryParse`), so it is not a tool argument and nothing is sent for it; `[FromQuery]` on it makes ASP.NET Core use `TryParse`, and the tool then takes a string. An interface parameter with `[ModelBinder(typeof(MyBinder))]` on a controller is a `string` argument too, sent as the query value the binder reads by its model name (the parameter name, or `[ModelBinder(Name = "...")]`). A value sent as a JSON body (an `[ApiController]` array, `[FromBody]`) keeps its declared type.

`[ApiController]` counts on the class, a base class or the assembly. Its binding source inference makes every type MVC cannot convert from one string `[FromBody]`, whatever the HTTP method. A controller without it never reads the JSON body: collections and object properties come from the query string. A JSON body on a GET or DELETE works against MVC but is easily dropped by proxies and clients, so McpIt reports `MCPGEN008` (Info) for it: add `[FromQuery]` to send the value in the query string instead, or `[FromBody]` to keep the body and silence the hint. Parameters the endpoint gets from DI or the HTTP context are not tool arguments and nothing is sent for them: `CancellationToken`, `[FromServices]`/`[FromKeyedServices]` parameters, `HttpContext`, `HttpRequest`, `HttpResponse`, `ClaimsPrincipal`, `Stream`, `PipeReader`, `IFormCollection`, and unattributed interfaces that are not collections (`IOptions<T>`, `ILogger<T>`, your services). A concrete service class needs `[FromServices]` to be recognized, except on a minimal-API GET or DELETE handler, where a class with no settable properties (and no constructor that binds properties) is taken for a service: ASP.NET Core would refuse to start with any other class there. When a tool has both an explicit `[FromBody]` parameter and an inferred one (or a plain controller's collection of objects), the `[FromBody]` one is the body. A flattened object's collections of objects are skipped (MVC wants indexed keys such as `Items[0].Name`); collections of simple values repeat the key. McpIt cannot see `ApiBehaviorOptions.SuppressInferBindingSourcesForParameters` or custom binding conventions; with those, put the attribute on the parameter.

## Actions that read the request body themselves

The input schema of a tool comes from the action's parameters. An action that reads `Request.Body` itself, instead of binding a `[FromBody]` parameter (common with `[RequestSizeLimit]`, content-type checks or custom parsing), has no body parameter to describe, so its tool would get an empty schema and send an empty body. Declare the body type with `[McpToolBody]`:

```csharp
/// <summary>Imports a batch of orders from a JSON payload.</summary>
[HttpPost("import")]
[RequestSizeLimit(64 * 1024)]
[McpTool(Name = "importOrders", AllowDestructive = true)]
[McpToolBody(typeof(ImportOrdersRequest), Description = "The source system and the orders to import.")]
public async Task<IActionResult> ImportOrders()
{
    var request = await JsonSerializer.DeserializeAsync<ImportOrdersRequest>(Request.Body);
    ...
}
```

The tool gets a `body` argument with `ImportOrdersRequest`'s JSON schema, and the generated tool sends it as the JSON request body, exactly as it does for a `[FromBody]` parameter (including the source-generated `SerializerOptions` path, so add the type to your `JsonSerializerContext`). `Description` is optional and becomes the argument's description. `[McpToolBody]` also works on minimal-API handler methods and inline lambdas.

- If the action also has a request-body parameter (`[FromBody]`, or a complex-type parameter), `[McpToolBody]` is ignored and `MCPGEN006` is reported: a request carries only one body.
- If a real parameter is already named `body`, the argument is named `requestBody`.
- A POST/PUT/PATCH tool that sends no body at all gets the Info-level hint `MCPGEN007`. Many such endpoints legitimately take no body (`POST orders/{id}/cancel`); it is a nudge, not a warning. It is not reported for a minimal-API handler that has no way to read the body itself (no `HttpContext`, `HttpRequest`, `Stream`, `PipeReader` or `IHttpContextAccessor` parameter), nor for an endpoint that reads an `IFormCollection` (a form, which `[McpToolBody]` would not send; bind a `[FromForm]` model instead).

---

## File uploads and form posts

An action that takes a file (`IFormFile`, `IFormFileCollection`, `IFormFile[]`, `List<IFormFile>`) or `[FromForm]` arguments reads a `multipart/form-data` body. Its tool gets file arguments the agent can fill and sends that body:

```csharp
public class UploadRequest
{
    /// <summary>The order the document belongs to.</summary>
    public Guid OrderId { get; set; }
    public string? Title { get; set; }
    public IFormFile? File { get; set; }
}

/// <summary>Attaches a document to an order.</summary>
[HttpPost("api/orders/documents")]
[McpTool(AllowDestructive = true)]
public Task<IActionResult> Upload([FromForm] UploadRequest request) => ...;
```

The agent calls it with:

```json
{ "request": { "orderId": "3f25e3c4-...", "title": "Invoice",
               "file": { "fileName": "invoice.pdf", "contentType": "application/pdf", "contentBase64": "JVBERi0x..." } } }
```

- **Files.** Each file is a `McpFileArgument`: `fileName` is required, the content comes from exactly one of `contentBase64` or `resourceUri` (1.8.0+, see below), and `contentType` defaults to `application/octet-stream`. A `data:application/pdf;base64,...` URL is accepted as `contentBase64` and supplies the type. File collections are arrays of it. The endpoint gets an ordinary `IFormFile` with that name, type and bytes. The schema lists `contentBase64` and `resourceUri` as optional (a schema generated from a .NET type cannot say "one of"); their descriptions tell the agent, and a call with both or neither fails with a tool error.
- **`[FromForm]` models** become one object argument generated from the model: file properties become `McpFileArgument`, other properties keep their type, and properties the agent leaves out are not sent, so the model keeps its defaults. Properties with `[Required]`/`[BindRequired]` or a non-nullable reference type are required, as MVC validates them. Nested objects are sent as `Parent.Child` fields, down to three levels.
- **Files in nested objects** (1.8.0+). A nested object that holds files (`Request.Attachment.File`) gets its own generated class with `McpFileArgument` members, and the file is sent as the part `Attachment.File`, as MVC binds it. Nested objects without files keep their own type in the schema.
- **Collections of objects** (1.8.0+). `List<Item>`, `Item[]` and other collections of a class are arrays of that item in the schema (an array of a generated item class when the item holds files), sent with indexed names: `Items[0].Name`, `Items[0].File`, `Items[1].Name`. Null items are skipped without leaving a gap in the indexes. MVC stops at the first index with no values, so an item whose members are all left out ends the list there.
- **Part names** follow model binding: the parameter or property name, `[FromForm(Name = "...")]`, `[BindProperty(Name = "...")]`, `name.Member` when the model parameter has `[FromForm(Name = "name")]`. Collections of simple values repeat the key; values use the invariant culture. `[FromForm]` simple parameters are sent as form fields next to the files.
- **Forms without files** (`[FromForm] string title`) are sent as `multipart/form-data` too; MVC and minimal APIs bind it like `application/x-www-form-urlencoded`.
- **Limits.** `McpEndpointsOptions.MaxUploadBytes` (default 10 MiB) caps the decoded size of all files in one call. It is checked from the base64 length before anything is decoded, and a larger call fails with a tool error. Invalid base64 or an invalid content type also fails the tool with a message, without calling the endpoint. Base64 travels inside the MCP request, so the MCP endpoint's request size limit and the endpoint's own limits (`FormOptions.MultipartBodyLengthLimit`, `[RequestSizeLimit]`) still apply.
- **File names** reach the endpoint without directory parts or control characters (`../../x.pdf` becomes `x.pdf`). Still treat `IFormFile.FileName` as untrusted, as for any upload.
- **Minimal APIs.** Form-bound handlers validate antiforgery tokens when `UseAntiforgery()` is on; the loopback call has none, so mark API endpoints called by agents with `.DisableAntiforgery()`.
- **Custom invokers** receive a `McpFormBody` as the body of `InvokeToolAsync`; send `await McpFormBody.ToMultipartContentAsync(options, httpContext, ct)` (or `ToMultipartContent(maxUploadBytes)`, which has no resolver). The default interface implementation throws `NotSupportedException` instead of sending it as JSON.

### Files by resource URI (1.8.0+)

A large file costs a lot of the model's context as base64. An agent can name it with `resourceUri` instead, and the server reads it, but only through a resolver the app provides. McpIt never fetches a URI on its own: with no resolver set, a `resourceUri` argument fails with a tool error saying resource URIs are not enabled.

```csharp
builder.Services.AddMcpEndpoints(o => o.FileResolver = async (uri, context, ct) =>
{
    // The resolver is the allow-list: serve only your own scheme, and only to callers allowed to read it.
    if (uri.Scheme != "app" || uri.Host != "files") return null;          // "not found or not allowed"
    var store = context.Services!.GetRequiredService<IFileStore>();
    var user = context.HttpContext?.User;
    var file = await store.FindAsync(uri.AbsolutePath.Trim('/'), user, ct);
    return file is null ? null
        : new McpResolvedFile(file.OpenRead()) { ContentType = file.ContentType, FileName = file.Name, Length = file.Size };
});
```

```json
{ "file": { "fileName": "scan.pdf", "resourceUri": "app://files/7f3c" } }
```

- **Security.** The resolver decides what may be read. Never pass the URI to an `HttpClient` unchecked: an agent could then make your server request internal addresses or cloud metadata endpoints (SSRF). Accept only the schemes and hosts (or ids) you serve, and check the caller (`context.HttpContext.User`) may read that file.
- **Size.** Resolved content counts toward `MaxUploadBytes` with the base64 files of the same call. McpIt reads the stream at most one byte past what is left, then fails the call; a `Length` over the limit fails before anything is read. `context.MaxBytes` tells the resolver what is left. The content goes into the multipart part as is, without a base64 round trip.
- **Name and type.** The agent's `fileName` and `contentType` win; the resolver's `FileName` and `ContentType` fill in when they are empty.
- **Failures.** `null` means "not found or not allowed". An exception reaches the agent as "could not be read from its resourceUri", without its message (which may carry paths or hosts); throw `McpException` to give the agent a specific reason. Each file has `McpEndpointsOptions.FileResolveTimeout` (default 30 s) to be resolved and read; cancelling the MCP request cancels the resolver too. In every failure case the endpoint is not called.
- **MCP resources of this server.** There is no built-in resolver for resources registered with the MCP server (`WithResources`): MCP C# SDK 2.4.1 has no supported way to call the server's own `resources/read` handlers from a tool. Resolve such URIs in your `FileResolver` from the same store the resource handler reads.

---

## Per-parameter descriptions

XML `<param name="...">` doc comments on a `[McpTool]` action are emitted as `[Description]` attributes on the generated tool's input parameters and surfaced in the MCP `inputSchema` description field, so agents see them alongside the type.

```csharp
/// <summary>Gets the full detail of a single order by its id.</summary>
/// <param name="id">The numeric order id to look up.</param>
[HttpGet("{id}")]
[McpTool(Name = "getOrder", Title = "Get Order by ID")]
public ActionResult<Order> GetOrderDetail(int id) { ... }
```

The `<summary>` becomes the tool-level description. Each `<param>` tag becomes the matching parameter description. Both are optional but recommended for agent-facing tools.

---

## Validation-constraint schema

When a `[McpTool]` action or handler declares parameters with DataAnnotations, McpIt copies those constraints onto the generated tool's input parameters. The official MCP SDK surfaces them as JSON Schema keywords (`minimum`, `maximum`, `minLength`, `maxLength`, `pattern`), so the model receives a constrained input schema. No extra configuration is needed: McpIt reads the DataAnnotations already on your action.

Supported attributes: `[Range]`, `[StringLength]`, `[MinLength]`, `[MaxLength]`, `[RegularExpression]`, `[Required]`.

As a belt-and-suspenders measure McpIt also appends a concise human-readable hint to the parameter's `[Description]` (for example, `(range: 1 to 100)`) so agents that read descriptions directly also see the constraint.

```csharp
/// <summary>Searches orders by optional name filter with pagination.</summary>
/// <param name="pageSize">Results per page, 1 to 100.</param>
/// <param name="q">Optional customer name filter, up to 50 chars.</param>
[HttpGet("search")]
[McpTool(Name = "searchOrders")]
public IEnumerable<string> SearchOrders(
    [FromQuery][Range(1, 100)] int pageSize,
    [FromQuery][StringLength(50)] string? q)
{ ... }
```

The model receives:

```json
{
  "inputSchema": {
    "type": "object",
    "properties": {
      "pageSize": { "description": "Results per page, 1 to 100. (range: 1 to 100)", "type": "integer", "minimum": 1, "maximum": 100 },
      "q": { "description": "Optional customer name filter, up to 50 chars. (max length: 50)", "type": ["string", "null"], "maxLength": 50, "default": null }
    },
    "required": ["pageSize"]
  }
}
```

**Optional parameters.** A parameter is listed in `required` only when ASP.NET Core requires it. A parameter with a default value (`int page = 1`, `string countryCode = ""`), a nullable value type (`Guid?`), a nullable reference type (`string?`) and, in a `#nullable disable` context, any reference type (except a `[FromBody]` one) is optional: the generated tool parameter gets the same default (`= null` where there is none), so the agent can leave it out. Route parameters stay required unless the token is `{x?}` or `{x=default}`, and `[Required]` or `[BindRequired]` always makes a parameter required. A null value, or a value equal to the declared default, is left out of the query string, so the endpoint applies its own default.

Attribute-to-schema mapping:

- `[Range(min, max)]`: `minimum` and `maximum`.
- `[StringLength(max)]`: `maxLength`. With `MinimumLength = min` also adds `minLength`.
- `[MinLength(n)]`: `minLength`.
- `[MaxLength(n)]`: `maxLength`.
- `[RegularExpression(pattern)]`: `pattern`.
- `[Required]`: keeps the parameter in `required` and appends `(required)` to the description.

---

## Tool Title

`[McpTool(Title = "Friendly Name")]` sets the MCP tool `title` field that clients may display in their UI instead of the raw tool name. Without a `Title`, McpIt derives one from the method name in title case (a trailing `Async` on a `Task`/`ValueTask`-returning method is dropped); inline-lambda tools get an empty title unless you set one. All generated tools emit `openWorldHint: false`.

```csharp
[McpTool(Name = "getOrder", Title = "Get Order by ID")]
```

---

## OpenTelemetry

McpIt exposes a .NET `ActivitySource` and `Meter`, both named `McpIt`. The runtime has no OpenTelemetry SDK dependency. Subscribe to either signal or both from your host. For a local console exporter, add `OpenTelemetry.Extensions.Hosting` and `OpenTelemetry.Exporter.Console` to the host project.

```csharp
using McpIt;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

// Before builder.Build()
builder.Services.AddOpenTelemetry()
    .WithTracing(t => t.AddSource(McpItTelemetry.SourceName).AddConsoleExporter())
    .WithMetrics(m => m.AddMeter(McpItTelemetry.MeterName).AddConsoleExporter());
```

If your app already uses OpenTelemetry, add the source and meter to its existing providers. They use your configured sampling and export policies. For a runnable example, [SampleApi](samples/SampleApi/README.md) enables console output and samples every McpIt span when `McpItTelemetry__Console=true`.

| Operation | Span | Metrics |
| --- | --- | --- |
| Loopback HTTP dispatch | `mcpit.endpoint.invoke` | `mcpit.endpoint.calls` counter and `mcpit.endpoint.duration` histogram in seconds |
| Tool search | `mcpit.search` | `mcpit.search.calls` counter, `mcpit.search.duration` histogram in seconds and `mcpit.search.matches` histogram of results per successful search |

Both signals include `mcpit.outcome` with values `success`, `canceled` or `error`. Endpoint calls also distinguish `timeout` and `http_error` (non-2xx responses). Endpoint measurements cover HTTP dispatch and response reading. They exclude tool requests rejected before dispatch. The HTTP method and response status, when available, appear as `http.request.method` and `http.response.status_code`. Metrics group custom verbs under `_OTHER`. Search uses `mcpit.search.mode` with values `list_all`, `search_only` or `dynamic`.

McpIt omits search text, headers and bodies from its telemetry. Metrics also omit paths and tool names. Endpoint spans retain `url.path` by default, excluding query strings and fragments. If route values contain sensitive identifiers, set `IncludeTracePath = false` in your existing registration.

```csharp
builder.Services.AddMcpEndpoints(o => o.IncludeTracePath = false);
```

This setting applies only to McpIt spans. Configure ASP.NET Core and HTTP client instrumentation separately.

---

## Native AOT

The `McpIt` runtime library builds with `IsAotCompatible` and with trim and AOT analyzer warnings treated as errors. Full Native-AOT publishing of an app that uses generated tools is **not supported yet**:

- Every generated tool, GET included, calls `IMcpEndpointInvoker.InvokeToolAsync(..., object? body, Type? bodyType, ...)`, which is annotated `[RequiresUnreferencedCode]` and `[RequiresDynamicCode]`. Trim or AOT analysis of your app therefore reports IL2026/IL3050 for generated tools.
- `AddControllers()` (MVC) is not AOT-compatible, and the SDK's `WithToolsFromAssembly()` discovers tools with reflection.

What you can do today is keep request-body serialization off the reflection path. By default, when a generated tool sends a `[FromBody]` payload, McpIt serializes it with reflective `System.Text.Json`. Supply a `JsonSerializerContext` via `SerializerOptions` instead:

```csharp
// In Program.cs:
builder.Services.AddMcpEndpoints(o =>
{
    // Start from JsonSerializerDefaults.Web to keep the camelCase names the tool schema shows.
    o.SerializerOptions = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = SampleJsonContext.Default
    };
});

// Declare the context once with one [JsonSerializable] line per [FromBody] type:
[JsonSerializable(typeof(AddNoteRequest))]
internal partial class SampleJsonContext : JsonSerializerContext { }
```

When `SerializerOptions` is set, the loopback request-body path calls `GetTypeInfo(bodyType)` instead of reflective `JsonSerializer.Serialize`. Omitting `SerializerOptions` falls back to reflective serialization (the zero-config default) with `JsonSerializerDefaults.Web`, so bodies are sent in camelCase, the names the tool's input schema shows. Options you supply are used as they are: start from `JsonSerializerDefaults.Web` (as above) to keep camelCase, or set your own naming policy. `SerializerOptions` is also the way to change body naming or converters when AOT is not a concern.

File uploads and `[FromForm]` arguments are not serialized: the generated tool builds a `McpFormBody` from the arguments and the invoker sends it as `multipart/form-data` without reflection, so those types need no `[JsonSerializable]` entry.

A `TypeInfoResolver` is optional. `o.SerializerOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web) { ... }` without one serializes bodies with reflection-based metadata and your settings, as `JsonSerializer` does. A source-generated context is required only where reflection-based serialization is disabled (Native AOT, `JsonSerializerIsReflectionEnabledByDefault=false`); there `AddMcpEndpoints` throws at startup if the resolver is missing.

---

## Tool-manifest integrity hash

At compile time, `McpManifestGenerator` emits a class `McpIt.Generated.McpItManifest` with three members:

- `AggregateHash` (`const string`): SHA-256 fingerprint over every manifest tool's name, description, verb, route and parameter names and types, sorted by name for stability.
- `Json` (`const string`): the full manifest as a compile-time JSON string: `{"aggregateHash":"...","tools":[{"name":"...","verb":"GET","route":"orders/{id}","hash":"...","parameterCount":N}]}`.
- `ToolNames` (`static readonly string[]`): alphabetically sorted names of the tools in the manifest (controller actions and named minimal-API handler methods; inline-lambda tools are not included).

Serve the manifest at runtime with one call in `Program.cs`:

```csharp
// Default path: GET /mcp/manifest
app.MapMcpManifest(McpIt.Generated.McpItManifest.Json);

// Custom path:
app.MapMcpManifest(McpIt.Generated.McpItManifest.Json, "/api/tool-manifest");
```

`MapMcpManifest` maps a GET endpoint that writes the constant string directly with no runtime serialization. The method is an extension on `IEndpointRouteBuilder` from the `McpIt` namespace.

**Use case: CI drift detection.** Store `McpIt.Generated.McpItManifest.AggregateHash` as a reference value in your CI pipeline. On each deploy, fetch `GET /mcp/manifest` and compare `aggregateHash`. A mismatch means a manifest tool was added, removed or renamed, or its description, verb, route or parameter names and types changed since the reference was captured.

**Fingerprint scope.** Covered: tool name (with class-level `NamePrefix` and API-version suffix applied), tool description, HTTP verb, combined route (class `[Route]` plus the method's verb-route argument), and each parameter's name and type. Not covered: parameter descriptions, `Title`, safety annotations, `RequiredScope`, validation constraints and output shaping, so the hash is a drift check, not a complete defense against tool poisoning. Other limits:

- Inline-lambda tools are left out of the manifest entirely.
- Named minimal-API handler methods get an empty verb and route, because those come from the `MapGet`/`MapPost` call rather than from attributes.
- API-versioned routes are stored as the raw template (for example `v{version:apiVersion}/account/info`), not the resolved path.

---

## Help agents find the right tool (1.5.0)

Agents pick tools by reading names and descriptions. When an API exposes many tools, or a user's wording differs from your endpoint names, the agent can miss the right one. 1.5.0 adds discovery metadata and an offline search tool.

**Tag tools with a category, keywords and a priority:**

```csharp
/// <summary>Creates a new order for the current customer.</summary>
[HttpPost]
[McpTool(Name = "createOrder", AllowDestructive = true,
         Category = "orders",
         Keywords = new[] { "purchase", "checkout", "buy" },
         Priority = 10)]
public ActionResult<Order> CreateOrder(CreateOrderRequest request) { ... }
```

`Category` on a controller class acts as a default for its actions. `Keywords` are synonyms the agent might use. `Priority` breaks ties when several tools match equally well (negative values demote a tool).

**Generated catalog.** The generator emits `McpIt.Generated.McpItToolCatalog.Tools`, a build-time list describing every `[McpTool]` endpoint (name, title, description, verb, route, category, keywords, priority, parameters, read-only and destructive flags). No reflection is involved. The class is `internal` and emitted once per assembly that has tools, so the snippets below work when the `[McpTool]` endpoints are in the same project as `Program.cs`. For tools in a class library, expose the list from that library (for example `public static IReadOnlyList<McpToolDescriptor> McpTools => McpItToolCatalog.Tools;`) and pass that in.

**`search_tools` meta-tool.** Register it on the MCP server builder and agents can ask for the tools relevant to a task instead of reading the whole list. Ranking is offline (BM25 over the catalog), so there are no model or network calls:

```csharp
using McpIt.Generated;

builder.Services.AddMcpServer()
    .WithHttpTransport(o => o.Stateless = true)
    .WithToolsFromAssembly()
    .WithToolSearch(McpItToolCatalog.Tools);
```

A tool without a description is ranked on words taken from its HTTP verb, route segments and parameter names (`reservationNumber` counts as "reservation" and "number"; DELETE adds "delete" and "remove"). That text is used for ranking only and never shown to clients. Matching stays lexical: add `Keywords` for true synonyms such as "booking" for a reservations endpoint.

**Search-only mode for large APIs (1.7.0+).** By default `tools/list` still returns every tool, so `search_tools` saves no tokens: ~150 tools can cost ~45k tokens before the first call. In search-only mode `tools/list` returns only `search_tools`, the tools you pin, and any tool that is not in the catalog (hand-written tools, for example). Each `search_tools` result then carries the tool's full `inputSchema`, and `tools/call` keeps accepting every tool by name:

```csharp
builder.Services.AddMcpServer()
    .WithHttpTransport(o => o.Stateless = true)
    .WithToolsFromAssembly()
    .WithToolSearch(McpItToolCatalog.Tools, o =>
    {
        o.Mode = ToolSearchMode.SearchOnly;
        o.AlwaysListed.Add("getProfile");   // catalog tools the agent needs on every task
        o.EnableCallTool = true;            // optional call_tool(name, arguments) meta-tool
    });
```

| Option | Default | Effect |
|---|---|---|
| `Mode` | `ListAll` | `SearchOnly` hides the catalog tools from `tools/list` and adds `inputSchema` to search results. `Dynamic` (1.8.0+) does the same and adds found tools to the session's list (below). |
| `AlwaysListed` | empty | Catalog tool names kept in `tools/list` in `SearchOnly` and `Dynamic` mode. A name that is not in the catalog throws at startup. |
| `EnableCallTool` | `false` | Adds `call_tool(name, arguments)` for clients that only call tools they saw in `tools/list`. |
| `CallToolName` | `call_tool` | Renames that meta-tool. |
| `MaxDiscoveredTools` | `20` | `Dynamic` mode only: found tools kept per session (1 to 500); the least recently found leaves first. |

`call_tool` does not invoke the target itself: a request filter placed first in the server's `tools/call` pipeline rewrites the request into a call of the named tool, so your other request filters, `RequiredScope` gates, tracing and logging see the real tool. Hiding uses a `tools/list` request filter too; hidden tools stay registered.

**Pin a tool on the endpoint (1.8.0+).** Instead of listing names in `o.AlwaysListed`, mark the endpoint. The pin then follows a rename, and a controller class can pin all its tools:

```csharp
[HttpGet("me")]
[McpTool(AlwaysListed = true)]
public ActionResult<Profile> GetProfile() { ... }
```

The generator writes it into `McpItToolCatalog` (`McpToolDescriptor.AlwaysListed`) and `WithToolSearch` pins those tools in addition to `o.AlwaysListed`. On a controller class it is a default that an action's explicit `AlwaysListed = false` overrides. It has no effect in `ListAll` mode and is not part of the manifest hash.

**Dynamic mode: found tools join the session's list (1.8.0+).** In search-only mode a found tool never appears in `tools/list`, so clients that only call listed tools must go through `call_tool`, which hides the tool's own schema and annotations. `ToolSearchMode.Dynamic` starts with the same small list; after each `search_tools` call the tools it found are added to that session's `tools/list` and the server sends the session `notifications/tools/list_changed`, so the client refreshes its list and shows the real tools:

```csharp
builder.Services.AddMcpServer()
    .WithHttpTransport(o => o.Stateless = false) // Dynamic needs sessions; SDK 2.x defaults to stateless
    .WithToolsFromAssembly()
    .WithToolSearch(McpItToolCatalog.Tools, o =>
    {
        o.Mode = ToolSearchMode.Dynamic;
        o.MaxDiscoveredTools = 20;          // per session; least recently found leaves first
    });
```

- Each session has its own set: one client's searches never change another client's list. A search that only finds tools already in the set sends no notification.
- The set lives in memory, keyed by the MCP session id, and only live sessions are tracked: McpIt wraps `HttpServerTransportOptions.RunSessionHandler` (calling your own handler if you set one) to register a session when it starts and drop it when it ends (deleted by the client, idle timeout, shutdown). A search from a session that already ended, or with an id that was never started, changes nothing. Transports without a session id, such as stdio, are one session per process, registered on first use.
- At most 10,000 sessions are tracked at once (the SDK's default `MaxIdleSessionCount`). Past that, a new session gets the plain search-only list; live sessions are never evicted to make room.
- It needs stateful sessions. With `WithHttpTransport(o => o.Stateless = true)` the server fails at startup (an `OptionsValidationException` from `MapMcp` or host start) that names the conflict. Use `SearchOnly` for stateless servers. With several server instances behind a load balancer, keep a session on one instance; the found-tool set is not shared between instances.
- The server advertises the `tools.listChanged` capability. Only hidden catalog tools that are registered on the server can join the list, and calls still go through the normal `tools/call` pipeline and filters.
- Clients that ignore `list_changed` behave as in search-only mode: they can still call any found tool by name or through `call_tool`.

**Discovery documents.** Let agents and crawlers find your MCP server before they connect. `MapMcpDiscovery` builds three documents once at startup from the same catalog:

```csharp
app.MapMcpDiscovery(McpItToolCatalog.Tools, o =>
{
    o.ServerName = "com.example/orders";            // reverse-DNS name, required
    o.ServerTitle = "Orders API";
    o.Description = "Look up and cancel customer orders.";
    o.PublicBaseUrl = new Uri("https://api.example.com/");
});
```

| Path | Content |
|---|---|
| `/llms.txt` | Markdown index of every tool, grouped by `Category`, flagged read-only or destructive |
| `/mcp/server-card` | MCP Server Card (`application/mcp-server-card+json`), following the draft SEP-2127 shape |
| `/.well-known/ai-catalog.json` | Domain-level pointer to the server card |

`ServerName` is required while the Server Card is enabled (the default); without it, `MapMcpDiscovery` throws at startup. The Server Card spec is still a draft, so its shape may change. Absolute URLs come only from `PublicBaseUrl`, never from the client-controlled `Host` header. The call returns a route group, so `.RequireAuthorization()` protects all three documents.

**Description-quality diagnostics.** Two new Info-level build diagnostics nudge you toward descriptions agents can act on: `MCPGEN004` when a tool description has fewer than four words or only repeats the tool's name or title, and `MCPGEN005` when a tool parameter has no description.


---

## FAQ

**How do I expose my existing ASP.NET Core Web API as MCP tools?**
Install `McpIt`, add `AddMcpServer().WithHttpTransport().WithToolsFromAssembly()`, `AddMcpEndpoints()` and `app.MapMcp("/mcp")` to `Program.cs`, then put `[McpTool]` on each controller action or minimal-API handler you want agents to call. See the [30-second example](#30-second-example).

**Is McpIt an MCP server?**
No. McpIt is a library. Your ASP.NET Core app becomes the MCP server, using the official `ModelContextProtocol.AspNetCore` SDK (a transitive dependency) for the protocol and transport. McpIt generates the tool classes that server exposes.

**Does McpIt need an OpenAPI / Swagger document?**
No. It reads your C# code at compile time (attributes, routes, parameters, DataAnnotations, XML doc comments).

**Are all my endpoints exposed?**
No. Exposure is opt-in: only endpoints marked `[McpTool]` become tools. POST, PUT, PATCH and DELETE endpoints raise build warning `MCPGEN002` until you acknowledge them with `AllowDestructive = true`. A POST that only reads takes `ReadOnly = true` instead.

**Does it support Native AOT?**
Not fully yet. The runtime library passes the trim and AOT analyzers, but generated tools call an invoker overload marked `[RequiresUnreferencedCode]`/`[RequiresDynamicCode]`, and MVC itself is not AOT-compatible. See [Native AOT](#native-aot).

**Which .NET versions and MCP clients are supported?**
.NET 8, 9 and 10. Any client that speaks MCP over Streamable HTTP, for example Claude Code, VS Code with GitHub Copilot, and Cursor.

More questions (authentication, minimal APIs, output size, versioning): [docs/faq.md](https://github.com/tmatiashvili/McpIt/blob/main/docs/faq.md). Comparison with alternatives: [docs/comparison.md](https://github.com/tmatiashvili/McpIt/blob/main/docs/comparison.md).

---

## Compatibility

- **Targets .NET 8, 9, and 10.** Builds with the .NET 8 SDK and newer (the source generator loads on the .NET 8/9/10 SDK build hosts).
- **Built on the official MCP SDK.** McpIt layers on `ModelContextProtocol.AspNetCore` 2.4.1. It generates the tool classes; the official SDK serves them over the MCP transport you configure (`AddMcpServer().WithHttpTransport(...)`).
- **Native AOT.** The runtime library passes the trim and AOT analyzers; full Native-AOT publishing of generated tools is not supported yet. See [Native AOT](#native-aot).

---

## Links

- NuGet: [`McpIt`](https://www.nuget.org/packages/McpIt) · [`McpIt.Abstractions`](https://www.nuget.org/packages/McpIt.Abstractions) · [`McpIt.TokenReport.Tool`](https://www.nuget.org/packages/McpIt.TokenReport.Tool)
- Repository: [github.com/tmatiashvili/McpIt](https://github.com/tmatiashvili/McpIt)
- Docs: [FAQ](https://github.com/tmatiashvili/McpIt/blob/main/docs/faq.md) · [Comparison with alternatives](https://github.com/tmatiashvili/McpIt/blob/main/docs/comparison.md) · [`llms.txt`](https://github.com/tmatiashvili/McpIt/blob/main/llms.txt) · [`llms-full.txt`](https://github.com/tmatiashvili/McpIt/blob/main/llms-full.txt) · [Changelog](https://github.com/tmatiashvili/McpIt/blob/main/CHANGELOG.md)
- Official MCP C# SDK: [`ModelContextProtocol`](https://www.nuget.org/packages/ModelContextProtocol) · [modelcontextprotocol/csharp-sdk](https://github.com/modelcontextprotocol/csharp-sdk)

## License

[MIT](LICENSE). Free for personal and commercial use, no warranty. Keep the copyright and license notice.
