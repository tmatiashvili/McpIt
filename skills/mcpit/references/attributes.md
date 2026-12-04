# McpIt attribute reference

## `[McpTool]`

On a controller action, a named minimal-API handler method, or an inline lambda. On a controller
class it only sets defaults (`NamePrefix`, `Category`, `StructuredOutput`, `TimeoutSeconds`, `AlwaysListed`) for that class's annotated actions and
exposes nothing by itself. `ReadOnly`, `Destructive`, `Idempotent` and `OpenWorld` on the class
are defaults too; an action's explicit value wins.

| Property | Purpose |
|---|---|
| `Name` | Tool name. Default: camelCase method name, minus a trailing `Async` on `Task`/`ValueTask` returns (kept if that would collide with another tool). Inline lambdas default to `{verb}_{route}`, e.g. `get_ping_name`. An explicit name disables the API-version suffix. |
| `Title` | Display title clients may show. Default: method name in title case, `Async` suffix dropped as for `Name` (empty for lambdas). |
| `AllowDestructive` | Required acknowledgement for POST/PUT/PATCH/DELETE; otherwise `MCPGEN002`. A timed-out or retried call can still commit, so make slow writes idempotent and set `McpEndpointsOptions.Timeout` above their duration. |
| `ReadOnly` | 1.9.0+. `true`: `readOnlyHint: true`, `destructiveHint: false`, `idempotentHint: true` unless `Idempotent` is set; no `MCPGEN002`. For POST reads: searches, calculations, previews, lookups by a list of ids. Not with `AllowDestructive = true` or `Destructive = true` on the same attribute (`MCPGEN009`). |
| `Destructive` | 1.9.0+. `false`: a write that only adds (creating a draft); not destructive, no `MCPGEN002` (a write verb stays not read-only, a GET stays read-only). `true`: destructive and not read-only whatever the verb; needs `AllowDestructive`. |
| `Idempotent` | 1.9.0+. Sets `idempotentHint`. |
| `OpenWorld` | 1.9.0+. Sets `openWorldHint` (default `false`). |
| `RequiredScope` | OAuth scope the caller must have, checked before the loopback call. |
| `NamePrefix` | Class-level prefix applied to the names of its actions' tools. |
| `Category` | 1.5.0+. Grouping for search and discovery. Class-level value is the default. |
| `Keywords` | 1.5.0+. Synonyms an agent or user might use, e.g. `new[] { "purchase", "checkout" }`. |
| `Priority` | 1.5.0+. Tie-break in `search_tools` ranking. Negative values demote. |
| `StructuredOutput` | 1.7.0+. Default `true`: a typed result lists `outputSchema` and returns `structuredContent` (see below). Set `false` for endpoints whose answers vary in shape. Class-level value is the default. |
| `TimeoutSeconds` | 1.8.0+. Time limit for this tool's loopback call; `0` (default) or negative = only `McpEndpointsOptions.Timeout`. That option stays the upper bound, so raise it (or set `Timeout.InfiniteTimeSpan`) for values above 100 s. On timeout the agent gets an error naming the limit; the endpoint may still complete. Class-level value is the default. Not in the manifest hash. |
| `AlwaysListed` | 1.8.0+. Keeps the tool in `tools/list` when `WithToolSearch` hides the catalog (search-only mode). Same as `o.AlwaysListed.Add(name)`, but follows renames. No effect in list-all mode; not part of the manifest hash. Class-level value is the default; an action's explicit value wins. |

### Output schema and structured content (1.7.0+)

The tool lists the endpoint's success type `T` as its `outputSchema` and returns a 2xx JSON
answer as `structuredContent` next to the text block, when `T` comes from:

- the return type: `T`, `Task<T>`, `ValueTask<T>`, `ActionResult<T>`, minimal-API `Ok<T>`,
  `Created<T>`, `Accepted<T>`, or `Results<...>` with exactly one typed 2xx result;
- for `IActionResult` / `ActionResult` / `IResult`: `[ProducesResponseType(typeof(T), 2xx)]`,
  `[ProducesResponseType<T>(2xx)]` or `[Produces(typeof(T))]` on the action or controller.

`T` must be an object (your class, record or struct) or a collection; a collection is listed and
returned as `{"result": [...]}`. No schema for strings, primitives, dates, `byte[]`, streams, file
results, dictionaries, `object`, `JsonElement`, abstract or `[JsonConverter]`/`[JsonPolymorphic]`
types, or when `[McpToolOutput]` shaping is set. Errors, binary, non-JSON and wrong-kind answers
carry no `structuredContent`.

### Safety hints from HTTP verbs

| Verb | readOnly | destructive | idempotent |
|---|---|---|---|
| GET, HEAD | yes | no | yes |
| POST, PATCH | no | yes | no |
| PUT, DELETE | no | yes | yes |

`openWorldHint` is `false` unless `OpenWorld` is set. Only the hint properties you set override the
verb (1.9.0+):

```csharp
[HttpPost("search")]
[McpTool(ReadOnly = true)]        // readOnly, not destructive, idempotent; no MCPGEN002
public Task<SearchResponse> Search(SearchRequest request) => ...;

[HttpPost("drafts")]
[McpTool(Destructive = false)]    // adds only: not destructive, not read-only; no MCPGEN002
public Task<Draft> CreateDraft(DraftRequest request) => ...;
```

The final hints go into `McpItToolCatalog` (`ReadOnly`/`Destructive`), `search_tools` results,
`/llms.txt` and the server card. They are not part of the manifest hash.

### Descriptions

- `<summary>` becomes the tool description; `<param name="x">` becomes the parameter description.
- Requires `<GenerateDocumentationFile>true</GenerateDocumentationFile>` in the project file.
- Inline lambdas have no XML docs; use `[Description("...")]` (System.ComponentModel) on the lambda.

### Validation constraints

DataAnnotations on parameters become JSON Schema constraints in the tool's input schema:

| Attribute | Schema |
|---|---|
| `[Range(min, max)]` | `minimum`, `maximum` |
| `[StringLength(max, MinimumLength = n)]` | `maxLength`, `minLength` |
| `[MinLength(n)]` / `[MaxLength(n)]` | `minLength` / `maxLength` |
| `[RegularExpression(p)]` | `pattern` |
| `[Required]` | stays in `required`; `(required)` appended to the description |

Optional parameters: a parameter with a default value, a nullable value or reference type, or a
reference type in a `#nullable disable` context (not `[FromBody]`) keeps its default (or gets
`= null`) on the tool, so it is not in `required` and the agent can omit it. Route parameters
stay required unless the token is `{x?}` or `{x=default}`; `[Required]`/`[BindRequired]` always
keep a parameter required. Null values and values equal to the default are left out of the
query string.

### Where parameters are sent

`[FromRoute]` (or a route-template name), `[FromQuery]`, `[FromBody]`, `[FromForm]` and
`[AsParameters]` decide on their own. Simple values without an attribute are query values.
Collections and objects without an attribute follow the endpoint kind (#32):

- `[ApiController]` (class, base class or assembly): `T[]`, `List<T>`, `IEnumerable<T>` and objects
  are the JSON body, on every verb.
- Controller without `[ApiController]`: collections of simple values are repeated query keys;
  an object's properties are flattened into query pairs, like a `[FromQuery]` object.
- Minimal API: arrays of simple values are query values on GET/DELETE and the JSON body on
  POST/PUT/PATCH; `List<T>` and objects are the body (a GET/DELETE handler with one fails at startup);
  `IEnumerable<T>` comes from DI and is not a tool argument.
- Every kind: types bound from one string (a static `TryParse`, a `[TypeConverter]` on
  controllers, `StringValues`) are query values.

Types the endpoint parses from one string itself (#33) are `string` arguments (`string[]` for a
collection) wherever they go to the route, the query or a form field: a static
`TryParse(string, out T)` / `TryParse(string, IFormatProvider, out T)`, declared or inherited from
a base class, `IParsable<T>`/`ISpanParsable<T>` (explicit implementations too), and on controllers
a `[TypeConverter]`. The agent passes the text form (`"5"` for `record OrderId(int Value)`) and it
is sent unchanged, so `ToString()` does not matter. Such members of a `[FromQuery]`/`[AsParameters]`
object (or a plain-controller object) make the tool take a generated mirror of the object with
string members, and so do `[FromForm]` model members (nested `Inner.Ref` and item `Rows[0].Rid`
fields too). A minimal-API type with a static `BindAsync` binds itself and is not a tool argument
(`[FromQuery]` makes ASP.NET Core use its `TryParse` instead). An interface parameter with `[ModelBinder(typeof(MyBinder))]` on a controller is a
`string` sent as the query value named by the parameter (or `[ModelBinder(Name = "...")]`). A value
sent as the JSON body keeps its declared type.

DI and HTTP-context parameters (`CancellationToken`, `[FromServices]`, `[FromKeyedServices]`,
`HttpContext`, `HttpRequest`, `HttpResponse`, `ClaimsPrincipal`, `Stream`, `PipeReader`,
`IFormCollection`, non-collection interfaces such as `IOptions<T>` and `ILogger<T>`) are not tool
arguments; nothing is sent for them. On a minimal-API GET/DELETE handler a concrete class with no
settable properties is taken for a DI service too (#33); elsewhere add `[FromServices]`. An
explicit `[FromBody]` is always the body that is sent, also next to a plain controller's collection
of objects.

A GET/DELETE tool that sends an inferred body reports `MCPGEN008` (Info): add `[FromQuery]`, or
`[FromBody]` to keep the body.

## `[McpToolOutput]`

Shapes the endpoint's JSON response before it reaches the model. Order: project, cap, truncate.
Malformed JSON passes through untouched.

| Property | Purpose |
|---|---|
| `Fields` | Keep only these properties. Supports dot paths (`"customer.name"`) and array markers (`"lines[].sku"`). When the root is an array, applied to each element. |
| `MaxItems` | When the response root is an array, keep the first N elements. Does not cap nested arrays. |
| `MaxLength` | Truncate the final string to N characters. |

Any shaping turns the tool's `outputSchema` / `structuredContent` off, since the shaped answer no
longer matches the result type.

## `[McpToolBody]`

For an action (or minimal-API handler/lambda) that reads `Request.Body` itself instead of
binding a `[FromBody]` parameter. Without it the tool has an empty input schema and sends an
empty body.

```csharp
[HttpPost("import")]
[McpTool(Name = "importOrders", AllowDestructive = true)]
[McpToolBody(typeof(ImportOrdersRequest), Description = "The orders to import.")]
public async Task<IActionResult> ImportOrders()
{
    var dto = await JsonSerializer.DeserializeAsync<ImportOrdersRequest>(Request.Body);
    ...
}
```

| Member | Purpose |
|---|---|
| `typeof(T)` (constructor) | The body type. The tool gets a `body` argument with `T`'s schema, sent as the JSON request body like a `[FromBody]` parameter. |
| `Description` | Description of the `body` argument. Without it `MCPGEN005` lists `body`. |

Ignored, with `MCPGEN006`, when the action already has a body parameter. If a parameter is
already named `body`, the argument is named `requestBody`. Add `T` to the `JsonSerializerContext`
when using source-generated `SerializerOptions`.

## File uploads and `[FromForm]` (no attribute needed)

`IFormFile` becomes a `McpFileArgument` argument (`fileName`, optional `contentType`, and exactly
one of `contentBase64` or, 1.8.0+, `resourceUri`); `IFormFileCollection`, `IFormFile[]`,
`List<IFormFile>` an array of it. A `[FromForm]` model becomes an object generated from the model
(files as `McpFileArgument`). The tool posts `multipart/form-data` with the names model binding reads
(`[FromForm(Name)]`, `[BindProperty(Name)]`, `Parent.Child`). Since 1.8.0, nested objects may hold
files (generated nested class, part `Attachment.File`) and collections of objects (`List<Item>`,
`Item[]`) are sent with indexed names (`Items[0].Name`, `Items[0].File`); nesting stops at three
levels. Size cap: `McpEndpointsOptions.MaxUploadBytes` (10 MiB). `resourceUri` works only with
`McpEndpointsOptions.FileResolver` set (see auth-and-security.md); otherwise it is a tool error.

## Minimal APIs

```csharp
// Named handler
public static class ThingHandlers
{
    /// <summary>Gets a thing by its id.</summary>
    [McpTool(Name = "getThing")]
    public static string GetThing(int id) => $"thing-{id}";
}
var g = app.MapGroup("/api");               // MapGroup chains, including nested, are resolved
g.MapGet("/things/{id}", ThingHandlers.GetThing);

// Inline lambda
app.MapGet("/ping/{name}",
    [McpTool(Name = "ping")]
    [Description("Returns a greeting for the given name.")]
    (string name) => $"pong: {name}");
```

## API versioning

URL-segment versioning (`Asp.Versioning` or legacy `Microsoft.AspNetCore.Mvc.Versioning`) works
without changes. For routes containing `{version:apiVersion}`, the version is resolved from
`[MapToApiVersion]` on the method, then `[ApiVersion]` on the method, then on the controller
(highest wins). Derived names get a suffix such as `info_v1`, `info_v2`.

## Discovery and search (1.5.0+)

```csharp
using McpIt.Generated;

builder.Services.AddMcpServer()
    .WithHttpTransport(o => o.Stateless = true)
    .WithToolsFromAssembly()
    .WithToolSearch(McpItToolCatalog.Tools);   // offline BM25 search_tools meta-tool

app.MapMcpDiscovery(McpItToolCatalog.Tools, o =>
{
    o.ServerName = "com.example/orders";       // reverse-DNS, required while the Server Card is on
    o.ServerTitle = "Orders API";
    o.Description = "Look up and cancel customer orders.";
    o.PublicBaseUrl = new Uri("https://api.example.com/");
});
```

`McpItToolCatalog` is `internal` and generated per assembly. If the `[McpTool]` endpoints live
in a class library, expose it from that library, e.g.
`public static IReadOnlyList<McpToolDescriptor> McpTools => McpItToolCatalog.Tools;`.

Search modes (`WithToolSearch(..., o => o.Mode = ...)`):

| Mode | `tools/list` |
|---|---|
| `ListAll` (default) | Every tool plus `search_tools`. |
| `SearchOnly` (1.7.0+) | Meta-tools, pinned tools (`o.AlwaysListed`, `[McpTool(AlwaysListed = true)]`) and non-catalog tools. Works stateless. |
| `Dynamic` (1.8.0+) | As `SearchOnly`, plus the tools each session found with `search_tools` (at most `o.MaxDiscoveredTools`, default 20, least recently found evicted); the session gets `notifications/tools/list_changed`. Stateful sessions only: `Stateless = true` fails at startup. |

## Tool-manifest hash

```csharp
app.MapMcpManifest(McpIt.Generated.McpItManifest.Json);   // GET /mcp/manifest
```

`McpItManifest.AggregateHash` fingerprints tool names, descriptions, verbs, routes and parameter
names and types. Snapshot it in CI to detect tool drift. Inline-lambda tools are not included.
