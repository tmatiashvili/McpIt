# Troubleshooting McpIt

## Build diagnostics

| Id | Meaning | Fix |
|---|---|---|
| `MCPGEN001` | Tool has no description. | Add a `<summary>` and enable `<GenerateDocumentationFile>true</GenerateDocumentationFile>`. For lambdas, use `[Description]`. |
| `MCPGEN002` | Destructive verb (POST/PUT/PATCH/DELETE) exposed without acknowledgement. | If the endpoint only reads (a POST search, quote, preview), set `ReadOnly = true` (1.9.0+); if it only adds (creates a draft), `Destructive = false`. Otherwise confirm with the user, then `[McpTool(AllowDestructive = true)]`; or remove `[McpTool]`. |
| `MCPGEN003` | Route has `{version:apiVersion}` but no version could be resolved. | Add `[ApiVersion]` on the controller or `[MapToApiVersion]` / `[ApiVersion]` on the action. |
| `MCPGEN004` (info, 1.5.0+) | Description is under four words or only repeats the name/title. | Describe what the tool does and when to use it. |
| `MCPGEN005` (info, 1.5.0+) | A parameter has no description. | Add `<param name="...">`. |
| `MCPGEN006` | `[McpToolBody]` on an action that already has a body parameter; the attribute is ignored. | Remove `[McpToolBody]` or the `[FromBody]`/complex parameter. |
| `MCPGEN007` (info) | A POST/PUT/PATCH tool sends no request body. Not reported for a minimal-API handler that cannot read the body (no `HttpContext`/`HttpRequest`/`Stream`/`PipeReader`/`IHttpContextAccessor` parameter) or for an `IFormCollection` reader (#33). | If the action reads `Request.Body` itself, add `[McpToolBody(typeof(T))]`; otherwise ignore. An `IFormCollection` action gets nothing from `[McpToolBody]`: bind a `[FromForm]` model instead. |
| `MCPGEN008` (info) | A GET/DELETE tool sends a parameter as a JSON body because the endpoint infers the body for it: an unattributed collection or object on an `[ApiController]` action (proxies and clients often drop a GET body), or `List<T>`/an object on a minimal-API GET/DELETE handler (ASP.NET Core rejects it when it builds the endpoint, unless the type is a registered DI service). | Add `[FromQuery]` to send it in the query string, or `[FromBody]` to keep the body. If it is a DI service, add `[FromServices]`. |
| `MCPGEN009` (error, 1.9.0+) | One `[McpTool]` sets `ReadOnly = true` together with `AllowDestructive = true` or `Destructive = true`. | Keep one: `ReadOnly = true` for a read, `AllowDestructive = true` for a destructive write. A class-level `AllowDestructive = true` with an action-level `ReadOnly = true` is fine. |

Enabling `GenerateDocumentationFile` can surface CS1591 warnings for public members without XML
docs. If the project treats warnings as errors, add `<NoWarn>$(NoWarn);CS1591</NoWarn>` rather
than skipping the docs.

## A POST search or calculation is labelled destructive

Safety hints come from the HTTP verb, so every POST tool is `destructiveHint: true` and clients
that trust the hint block or prompt on it. Since 1.9.0, mark a POST that only reads with
`[McpTool(ReadOnly = true)]` (read-only, not destructive, idempotent; no `MCPGEN002`) and drop its
`AllowDestructive = true`, or the build fails with `MCPGEN009`. For a write that only adds, use
`Destructive = false`. On a controller full of POST reads, put `ReadOnly = true` on the class and
`Destructive = true, AllowDestructive = true` on the real writes (an action's explicit value wins).

## Tools do not appear in `tools/list`

- `.WithToolsFromAssembly()` is missing, or the `[McpTool]` endpoints are in another assembly.
  Use `.WithToolsFromAssembly(typeof(SomeTypeInThatAssembly).Assembly)`.
- `AddMcpEndpoints()` is missing (tools fail at call time instead).
- `app.MapMcp("/mcp")` is missing, or the client points at the wrong port or path.
- The project did not rebuild. Inspect generated code with
  `<EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>` and look under
  `obj/**/generated/McpIt.Generator/`.
- `[McpTool]` on the controller class alone exposes nothing; it must be on each action.
- A minimal-API route that is not a string literal (a constant, variable or interpolated
  string) in `MapGet`/`MapPost`/etc. is skipped without a warning. Use a literal route.

## Tool call returns 401 / 403, or a "forbidden" result

A 401 or 403 from the endpoint means the loopback call is unauthenticated. See
`auth-and-security.md`. A tool result of `{"error":"forbidden",...}` comes from the
`RequiredScope` gate, before the endpoint is called: the caller's token lacks the scope, or
JwtBearer claim mapping renamed `scp` (`MapInboundClaims = false`).

## Tool call returns 404

- The loopback URL contains `%5Bcontroller%5D` (a `[controller]`/`[action]`/`[area]` route
  token). McpIt 1.5.0 and earlier did not expand these; upgrade to 1.5.1+.
- Versioned route without a resolvable version (also `MCPGEN003`).
- A `MapGroup` prefix the generator could not resolve (not a string literal), so the loopback
  path is missing it. Use literals in `MapGroup` too.
- `BaseAddress` points at the wrong host or path base. With `UsePathBase`, include the base.

## Endpoint gets an empty collection, default object properties, 400 or 415

McpIt sends a parameter without a binding attribute where that kind of endpoint binds it (#32):

| Unattributed parameter | `[ApiController]` | Controller without `[ApiController]` | Minimal API GET/DELETE | Minimal API POST/PUT/PATCH |
|---|---|---|---|---|
| `int[]`, `string[]`, `Guid[]` | JSON body | query, repeated keys | query | JSON body |
| `List<T>`, `IEnumerable<T>` | JSON body | query | `List<T>` fails at startup; `IEnumerable<T>` comes from DI (not a tool argument) | `List<T>` JSON body; `IEnumerable<T>` from DI |
| `TryParse` / `IParsable<T>` / `[TypeConverter]` type, `StringValues` | query | query | query (arrays too) | query (arrays: body) |
| object | JSON body | query pairs (`Name=x&Page=3`) | fails at startup | JSON body |

- McpIt 1.8.0 and earlier sent arrays to the query and `List<T>`/objects to the body everywhere:
  an `[ApiController]` `int[]` got 415, a minimal-API POST array got 400 or `null`, and a plain
  controller's `List<T>` or object got an empty list or default properties. Upgrade, or put
  `[FromQuery]`/`[FromBody]` on the parameter.
- An `IEnumerable<T>` controller parameter was missing from the tool's input schema (the MCP SDK
  resolved it from DI) before #32; the tool now takes a `T[]`.
- A service parameter (`IOptions<T>`, `ILogger<T>`, an interface you registered, `[FromServices]`)
  or `HttpContext`/`ClaimsPrincipal` showed up in the loopback URL as its type name (1.8.0) or
  replaced the JSON body. Since #32 such parameters are left out of the tool. A concrete service
  class without `[FromServices]` still looks like a model: add `[FromServices]`.
- A flattened object sent `Items.Capacity=...` for a `List<Item>` member before #32; collections
  of objects inside flattened objects are now skipped (MVC wants `Items[0].Name` keys).
- `[ApiController]` is detected on the class, a base class or the assembly. Options the generator
  cannot see (`SuppressInferBindingSourcesForParameters`, custom conventions) are not followed:
  put the binding attribute on the parameter.

## Strongly-typed ids and other parsed values get 400 "The value '...' is not valid"

Before #33 a type bound from one string (a static `TryParse`, `IParsable<T>`, a `[TypeConverter]`)
had its declared object schema and was sent with `ToString()`: `record OrderId(int Value)` went out
as `id=OrderId { Value = 5 }`. It is now a `string` argument sent verbatim; the agent passes `"5"`.
Check that the tool's schema shows `string` (rebuild after upgrading).

- `TryParse` inherited from a base class counts. A `TryParse(string, out Base)` on the base also
  makes ASP.NET Core treat a derived type as one string, but the base instance it returns cannot
  bind to the derived parameter: the action gets `null` (MVC: 400 "field is required" with
  `[ApiController]`), whatever McpIt sends. Declare `TryParse` with `out Derived`, or use a generic
  base (`static bool TryParse(string? s, out T result)` on `IdBase<T>`).
- An instance `TryParse`, or one with other parameters, is not a parser for ASP.NET Core; the
  type is then bound as an object.

## A parameter is missing from the tool's schema

- A minimal-API parameter whose type has a static `BindAsync(HttpContext[, ParameterInfo])` (or
  implements `IBindableFromHttpContext<T>`) binds itself from the request, ahead of any
  `TryParse`. McpIt cannot know which headers, query keys or body it reads, so the parameter is
  not a tool argument and nothing is sent for it: `BindAsync` sees the loopback request (with the
  headers McpIt forwards). To let the agent supply the value, take it as a separate query or route
  parameter, or put `[FromQuery]` on the parameter so ASP.NET Core uses its `TryParse` and the tool
  takes a string.

- An unattributed interface parameter is taken for a DI service and left out. One bound by a
  global `IModelBinderProvider` (registered in `MvcOptions.ModelBinderProviders`) cannot be told
  apart at compile time: put `[ModelBinder(typeof(YourBinder))]` on the parameter, and the tool
  takes it as a string sent as the query value the binder reads by its model name.
- On a minimal-API GET/DELETE handler a concrete class with no settable properties is taken for a
  DI service (ASP.NET Core would refuse to start with any other class there). On other verbs and on
  controllers a concrete service class needs `[FromServices]`.

## Startup throws about BaseAddress

`ForwardAuthorization` or `ForwardedHeaders` is set without `BaseAddress`. This is intentional;
set `BaseAddress` to the app's trusted URL.

## An upload tool fails

- "not valid base64": the agent sent the file's text, a URL or a truncated string in
  `contentBase64`. It must send the bytes base64-encoded (a `data:...;base64,` URL also works).
- "larger than the N bytes": raise `McpEndpointsOptions.MaxUploadBytes` (default 10 MiB) if
  larger files are expected; the endpoint's `[RequestSizeLimit]` / `FormOptions` limits apply too.
- A minimal-API form handler answers 400 or throws about antiforgery: add `.DisableAntiforgery()`
  to it; the loopback call carries no antiforgery token.
- `NotSupportedException` about `McpFormBody`: a custom `IMcpEndpointInvoker` must send
  `McpFormBody.ToMultipartContentAsync(options, httpContext, ct)` (or `ToMultipartContent(...)`)
  for upload tools.
- "does not accept resource URIs": the agent sent `resourceUri` but
  `McpEndpointsOptions.FileResolver` is not set (1.8.0+). Set one, or have the agent send
  `contentBase64`. "not found or is not allowed": the resolver returned `null`.
- An item of a `List<Item>` form member is missing in the endpoint: MVC stops at the first index
  with no values, so an item with every member left out ends the list.

## Rate limits, IP rules or logs see every MCP caller as 127.0.0.1

The tool's loopback call comes from the app itself. Set `ForwardClientAddress = true` (1.6.1+)
and add `app.UseForwardedHeaders()` with `ForwardedHeaders = ForwardedHeaders.XForwardedFor`
early in the pipeline. See [auth-and-security.md](auth-and-security.md).

## Responses are huge or the agent gets lost

- Add `[McpToolOutput(Fields = ..., MaxItems = ..., MaxLength = ...)]`.
- Run `mcp-token-report http://localhost:<port>/mcp` to find the costliest tools.
- Reduce the tool count, sharpen descriptions, and on 1.5.0+ add `Keywords` and `WithToolSearch`.

## Native AOT

Not supported for apps with generated tools yet: generated tools call an invoker marked
`[RequiresUnreferencedCode]`/`[RequiresDynamicCode]` (IL2026/IL3050), and MVC is not AOT-
compatible. A `JsonSerializerContext` via `AddMcpEndpoints(o => o.SerializerOptions = ...)` keeps
request-body serialization off the reflection path. Start the options from
`new JsonSerializerOptions(JsonSerializerDefaults.Web)` so bodies keep camelCase names.

| Symptom | Cause | Fix |
|---|---|---|
| Endpoint gets PascalCase body properties (McpIt 1.6.1 and earlier) | Bodies used bare STJ defaults | Upgrade (bodies use `JsonSerializerDefaults.Web` when `SerializerOptions` is unset) or set `SerializerOptions` from `JsonSerializerDefaults.Web` |
| `NotSupportedException: JsonTypeInfo metadata ... TypeInfoResolver of type '<null>'` (1.6.1 and earlier) | `SerializerOptions` set without a `TypeInfoResolver` | Upgrade (falls back to reflection) or set `TypeInfoResolver` |
| `AddMcpEndpoints` throws "reflection-based JSON serialization is disabled" | Native AOT app, `SerializerOptions` without a resolver | Set `TypeInfoResolver` to a `JsonSerializerContext` listing every body type |
