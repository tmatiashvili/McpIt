# Changelog

All notable changes to McpIt are documented here.
Format: [Keep a Changelog](https://keepachangelog.com/en/1.0.0/). Versioning follows [Semantic Versioning](https://semver.org/).

## [2.6.0] - 2026-12-21

### Added

- Export all generated tools from trusted projects with `mcpit catalog export` and review contract and metadata changes with `mcpit catalog diff`.
- Detect potential breaking tool changes with `--fail-on-breaking-change` in catalog diffs and baseline token reports. Use `--json` for machine-readable reports.

## [2.5.1] - 2026-12-21

### Fixed

- Generate distinct tools for overloaded controller actions, honor separate action routes and bind route aliases.
- Reject unsafe integer inputs in the playground and refresh tool discovery after list changes.
- Limit successful text and JSON responses to 8 MiB before shaping. Configure `McpEndpointsOptions.MaxTextBytes` to adjust this limit or set it to a negative value to restore the previous behavior.
- Account for project source exclusions in `mcpit doctor`, synchronize source template package references and update GitHub repository links.

## [2.5.0] - 2026-12-21

### Added

- `McpIt.Templates` provides `dotnet new mcpit-api` and `dotnet new mcpit-mvc` for ASP.NET Core projects targeting .NET 8, 9 or 10.

## [2.4.0] - 2026-12-21

### Added

- OpenTelemetry metrics for endpoint calls, tool searches, latency and result counts. Search spans and endpoint outcomes use the existing McpIt activity source.
- Set `McpEndpointsOptions.IncludeTracePath` to `false` to omit route values from endpoint spans.

## [2.3.0] - 2026-12-21

### Added

- Opt into a self-contained browser playground with `app.MapMcpPlayground()`. Browse live tools, inspect schemas, edit arguments, and run calls against a same-origin MCP endpoint.

## [2.2.0] - 2026-12-21

### Added

- The new `McpIt.Tool` .NET tool provides `mcpit doctor` for project, generator and registration checks, optional live tool discovery, JSON reports and strict CI checks.

## [2.1.0] - 2026-12-21

### Added

- Save versioned tool inventories with `mcp-token-report --snapshot` and compare input schemas, output schemas, descriptions and estimated token costs with `--baseline`.
- Use `--max-increase` and `--fail-on-schema-change` to enforce token growth and contract checks in CI.

## [2.0.1] - 2026-12-21

### Fixed

- Generated tools handle escaped C# keywords and endpoint parameters that share names with generated variables.
- Generated tool calls stop reading oversized binary responses and limit error previews while retaining cancellation and timeout behavior.
- Dynamic search sends a tool list notification only when the final set of tools changes.
- The token report uses the official MCP client for protocol negotiation, SSE and pagination. Invalid or partial saved inventories now fail the check.
- The quickstart explains XML documentation and the sample command selects a target framework.

### Maintenance

- Updated System.Text.Json to 10.0.16.
- Release checks now cover Native AOT, packaged tool discovery on .NET 8, 9 and 10, and changelog validation before publication.

## [2.0.0] - 2026-12-06

### Changed

- **Breaking: built on MCP C# SDK 2.4.1** (`ModelContextProtocol.AspNetCore`, was 1.4.0). McpIt brings
  the SDK in transitively, so your app moves to SDK 2.x with it; read the SDK's 2.0 release notes for
  changes to code you wrote against the SDK directly.
- **Breaking: the HTTP transport is stateless by default in SDK 2.x** (protocol revision
  `2026-07-28`, SEP-2567). `ToolSearchMode.Dynamic` needs sessions, so a server that used
  `WithHttpTransport()` with Dynamic mode now fails at startup with McpIt's
  `OptionsValidationException`. Set `WithHttpTransport(o => o.Stateless = false)`. The error message
  now says so.
- **A collection's output schema is declared as `McpCollectionResult<T>`, `{"result": [...]}`.**
  SDK 2.x lists a collection's schema as a bare array to clients on protocol `2026-07-28` or later
  (SEP-2106) and as an `anyOf` that no answer satisfies to older clients, while McpIt returns
  `{"result": [...]}`. Naming the wrapper keeps the listed schema and `structuredContent` the same
  object on every protocol version.
- `call_tool` carries `InputResponses` and `RequestState` (multi-round-trip requests) through to the
  target tool instead of the experimental `Task` field, which SDK 2.x removed.

## [1.9.0] - 2026-12-04

### Added

- **Safety hints set per tool: `ReadOnly`, `Destructive`, `Idempotent`, `OpenWorld` on
  `[McpTool]`** ([#36](https://github.com/tmatiashvili/McpIt/issues/36)). The MCP hints came only
  from the HTTP verb, so every POST tool was `readOnlyHint: false, destructiveHint: true`, also a
  search, a price calculation, a preview or a lookup by a list of ids. In one API with about 150
  tools, 53 of 95 POST tools were reads labelled destructive; clients that trust the hints block
  or prompt on them, and `AllowDestructive = true` (needed to silence `MCPGEN002`) confirmed the
  wrong label. `[McpTool(ReadOnly = true)]` makes a tool `readOnlyHint: true`,
  `destructiveHint: false` and `idempotentHint: true` (unless `Idempotent` is set), and
  suppresses `MCPGEN002`. `Destructive = false` marks a write that only adds (creating a draft):
  not destructive, no `MCPGEN002` (a write verb stays not read-only). `Destructive = true` forces
  `readOnlyHint: false`, puts `idempotentHint` back to the verb's value when a class
  `ReadOnly = true` had set it, and still needs `AllowDestructive`. `Idempotent` and `OpenWorld` set those hints (`OpenWorld`
  stays `false` by default). Only properties you set override the verb, which keeps its defaults
  (GET/HEAD read-only; POST/PATCH destructive, not idempotent; PUT/DELETE destructive,
  idempotent). They work on controller actions, minimal-API method groups and lambdas, and on a
  controller class as per-property defaults for its actions (an action's explicit value wins).
  The final hints also go into `McpItToolCatalog` (`McpToolDescriptor.ReadOnly`/`Destructive`),
  `search_tools` results, the served `/llms.txt`, the server card and the read intent of the
  `search_tools` ranker. They are not part of the manifest hash, so hashes do not change.
- **`MCPGEN009` (Error): conflicting safety hints**
  ([#36](https://github.com/tmatiashvili/McpIt/issues/36)). Reported when one `[McpTool]` sets
  `ReadOnly = true` together with `AllowDestructive = true` or `Destructive = true`. A controller
  class with `AllowDestructive = true` and an action with `ReadOnly = true` is fine. A conflict on
  the class attribute is reported at each of its `[McpTool]` actions. `MCPGEN002` is not reported
  next to it.

## [1.8.2] - 2026-12-04

### Fixed

- **Behaviour change: parameters the endpoint parses from one string are `string` arguments, sent
  verbatim** ([#33](https://github.com/tmatiashvili/McpIt/issues/33)). A type with a static
  `TryParse`, `IParsable<T>` or (on controllers) a string `[TypeConverter]` showed its declared
  object schema in `tools/list` and was sent with `ToString()`: `record RecId(int Value)` with a
  `TryParse` went out as `?id=RecId%20%7B%20Value%20%3D%205%20%7D` and got 400 "The value
  'RecId { Value = 5 }' is not valid", and a non-round-tripping `ToString()` mangled the value.
  Such a parameter is now a `string` argument wherever it goes to the route, the query or a
  `[FromForm]` field, and `string[]` for an array, `List<T>` or `IEnumerable<T>` of them, on
  `[ApiController]` and plain controllers, minimal-API method groups and lambdas, `[FromRoute]`
  and `[FromQuery]` (with `Name`) alike. Nullability and optionality are kept (`ExplId?` or
  `ExplId id = default` is an optional `string?` left out when not given). The agent passes the
  type's text form (`"5"`) and McpIt sends it unchanged (URL-escaped; route values still go
  through `RouteValues`, so `.`/`..` segments are refused). Members of a flattened `[FromQuery]` /
  `[AsParameters]` object (or of an unattributed object on a controller without
  `[ApiController]`) that are parsed this way make the tool take a generated mirror of the object
  (`FilterQuery`) whose parsed members are `string`/`string[]`, whose other members are nullable
  unless required (a value left out is not sent, so the endpoint keeps its own default) and whose
  nested objects are nested mirrors; objects without such members keep their declared type. Such
  members of a `[FromForm]` model are string fields of its generated mirror too, sent verbatim under
  the member's form name, also in nested objects (`Inner.Ref`) and collection items
  (`Rows[0].Rid`); before, they kept their object schema and went out as `Id.Value=3`, which MVC
  does not read. A
  value sent as a JSON body (an `[ApiController]` array, `[FromBody]`, a minimal-API POST array)
  keeps its declared type. C# special types, enums, `Guid`, `DateTimeOffset` and the other
  framework value types keep their own types too. Checked over Kestrel through the SDK client on
  .NET 8 and .NET 10.
- **`TryParse` inherited from a base class and explicit `IParsable<T>` are recognised**
  ([#33](https://github.com/tmatiashvili/McpIt/issues/33)). Only public `TryParse` members declared
  on the type itself counted, so a `CrtpId : IdBase<CrtpId>` with
  `static bool TryParse(string?, out T)` on the base, or a `record struct ExplId : IParsable<ExplId>`
  implemented explicitly, was sent as a JSON body: 400 on a minimal-API GET with an MCPGEN008 that
  wrongly said ASP.NET Core rejects the endpoint at startup, and `id0` on an `[ApiController]` GET.
  The generator now finds them as ASP.NET Core's `ParameterBindingMethodCache` does: a public static
  `TryParse(string, out T)` or `TryParse(string, IFormatProvider, out T)` on the type or a base
  class (an `out` parameter of a base type counts, as reflection's lookup accepts it), and
  `IParsable<T>`/`ISpanParsable<T>` of the type, implicit or explicit. A `TpDerived : TpBase` whose
  `TryParse` has `out TpBase` is therefore a query string too, as ASP.NET Core treats it; the
  endpoint itself then gets `null` (MVC with `[ApiController]`: 400 "field is required"), because
  the base instance cannot be assigned. An instance `TryParse` or one with other parameters is
  not a parser.
- **An interface parameter with `[ModelBinder]` on a controller is a tool argument**
  ([#33](https://github.com/tmatiashvili/McpIt/issues/33)). `[ModelBinder(typeof(MyBinder))] IPaging
  paging` had an interface schema the SDK could not deserialize ("An error occurred invoking").
  It is now a `string` sent as the query value the binder reads by its model name (`paging=4`, or
  the `[ModelBinder(Name = "...")]`). An unattributed interface bound by a global
  `IModelBinderProvider` cannot be detected at compile time and is still left out as a DI service;
  the troubleshooting guide says to add `[ModelBinder]`.
- **An explicit `[FromBody]` wins over a plain controller's collection of objects**
  ([#33](https://github.com/tmatiashvili/McpIt/issues/33)). On a controller without
  `[ApiController]`, `(List<Item> items, [FromBody] Dto dto)` sent `items` as the body and dropped
  `dto`. The collection of objects is only a fallback body now; `dto` is sent. (MVC binds such a
  collection only from indexed keys, which McpIt does not send.)
- **MCPGEN007 is no longer reported where `[McpToolBody]` cannot help**
  ([#33](https://github.com/tmatiashvili/McpIt/issues/33)): on a minimal-API POST/PUT/PATCH handler
  with no `HttpContext`, `HttpRequest`, `Stream`, `PipeReader` or `IHttpContextAccessor` parameter
  (it cannot read a body, so sending none is correct; for example `(RecId id)` bound from the
  query), and on any endpoint that reads an `IFormCollection` (a form, not JSON). Controller actions
  without a body still get the hint, since they can read `Request.Body` themselves.
- **A service class on a minimal-API GET/DELETE handler is not a tool argument, and MCPGEN008 no
  longer claims a startup failure for it** ([#33](https://github.com/tmatiashvili/McpIt/issues/33)).
  A minimal API takes an unattributed parameter from DI when its type is registered; on GET/DELETE
  any other class makes ASP.NET Core refuse the endpoint ("Body was inferred but the method does not
  allow inferred body parameters"), so in a running app it is a service. A concrete class with no
  public settable or init property and no constructor that binds properties is now left out of
  such a tool and nothing is sent (1.8.1 sent `{}` as a GET body and reported MCPGEN008). A class
  with data keeps MCPGEN008, whose minimal-API text now says "unless its type is a registered
  service" and suggests `[FromServices]`. On POST/PUT/PATCH and on controllers such a class can be a
  real body and stays an argument; add `[FromServices]`.
- **A minimal-API parameter whose type has a static `BindAsync` is not a tool argument**
  ([#33](https://github.com/tmatiashvili/McpIt/issues/33)). A type with
  `static ValueTask<T?> BindAsync(HttpContext[, ParameterInfo])` (declared, inherited or through
  `IBindableFromHttpContext<T>`) binds itself from the whole request, ahead of a `TryParse` it also
  has (checked on .NET 8 and .NET 10; with `[FromQuery]` ASP.NET Core uses `TryParse` instead).
  McpIt cannot know what it reads, so such a parameter is left out of the tool and nothing is sent
  for it; the handler gets what `BindAsync` builds from the loopback request. Before, it was sent
  as a JSON body (with a misleading MCPGEN008 on GET/DELETE) or, with a `TryParse`, as a query
  value `BindAsync` never read. MVC ignores `BindAsync`, so controllers are unchanged.

  **Manifest hashes change** for tools with a parameter parsed from one string: the fingerprint
  follows `tools/list`, as for file arguments (#23), so such a parameter is fingerprinted as
  `string` / `string[]` / `string?` (a tool taking `OrderId id` hashes like one taking
  `string id`), and a `[FromQuery]`/`[AsParameters]` object mirrored because of such members as
  `query:<type>`. They also change for a minimal-API GET/DELETE handler method with a service class,
  or a handler method with a `BindAsync` class, and `[McpToolBody]` (the body argument is now added,
  as in the tool), and for a handler method with a `BindAsync` type that also has a `TryParse` (its
  declared type is fingerprinted, like other parameters left out of the tool). Other hashes do not change.
  The manifest generator does not see a minimal-API handler's verb and classifies by the GET rule,
  so an array of parsed values on a POST/PUT/PATCH handler method is fingerprinted as `string[]`
  while the tool takes the declared array as its body.

## [1.8.1] - 2026-12-04

### Fixed

- **Unattributed collections and objects are sent where each kind of endpoint binds them**
  ([#32](https://github.com/tmatiashvili/McpIt/issues/32)). A parameter with no binding attribute
  went to the query string or the body by one rule for every endpoint (arrays to the query,
  `List<T>` and objects to the body), so `ByIds(int[] ids)` on an `[ApiController]` GET was sent
  as `?ids=1&ids=2` and failed with 415 Unsupported Media Type. The generator now knows the kind of
  endpoint and follows the binding ASP.NET Core does, checked over Kestrel on .NET 8 and .NET 10:
  - `[ApiController]` controllers (the attribute on the class, an inherited one on a base class,
    or on the assembly; an attribute derived from it counts too, a custom `IApiBehaviorMetadata`
    attribute with `Inherited = false` on a base class does not, as in MVC): binding source
    inference makes every type without a string converter `[FromBody]`, on every HTTP method.
    `int[]`, `string[]`, `Guid[]`, `int[]?`, `List<int>` and `IEnumerable<int>` are now the JSON
    body, like objects already were.
  - Controllers without `[ApiController]`: there is no inference and MVC never reads the JSON
    body. Collections of simple values (`List<int>` included) are now query values
    (`ids=1&ids=2`), and an object's properties are flattened into query pairs like a
    `[FromQuery]` object (#15), on GET and POST alike. Before, `List<int>` and objects went to the
    body and the action got an empty list or default properties. Such an object argument is now
    optional in the tool's input schema (it was required), because MVC creates it even when no
    key matches. These tools no longer get the MCPGEN007 hint. A collection of objects still goes
    to the body (MVC binds it only from indexed keys).
  - Minimal APIs (method groups and lambdas): an array of simple or `TryParse` values is a query
    value on GET and DELETE and the JSON body on POST, PUT and PATCH, as the request delegate
    infers it. Before, arrays always went to the query, so a POST handler got 400 Bad Request or
    `null`. `List<T>` and objects stay the body; on GET/DELETE the handler itself fails when the
    endpoint is built ("Body was inferred but the method does not allow inferred body
    parameters"). An `IEnumerable<T>` handler parameter is resolved from DI, never from the
    request, so it is no longer a tool argument (see below).
  - Types bound from one string are query values for every kind and verb: a type with a static
    `TryParse(string, out T)` (MVC since .NET 7 and minimal APIs), a type with a
    `[TypeConverter]` (controllers), and `StringValues`. Before, a class or struct of that kind was
    sent as a JSON body (400 on a minimal API). The value is written with its `ToString()`, so
    that must round-trip through `TryParse` or the converter.

  `[FromQuery]`, `[FromBody]`, `[FromRoute]`, `[FromForm]` and `[AsParameters]` still decide on
  their own, and an explicit `[FromBody]` parameter is always the one sent as the body. A new Info
  diagnostic, **MCPGEN008**, reports a GET or DELETE tool whose parameter is sent as an inferred
  JSON body and suggests `[FromQuery]` (`[FromBody]` keeps the body and silences it). Its text
  depends on the endpoint: for `[ApiController]` it warns that proxies and clients often drop a
  GET/DELETE body; for a minimal API it says ASP.NET Core rejects the inferred body when it builds
  the endpoint. It is Info rather than Warning because the call works against MVC and the hint also
  fires on existing `[ApiController]` GET actions with an object argument, which must not break
  builds with `TreatWarningsAsErrors`. ASP.NET Core options the generator cannot see
  (`SuppressInferBindingSourcesForParameters`, custom conventions) are not followed; add the
  attribute there.
- **Parameters bound from DI or the HTTP context are no longer tool arguments, and nothing is sent
  for them** ([#32](https://github.com/tmatiashvili/McpIt/issues/32)). `[FromServices]` and
  `[FromKeyedServices]` parameters, `HttpContext`, `HttpRequest`, `HttpResponse`,
  `ClaimsPrincipal`, `Stream`, `PipeReader`, `IFormCollection`, and unattributed interfaces that
  are not collections (`IOptions<T>`, `ILogger<T>`, `IServiceProvider`, application services) are
  left out of the generated tool, like `CancellationToken`. In 1.8.0 the MCP SDK filled them from
  DI and the loopback call sent their type name as a query value (`?opts=...OptionsManager...`),
  and a `[FromServices]` class was serialized as the JSON body in place of the real one. A
  concrete class registered as a service without `[FromServices]` cannot be told apart from a
  model and is still treated as one; add `[FromServices]`.
- **`IEnumerable<T>` parameters of controller actions are tool arguments again**
  ([#32](https://github.com/tmatiashvili/McpIt/issues/32)). The MCP SDK resolves a tool parameter
  from DI when DI reports its type as a service, and DI does so for every `IEnumerable<T>`: the
  argument was missing from the input schema and the endpoint always got an empty collection. The
  generated tool now takes a `T[]` for an `IEnumerable<T>` controller parameter (with or without
  `[FromQuery]`). On minimal APIs the handler itself gets it from DI, so it stays out of the tool.
- **Flattened objects no longer send a nested collection's own properties**
  ([#32](https://github.com/tmatiashvili/McpIt/issues/32)). A `List<Item>` member of a flattened
  `[FromQuery]` (or plain-controller) object was recursed into, sending `Items.Capacity=4` and not
  the items. Collections of objects are now skipped (MVC binds them only from indexed keys
  `Items[0].Name`, which McpIt does not send); collections of simple values still repeat the key.

  Manifest hashes do not change: the fingerprint holds parameter names and declared types, not
  where a parameter is sent, and DI/HTTP-context parameters stay in it. A minimal-API handler's
  verb is not known to the manifest generator, so it classifies arrays by the GET/DELETE rule, as
  1.8.0 did. The exceptions are `[McpToolBody]` actions whose parameter stops or starts being the
  body (an object on a controller without `[ApiController]`, a `[FromServices]` class, or a
  `Stream`/`PipeReader`/`HttpContext` parameter that an earlier release counted as the body): the
  `body` argument is then added or dropped, in the fingerprint as in the tool. On a minimal-API
  POST/PUT/PATCH handler with an array and `[McpToolBody]`, the tool ignores `[McpToolBody]`
  (MCPGEN006) while the manifest still lists `body`.

## [1.8.0] - 2026-12-04

### Added

- **Per-tool loopback timeout: `[McpTool(TimeoutSeconds = n)]`**
  ([#27](https://github.com/tmatiashvili/McpIt/issues/27)). `McpEndpointsOptions.Timeout` applied
  to every tool, so one slow endpoint forced a high limit on all of them. `TimeoutSeconds` limits
  one tool's loopback call. It works on controller actions, minimal-API handlers and inline
  lambdas, and on a controller class as the default for its actions (a positive action value
  wins). `0` (the default) and negative values leave only `Timeout`. The generator passes the value
  as the new `McpToolOutputShape.Timeout` (`TimeSpan?`, init-only), so `IMcpEndpointInvoker` keeps
  its signature. `HttpClientMcpEndpointInvoker`, and the default `InvokeToolAsync` that custom
  invokers inherit, apply it through a `CancellationTokenSource` linked to the MCP request's token.
  When it elapses the agent gets a tool error that names the call and the tool's limit and warns
  that the endpoint may still complete. Cancelling the MCP request still surfaces as a
  cancellation. `Timeout` (the `HttpClient` timeout) stays the upper bound: set it to
  `Timeout.InfiniteTimeSpan` or a larger value to let per-tool values above 100 s take effect.
  When it cuts off a tool with a longer limit, its error now says so. `TimeoutSeconds` is not part
  of the manifest hash.
- **Upload files by resource URI through an app-provided resolver**
  ([#30](https://github.com/tmatiashvili/McpIt/issues/30)). A large file no longer has to pass
  through the model's context as base64: `McpFileArgument.ResourceUri` names it instead, and
  `McpEndpointsOptions.FileResolver` (a `McpFileResolver` delegate:
  `(Uri, McpFileResolveContext, CancellationToken) => ValueTask<McpResolvedFile?>`) reads it.
  McpIt never fetches a URI itself: with no resolver (the default) a `resourceUri` is a tool error
  saying resource URIs are not enabled, and the resolver is the allow-list that must refuse
  anything it does not serve (SSRF). Exactly one of `contentBase64` and `resourceUri` must be
  given; both are optional in the schema, since a schema generated from a .NET type cannot say
  "one of", and a call with both or neither fails with a tool error. Resolved content counts
  toward `MaxUploadBytes`, is read at most one byte past the limit (a declared `Length` over it
  fails before reading) and goes into the multipart part without base64. Each file has
  `McpEndpointsOptions.FileResolveTimeout` (default 30 s). A resolver exception becomes a fixed
  "could not be read" tool error without its message; an `McpException` it throws passes through.
  `McpFormBody.ToMultipartContentAsync(options, httpContext, ct)` builds the body with the
  resolver; `HttpClientMcpEndpointInvoker` uses it. `McpFileArgument.ContentBase64` is now
  `string?` (default `null`). There is no built-in resolver for the MCP server's own resources:
  SDK 1.4.0 has no supported way to call its `resources/read` handlers from a tool.
- **Files in nested objects of a `[FromForm]` model**
  ([#30](https://github.com/tmatiashvili/McpIt/issues/30)). A nested object holding files
  (`Request.Attachment.File`) gets a generated nested class with `McpFileArgument` members, and the
  file is sent as the part `Attachment.File`, as MVC binds it. Such members were left out of the
  tool before. Nested objects without files keep their own type; nesting stops at three levels.
- **Collections of objects in a `[FromForm]` model**
  ([#30](https://github.com/tmatiashvili/McpIt/issues/30)). `List<Item>`, `Item[]` and other
  collections of a class are arrays of the item in the schema (of a generated item class when the
  item holds files) and are sent with indexed names (`Items[0].Name`, `Items[0].File`) through the
  new `McpFormBody.AddItems`, which skips null items without leaving a gap in the indexes. Checked
  against real MVC model binding over Kestrel. The manifest fingerprint of a form model stays
  `form:<type>`, so existing hashes do not change.
- **Pin tools in search-only mode with `[McpTool(AlwaysListed = true)]`**
  ([#28](https://github.com/tmatiashvili/McpIt/issues/28)). Pinning used to need a name list in
  `McpToolSearchOptions.AlwaysListed`, away from the endpoints, which broke at startup when a tool
  was renamed. The attribute works on actions, minimal-API handlers and inline lambdas, and on a
  controller class as a default that an action's explicit value overrides. The generator writes it
  into `McpItToolCatalog` as the new `McpToolDescriptor.AlwaysListed` (init property, default
  `false`; emitted only when set), and `WithToolSearch` pins those tools in addition to
  `o.AlwaysListed`. No effect in `ListAll` mode; not part of the manifest hash.
- **Dynamic tool search mode: found tools join the session's `tools/list`**
  ([#29](https://github.com/tmatiashvili/McpIt/issues/29)). In search-only mode a found tool
  never appeared in `tools/list`, so clients that only call listed tools had to use `call_tool`
  and lost the tool's own schema and annotations. `ToolSearchMode.Dynamic` starts with the
  search-only list; each `search_tools` call adds the tools it found to that session's list and
  sends the session `notifications/tools/list_changed`. The set is bounded per session by
  `McpToolSearchOptions.MaxDiscoveredTools` (default 20, least recently found evicted) and kept in
  memory by MCP session id for live sessions only: McpIt wraps
  `HttpServerTransportOptions.RunSessionHandler` (calling the app's own handler) to register a
  session when it starts and drop it when it ends, and searches never create entries, so a search
  that finishes after its session ended leaves nothing behind. At most 10,000 sessions are tracked;
  beyond that new sessions get the search-only list and live ones are kept. Other sessions are not
  affected. The server advertises `tools.listChanged`. Stateless HTTP
  (`HttpServerTransportOptions.Stateless = true`) is rejected at startup with an
  `OptionsValidationException` that names the conflict. Only hidden catalog tools registered on the
  server can join a list; `tools/call` and its filters are unchanged.

### Fixed

- **Top-level collection query parameters are sent as repeated keys, not as the type name**
  ([#25](https://github.com/tmatiashvili/McpIt/issues/25)). A tool for
  `ByIds([FromQuery] int[] ids)` called with `{"ids":[1,2]}` sent `?ids=System.Int32%5B%5D`, so
  the endpoint bound nothing. Simple query parameters now go through
  `QueryStringBuilder.Pair`, as members of a flattened `[FromQuery]` object already did:
  collections (`T[]`, `List<T>`, `IEnumerable<T>` of a simple `T`) repeat the key per item
  (`ids=1&ids=2`) and skip null items, an empty collection sends nothing, booleans are sent as
  `true`/`false` instead of `True`/`False`, and `DateTime`/`DateTimeOffset` use the round-trip
  `O` format instead of the current-culture `ToString`. Strings stay one value, and a `byte[]` is
  now sent as one base64 value, which is what MVC's byte-array binder reads (also for `byte[]`
  members of flattened objects, which were sent as one key per byte). The `[FromQuery(Name)]`
  wire name and the "left out when null or at the declared default" rule (#16) are unchanged.
  Which parameters are query parameters is unchanged: put `[FromQuery]` on a collection parameter
  of an `[ApiController]` action, since without it ASP.NET Core expects the collection in the
  request body.
  *Note added after 1.8.0:* from [#32](https://github.com/tmatiashvili/McpIt/issues/32) on, an
  unattributed collection is sent where the endpoint binds it (the body for `[ApiController]`), so
  the call works without `[FromQuery]`; `[FromQuery]` is still the way to keep it in the query
  string, and MCPGEN008 suggests it for GET/DELETE.
- **`benchmarks/aot-publish-smoke.sh` can pass again, and CI runs it**
  ([#26](https://github.com/tmatiashvili/McpIt/issues/26)). The script passed
  `-p:PublishAot=true` on the command line, a global property that also reached the netstandard2.0
  projects `McpIt.AotCheck` references, so every run failed with `NETSDK1207` before anything was
  compiled. `PublishAot` is now set in `McpIt.AotCheck.csproj`, only when the project is published,
  so `dotnet build McpIt.slnx` is unchanged. The script also deletes the previous ILC output
  before publishing (a failed ILC run left an object file that made the next run skip native
  compilation and pass), still scans the output when the publish fails, matches McpIt-origin
  diagnostics by source path, member and assembly name instead of any line containing "McpIt"
  (every MSBuild line ends with the project path), and covers all `IL2xxx`/`IL3xxx` codes. A new
  `aot-smoke` CI job runs it on ubuntu-latest; it does not gate the NuGet publish.

## [1.7.0] - 2026-12-04

### Added

- **`McpEndpointsOptions.Timeout` and access to the loopback `HttpClient`**
  ([#19](https://github.com/tmatiashvili/McpIt/issues/19)). Loopback calls were stuck at
  `HttpClient`'s 100 s timeout, so a slow endpoint failed as a tool call, and a write could commit
  after the agent was told it failed. `Timeout` (a `TimeSpan`, `Timeout.InfiniteTimeSpan`
  allowed) sets the loopback client's timeout; `null` keeps 100 s. A timeout now reaches the agent
  as a tool error that names the call and the limit and warns that the endpoint may still complete,
  instead of "An error occurred invoking". The new overload
  `AddMcpEndpoints(configure, configureHttpClient)` hands you the loopback client's
  `IHttpClientBuilder` for resilience handlers; the client is also reachable by its name,
  `McpEndpointsOptions.HttpClientName`. The existing `AddMcpEndpoints` signature is unchanged.
  Cancelling the MCP request already cancelled the loopback call; this is now tested. The README
  and the `AllowDestructive` XML doc describe the duplicate-write risk of timeouts and retries.
- **Search-only tool search mode: `tools/list` stops returning every tool**
  ([#21](https://github.com/tmatiashvili/McpIt/issues/21)). `search_tools` was added next to
  every tool, so a large API (~150 tools, ~45k tokens of `tools/list`) saved nothing.
  `.WithToolSearch(McpItToolCatalog.Tools, o => o.Mode = ToolSearchMode.SearchOnly)` makes
  `tools/list` return only `search_tools`, the catalog tools named in
  `McpToolSearchOptions.AlwaysListed`, and tools outside the catalog. Search results then include
  each tool's full `inputSchema`, and `tools/call` still accepts every tool by name. The default,
  `ToolSearchMode.ListAll`, keeps today's behavior. Hiding is a `tools/list` request filter;
  hidden tools stay registered. The dynamic `notifications/tools/list_changed` variant is not
  implemented.
- **Optional `call_tool(name, arguments)` meta-tool**
  ([#21](https://github.com/tmatiashvili/McpIt/issues/21)), for clients that only call tools
  they saw in `tools/list`. Enable it with `McpToolSearchOptions.EnableCallTool` (rename with
  `CallToolName`). A request filter placed first in the server's `tools/call` pipeline rewrites
  the call into one for the named tool, so other request filters, `RequiredScope` gates, tracing
  and logging see the real tool. `arguments` may also arrive as a JSON string.
- **Tools without a description rank on their verb, route and parameter names**
  ([#21](https://github.com/tmatiashvili/McpIt/issues/21)). The ranker builds text from the HTTP
  verb ("find", "show" for GET; "remove" for DELETE; ...), route segments and parameter names
  (split on camelCase and kebab-case) and indexes it at description weight. It is used for
  ranking only; clients still see no description. "find a booking by its number" can now find a
  description-less `searchReservations` with a `reservationNumber` parameter.
- **Typed results list an `outputSchema` and return `structuredContent`**
  ([#22](https://github.com/tmatiashvili/McpIt/issues/22)). A tool whose endpoint returns `T`,
  `Task<T>`, `ActionResult<T>`, `Ok<T>` / `Results<Ok<T>, ...>`, or an `IActionResult` / `IResult`
  with `[ProducesResponseType(typeof(T), 2xx)]` (also `[ProducesResponseType<T>]` and
  `[Produces(typeof(T))]`) now lists `T` as its `outputSchema`, built by the MCP SDK
  (`[McpServerTool(UseStructuredContent = true, OutputSchemaType = typeof(T))]`) with the same
  JSON schema generation as the input schema. A 2xx JSON answer is returned as `structuredContent`
  next to the unchanged text block. A collection `T` is listed and returned as
  `{"result": [...]}`, as the SDK does for non-object results. No schema is listed for strings,
  primitives, dates, `byte[]`, streams, file results, dictionaries, `object`/`JsonElement`, an
  `IActionResult` without `[ProducesResponseType]`, or tools with `[McpToolOutput]` shaping (a
  shaped answer no longer matches the type). Errors, binary answers and answers of the wrong kind
  (non-JSON, or an array where an object was declared) carry no `structuredContent`. On by
  default; opt out with `[McpTool(StructuredOutput = false)]` on an action or, as a default, on a
  controller. The `RequiredScope` denial of a tool with an `outputSchema` is now an error result
  (`isError: true`), since it carries no `structuredContent`. Public API: `McpStructuredContent`,
  `McpToolOutputShape(maxLength, fields, maxItems, structuredContent)`,
  `McpToolOutputShape.StructuredContent` and `HasShaping`. The manifest hash does not cover output
  schemas, so existing snapshots are unchanged.
- **File uploads: `IFormFile`, `IFormFileCollection` and `[FromForm]` arguments are sent as
  `multipart/form-data`** ([#23](https://github.com/tmatiashvili/McpIt/issues/23)). The input
  schema of such a tool described the `IFormFile` interface (`contentDisposition`, `headers`,
  `length`, ...) and the call went out as JSON, so the endpoint never got a file. A file argument
  is now a `McpFileArgument` object, `{ "fileName", "contentType" (optional, default
  `application/octet-stream`), "contentBase64" }` (a `data:` URL is accepted too);
  `IFormFileCollection`, `IFormFile[]`, `List<IFormFile>` and `IEnumerable<IFormFile>` become
  arrays of it. A `[FromForm]` model becomes an object argument generated from the model: file
  members become `McpFileArgument`, ordinary members keep their type, and members the agent leaves
  out are not sent. The tool sends a `McpFormBody`: file parts with the file name and content type,
  and form fields in the names MVC binds (parameter or property name, `[FromForm(Name)]`,
  `[BindProperty(Name)]`, `prefix.Member` for a named model, `Parent.Child` for nested objects,
  repeated keys for collections, invariant culture). `[FromForm]` posts without files are sent as
  `multipart/form-data` too, which MVC and minimal APIs bind like a URL-encoded form.
  `HttpClientMcpEndpointInvoker` recognizes the body (no reflection, no JSON); invalid base64 or a
  bad content type fails the tool with a message, and the new `McpEndpointsOptions.MaxUploadBytes`
  (default 10 MiB, checked before decoding) caps the files of one call. File names lose directory
  parts and control characters. Custom `IMcpEndpointInvoker` implementations get a
  `NotSupportedException` for such tools unless they send `McpFormBody.ToMultipartContent()`. The
  tool manifest fingerprints file arguments as `McpFileArgument`, so the hash changes for tools
  that take files. Not supported yet: MCP resource URIs instead of base64, files inside nested
  objects of a `[FromForm]` model, and collections of objects in a form model.

### Changed

- **Behavior change: request bodies are sent in camelCase by default**
  ([#11](https://github.com/tmatiashvili/McpIt/issues/11)). With `SerializerOptions` unset, bodies
  were serialized with the bare `System.Text.Json` defaults, so property names went out in
  PascalCase (`{"In":true}`) while the tool's input schema told the agent camelCase
  (`{"in":true}`). `[FromBody]` binding is case-insensitive by default, which hid this, but an
  endpoint that matches names exactly, or a model with camelCase `[JsonPropertyName]`, got missing
  fields. Bodies now use `JsonSerializerDefaults.Web` (camelCase), the naming the MCP SDK and
  ASP.NET Core use. Options you set in `SerializerOptions` are used unchanged: if they start from
  `new JsonSerializerOptions()` they still send PascalCase, so start from
  `new JsonSerializerOptions(JsonSerializerDefaults.Web)` (the sample and README now do). An app
  that relies on PascalCase bodies can set its own options with no naming policy.
- **Behavior change: a non-2xx answer is a tool error with its status and body**
  ([#17](https://github.com/tmatiashvili/McpIt/issues/17)). By default an error answer was returned
  to the agent as a normal, successful result, and with `ThrowOnUnsuccessfulResponse = true` the
  SDK replaced the exception's message with "An error occurred invoking 'x'", so the agent could
  not tell a 401 from a 404, a fixable 400 or a 503. Generated tools now return an error result
  (`isError: true`) whose text is `HTTP 400 Bad Request: {body}`, with the body capped at the new
  `MaxErrorBodyLength` (2000 characters) and not shaped by `[McpToolOutput]`. The new
  `McpEndpointsOptions.ErrorDetail` (`StatusAndBody` by default, `Status`, `None`) hides bodies or
  the status for apps whose error pages contain internals; the default shows no more than the
  previous pass-through did. `McpEndpointInvocationException` now derives from
  `ModelContextProtocol.McpException` and, when thrown by the invoker, carries the same
  `ErrorDetail` text as its message, which the SDK passes to the agent; `ThrowOnUnsuccessfulResponse`
  stays for server-side code that wants the exception.
- **Behavior change: binary answers are returned as MCP content instead of corrupted text**
  ([#18](https://github.com/tmatiashvili/McpIt/issues/18)). A `File(bytes, "image/png")`, a PDF or
  an Excel export was decoded as UTF-8, turning invalid sequences into U+FFFD. The answer's
  `Content-Type` now decides: `image/*` becomes image content, `audio/*` audio content, and other
  non-text types (`application/pdf`, `application/octet-stream`, office formats) an embedded resource
  with a base64 blob and its MIME type. Text types (`text/*`, JSON, XML including SVG, YAML, CSV, or
  no content type) stay text, decoded with the answer's charset, and are the only answers
  `[McpToolOutput]` shapes. The new `McpEndpointsOptions.MaxBinaryBytes` (1 MiB by default) replaces
  larger files with a one-line description (type and size); `0` always returns the description.
- **Generated tools return `CallToolResult`** (for #17 and #18). The generated `Invoke` method now
  returns `Task<CallToolResult>` and calls the new `IMcpEndpointInvoker.InvokeToolAsync(...,
  McpToolOutputShape? output, ...)`. The member has a default implementation, so custom invokers
  still compile; without an override it returns their `InvokeAsync` text as before. Code that
  invoked generated tool methods directly (for example through reflection in tests) and expected
  `Task<string>` must read the text block of the result. The string `InvokeAsync` overloads are
  unchanged. New public types: `McpEndpointResponse` (status, reason, media type, text or bytes,
  returned by the new `HttpClientMcpEndpointInvoker.SendAsync`), `McpToolResults` (builds the tool
  result from it, for custom invokers), `McpToolOutputShape` and `McpErrorDetail`.

### Fixed

- **`SerializerOptions` without a `TypeInfoResolver` no longer makes every body tool call throw**
  ([#12](https://github.com/tmatiashvili/McpIt/issues/12)). Setting
  `o.SerializerOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)` to change naming
  built and started, then failed each call with a body with
  `NotSupportedException: JsonTypeInfo metadata ... TypeInfoResolver of type '<null>'`, which the
  agent saw only as "An error occurred invoking". Options without a resolver now fall back to
  reflection-based metadata with your settings, as `JsonSerializer` does; options with a
  source-generated context keep the reflection-free path. Where reflection-based serialization is
  disabled (Native AOT), `AddMcpEndpoints` throws at startup with a message naming
  `TypeInfoResolver` instead of failing on the first call. The `SerializerOptions` XML doc and the
  README say when a resolver is required.
- **XML doc descriptions keep `<see cref>`/`<paramref>` text and lose line indentation**
  ([#20](https://github.com/tmatiashvili/McpIt/issues/20)). Tool and parameter descriptions
  read `<summary>` and `<param>` as raw element text, so self-closing `<see cref="..."/>` and
  `<paramref name="..."/>` vanished and the indentation of continuation `///` lines stayed
  ("ru from , else the catalogue's     English name"). Now `<see cref>`/`<seealso cref>` become
  the symbol's simple name (`Services.CityNames.MaxCityUids` → `MaxCityUids`; doc-ID prefixes,
  generic arity and parameter lists dropped) or the element's own text when it has some;
  `<see langword>` becomes the keyword, `<see href>` its text or URL, `<paramref>`/
  `<typeparamref>` the name, `<c>`/`<code>` their text and `<para>` a line break (folded to a
  space in `[Description]`); other whitespace runs collapse to one space. Applies to
  controllers and minimal-API method-group handlers alike. The manifest hash uses the cleaned
  description, so `AggregateHash` changes once for tools whose doc comments contained such
  markup or multi-line text.
- **Route parameters with constraints, optional markers, defaults or a catch-all are substituted
  in the loopback path** ([#13](https://github.com/tmatiashvili/McpIt/issues/13)). Only a bare
  `{id}` was matched, so `{id:long}` went out literally (`/api/items/%7Bid:long%7D`, a 404) with
  the value moved to the query string, and a parameter named in the controller's
  `[Route("api/orders/{orderId:guid}/lines")]` was sent as a JSON body on a GET. Route tokens are
  now parsed the way ASP.NET Core does: `{id:int:min(1)}`, `{x?}`, `{x=5}`, `{*rest}` and
  `{**rest}` all bind to the argument of that name (case-insensitive), at action and controller
  level. A catch-all keeps its `/` separators, escaping each segment on its own; an optional or
  defaulted token with no value becomes empty or its route default. Route values cannot leave
  the tool's route: a `.` or `..` value or segment, and in a catch-all a backslash or a
  percent-encoded dot, slash or backslash, is refused with a tool error, and so is a finished
  path with a `.` or `..` segment composed from several values (`files/{a}.{b}`) (HttpClient would
  otherwise normalize `../../admin` into a call to another endpoint, with any forwarded
  credentials). A plain `{id}` value is always one escaped segment (`a/b` goes out as `a%2Fb`). `Guid`, `DateTimeOffset`, `TimeSpan`, `DateOnly`,
  `TimeOnly`, `Uri` and `Version` arguments are now route or query values, never a JSON body.
  The manifest `route` keeps the declared template.
- **Action routes starting with `~/` or `/` replace the controller prefix**
  ([#14](https://github.com/tmatiashvili/McpIt/issues/14)). ASP.NET Core treats such an action
  template as absolute, but McpIt still joined it to the controller's `[Route]`, so
  `[HttpGet("~/api/extras/availability")]` on a controller routed at `api/orders/{orderId}/extras`
  called `/api/orders/%7BorderId%7D/extras/~/api/extras/availability` and got a 404. The action
  template is now used alone, as MVC does, for the loopback path, the manifest `route` (and so its
  hash) and the tool catalog.
- **A complex `[FromQuery]` parameter is sent as query-string pairs, not a JSON body**
  ([#15](https://github.com/tmatiashvili/McpIt/issues/15)). `[FromQuery] DateOptionsRequest
  request` went out as a JSON body, even on a GET, so the endpoint saw every property as default.
  It is now flattened the way MVC model binding reads it: public settable properties become
  `Name=value` pairs (`IsFrom=true&CountryCode=TR&Year=2027&Month=5`), collections of simple
  values repeat the key (`Days=1&Days=15`), `[FromQuery(Name = ...)]`, `[BindProperty(Name = ...)]`
  and `[ModelBinder(Name = ...)]` names are used, a `[FromQuery(Name = "r")]` on the parameter
  prefixes the keys (`r.Year`), nested classes use `Parent.Child` keys, `[BindNever]` members are
  skipped and null members are left out. Values use the invariant culture (dates in round-trip
  format). Since MVC creates the object even when no key matches, the argument is optional. The
  same applies to `[AsParameters]` on minimal APIs, where a member named in the route template
  fills the route. The tool's input schema stays nested (`request: { isFrom, countryCode, ... }`),
  as before; only the loopback request changed. `[FromQuery(Name = ...)]` on a simple parameter is
  now used as its query key too.
- **Optional parameters are no longer `required`, and calls without them work**
  ([#16](https://github.com/tmatiashvili/McpIt/issues/16)). Every parameter used to be listed
  in `required`, and the MCP SDK refused a call that left one out (`The arguments dictionary is
  missing a value for the required parameter ...`), which the agent saw only as a generic tool
  error. A parameter is now optional when ASP.NET Core treats it so: a default value
  (`string countryCode = ""`, `int page = 1`), a nullable value type (`Guid?`), a nullable
  reference type (`string?`) and, in a `#nullable disable` context, any reference type except a
  `[FromBody]` one. The generated tool parameter gets the same default (or `= null`), so the SDK
  leaves it out of `required`, shows the `default` in the schema and accepts a call without it.
  Route parameters stay required unless the token is `{x?}` or `{x=default}`; `[Required]` and
  `[BindRequired]` always keep a parameter required; a non-nullable value type without a default
  stays required. A null value or a value equal to the declared default is left out of the query
  string, so the endpoint applies its own default. In the generated signature (and so in the
  schema's property order) optional parameters now follow the required ones, which C# requires.

## [1.6.1] - 2026-12-04

### Added

- **`McpEndpointsOptions.ForwardClientAddress`: the MCP caller's IP reaches your endpoints**
  ([#10](https://github.com/tmatiashvili/McpIt/issues/10)). The loopback call arrives from
  `127.0.0.1`, so per-IP rate limiters, IP allow/block lists and audit logs saw every MCP caller
  as localhost, and limiters that exempt loopback let MCP callers bypass brute-force protection.
  With `ForwardClientAddress = true`, McpIt appends the MCP request's
  `Connection.RemoteIpAddress` to `X-Forwarded-For` (after any incoming chain) and passes
  `X-Real-IP` through; `app.UseForwardedHeaders()` then restores the caller as `RemoteIpAddress`
  (loopback is a trusted proxy by default). McpIt does not decide what to trust; that stays with
  `ForwardedHeadersMiddleware`. Off by default; no `BaseAddress` required, since no credentials
  are sent. `X-Forwarded-For`/`X-Real-IP` in `ForwardedHeaders` are not duplicated. The README's
  Authentication section now documents the loopback client IP and `[AllowAnonymous]` tools.

## [1.6.0] - 2026-12-04

### Added

- **`[McpToolBody(typeof(T))]` for actions that read `Request.Body` themselves**
  ([#9](https://github.com/tmatiashvili/McpIt/issues/9)). An action with no `[FromBody]`
  parameter that deserializes the body itself (common with `[RequestSizeLimit]`, content-type
  checks or custom parsing) used to become a tool with an empty input schema, and every call sent
  an empty body. Put `[McpToolBody(typeof(ImportRequest))]` next to `[McpTool]` (on an action, a
  minimal-API handler method or an inline lambda) and the tool gets a `body` argument with
  `ImportRequest`'s schema, sent as the JSON request body exactly like a `[FromBody]` parameter.
  An optional `Description` describes the argument. The body argument is part of the
  `McpItManifest` fingerprint, so it agrees with `tools/list`.
- **`MCPGEN006` (warning)** when `[McpToolBody]` is combined with a request-body parameter; the
  attribute is ignored, since a request carries only one body.
- **`MCPGEN007` (info)** when a POST/PUT/PATCH tool sends no request body, pointing at
  `[McpToolBody]` in case the action reads `Request.Body` itself. Info severity, so it does not
  break builds with `TreatWarningsAsErrors`; many such endpoints legitimately take no body.
### Fixed

- **Derived tool names and titles no longer keep the `Async` suffix**
  ([#8](https://github.com/tmatiashvili/McpIt/issues/8)). An action such as
  `public async Task<IActionResult> GetCountriesAsync()` on a controller with
  `[McpTool(NamePrefix = "catalogue_")]` was listed as `catalogue_getCountriesAsync` /
  "Get Countries Async"; it is now `catalogue_getCountries` / "Get Countries", mirroring MVC's
  `SuppressAsyncSuffixInActionNames`. Applies to controller actions and named minimal-API
  handler methods.

### Changed

- A trailing `Async` is dropped from a **derived** tool name and title only when the method
  returns `Task`, `Task<T>`, `ValueTask` or `ValueTask<T>`; a synchronous `ProcessAsync()` is
  unchanged. An explicit `Name` or `Title` is used as written. If the stripped name would equal
  another tool's name (e.g. `GetCountries()` next to `GetCountriesAsync()`), the stripped tool
  keeps its `Async` suffix and title.
- Affected tools are renamed in `tools/list`, the tool catalog and `McpItManifest.ToolNames`, so
  `McpItManifest.AggregateHash` changes for them. Update clients that call these tools by name
  and refresh any snapshot of the hash after upgrading.

## [1.5.1] - 2026-12-03

### Fixed

- **MVC route tokens are now expanded** ([#7](https://github.com/tmatiashvili/McpIt/issues/7)).
  A controller with `[Route("api/[controller]")]` (the default Web API template) generated tools
  that looped back to `/api/%5Bcontroller%5D/...` and always got a 404. The generator now
  replaces `[controller]` (class name without the `Controller` suffix, or Asp.Versioning's
  `[ControllerName]`), `[action]` (`[ActionName]`, or the method name without the `Async`
  suffix) and `[area]` (`[Area]`), case-insensitively, and unescapes `[[` / `]]`, in both the
  loopback path and the `McpItManifest` route.
- **`[Route]` on a base controller is now honoured.** `RouteAttribute` is inherited in MVC, so
  a route declared on an `ApiControllerBase` now applies to derived controllers' tools.

### Changed

- `McpItManifest.AggregateHash` changes for tools on token-based routes, because the manifest
  now records the real route (e.g. `api/Catalogue/...`) instead of `api/[controller]/...`.
  Refresh any snapshot of the hash after upgrading.

## [1.5.0] - 2026-10-03

### Added

- **Discoverability metadata on `[McpTool]`.** `Category` (a class-level value is the default
  for its actions), `Keywords` (synonyms an agent might use) and `Priority` (ranking tie-break,
  negative values demote).
- **Generated tool catalog.** The generator emits `McpIt.Generated.McpItToolCatalog.Tools`
  (`internal`, one per assembly with tools, nothing emitted when there are none): a build-time
  list of `McpToolDescriptor` for every controller and minimal-API tool. Because it is
  `internal`, pass it directly only from the project that contains the `[McpTool]` endpoints;
  for tools in a class library, expose it from that library (for example a public static
  property returning `McpItToolCatalog.Tools`) and pass that in.
- **Offline tool ranking.** `McpToolRanker.Rank(...)` and the reusable, thread-safe
  `McpToolIndex`: BM25 over name, keywords, title, category, description, route and parameter
  names, with camelCase/snake_case tokenization, light stemming, verb-intent and priority
  boosts. Deterministic, no model or network calls. Typos and true synonyms are not handled;
  declare synonyms with `Keywords`.
- **`search_tools` meta-tool.** `IMcpServerBuilder.WithToolSearch(McpItToolCatalog.Tools)` adds
  a read-only tool agents call with a task description to get the best-matching tools as compact
  JSON. It registers a prebuilt `McpServerTool` instance, with no reflection or type scanning,
  and the runtime library passes the trim and AOT analyzer gate.
- **Agent discovery documents.** `app.MapMcpDiscovery(McpItToolCatalog.Tools, o => ...)` serves
  `/llms.txt`, an MCP Server Card at `/mcp/server-card` (draft SEP-2127 shape) and
  `/.well-known/ai-catalog.json`, built once at startup, with ETag/304, cache and CORS headers.
  Absolute URLs come only from `PublicBaseUrl`, never from the `Host` header. `ServerName` is
  required while the Server Card is enabled (the default); mapping throws without it.
- **Discoverability diagnostics (Info).** `MCPGEN004`: tool description has fewer than four
  words or only repeats the tool's name or title. `MCPGEN005`: tool parameters without a description.

### Changed

- README rewritten for clarity, with an FAQ and a comparison page; added `llms.txt` and
  `llms-full.txt`. Corrected the earlier claim that tool calls run in-process with no HTTP
  self-call: generated tools call the app over a loopback HTTP request. Corrected Native-AOT
  claims: the runtime library passes the trim and AOT analyzers, but generated tools call an
  invoker overload marked `RequiresUnreferencedCode`/`RequiresDynamicCode`, so full Native-AOT
  publishing of generated tools is not supported yet. Also documented that parameter defaults
  are not carried over (every parameter is required in the schema), that `MaxItems` only caps a
  root JSON array, and what the manifest hash does and does not cover.
- NuGet descriptions and tags updated (`native-aot` tag removed).

## [1.4.0] - 2026-06-27

### Added

- **Nested and array field projection.** `[McpToolOutput(Fields = ...)]` now accepts dot-path
  segments (`"customer.name"`) and array element markers (`"lines[].sku"`). Dot paths drill into
  nested objects; array markers project every element of an array down to the named sub-property.
- **`MaxItems` on `[McpToolOutput]`.** Caps how many array elements survive field projection
  before `MaxLength` truncation. Shaping order: project fields, cap items, truncate length.
- **Per-parameter descriptions.** XML `<param name="x">...</param>` doc comments on `[McpTool]`
  actions are emitted as `[Description]` attributes on the generated tool's input parameters
  and surfaced in the MCP `inputSchema` description field.
- **`Title` on `[McpTool]`.** `[McpTool(Title = "Friendly Name")]` sets the MCP tool `title`
  field. When omitted, McpIt derives a title from the method name in title case. All generated
  tools emit `openWorld: false`.
- **OpenTelemetry spans.** McpIt emits `Activity` spans via an `ActivitySource` named `"McpIt"`
  (span name `"mcpit.endpoint.invoke"`) around every loopback call. Tags follow OTel semantic
  conventions: `http.request.method`, `url.path`, `http.response.status_code`. Any exporter
  that subscribes to `"McpIt"` picks them up with no McpIt-specific packages required.
- **AOT-ready body serialization.** `McpEndpointsOptions.SerializerOptions` accepts a
  `JsonSerializerOptions` with a `TypeInfoResolver`. When set, the loopback request-body path
  uses `GetTypeInfo(bodyType)` instead of reflective `JsonSerializer.Serialize`, making it
  Native-AOT and trim safe. Omitting it falls back to reflective serialization (zero-config).
- **Benchmark harness** (`McpIt.Benchmarks`). BenchmarkDotNet micro-benchmarks for output
  shaping, query-string building, and tool-list sizing.
- **AOT publish smoke test** (`McpIt.AotCheck` + `benchmarks/aot-publish-smoke.sh`). Validates
  that `dotnet publish -r linux-x64` with AOT warnings-as-errors and trim analysis passes clean.
- **Per-tool auth scope gate (`RequiredScope`).** `[McpTool(RequiredScope = "scope:name")]` adds
  an OAuth scope check to the generated tool. The check runs before the loopback call using
  `McpScopeGuard.HasScope`; a denied check returns a structured JSON error without invoking the
  endpoint. Matching covers space-delimited `scope` claims and individual `scp`/`scope` claims.
  `IHttpContextAccessor` is injected automatically by `AddMcpEndpoints`.
- **Tool-manifest integrity hash (`McpItManifest` + `MapMcpManifest`).** `McpManifestGenerator`
  emits `McpIt.Generated.McpItManifest` at compile time with three constant members: `AggregateHash`
  (SHA-256 over all tool fingerprints), `Json` (manifest as a JSON string), and `ToolNames` (sorted
  array). `app.MapMcpManifest(McpIt.Generated.McpItManifest.Json)` serves it at `GET /mcp/manifest`.
  Snapshot `AggregateHash` in CI to detect tool-poisoning or unintended drift between deploys.
  v1 fingerprint scope: tool name, description, and parameter surface. `NamePrefix`, API-version
  suffixes, and lambda-handler routes are not reflected in the hash.
- **Minimal-API method-group, `MapGroup`, and inline-lambda support.** The generator handles all
  three minimal-API handler shapes: named method-group handlers, `MapGroup` prefix chains (direct
  chain and variable form, including nested groups), and inline lambdas with `[McpTool]` in the
  lambda attribute list. Inline lambdas previously produced no tool; they now generate a fully
  functional tool whose name is auto-derived as `{verb}_{sanitizedRoute}` (e.g. `get_ping_name`
  for `MapGet("/ping/{name}", [McpTool] (string name) => ...)`). Use `[McpTool(Name = "...")]`
  to override the auto-derived name.
- **Validation-constraint schema.** DataAnnotations on action or handler parameters are now copied
  onto the generated tool's input parameters, and the MCP SDK surfaces them as JSON Schema
  constraints. Supported attributes: `[Range]` (maps to `minimum`/`maximum`), `[StringLength]`
  (maps to `maxLength`, optionally `minLength`), `[MinLength]` (`minLength`), `[MaxLength]`
  (`maxLength`), `[RegularExpression]` (`pattern`), `[Required]` (required parameter). McpIt
  also appends a concise human-readable hint to the parameter description as a belt-and-suspenders
  measure. No configuration is required.
- **Manifest fingerprint enrichment.** `McpItManifest.Json` now includes `"verb"` and `"route"`
  fields per tool entry. `AggregateHash` now covers HTTP verb, combined route (class `[Route]`
  plus method verb-route argument), class-level `NamePrefix`, and API-version suffixes in addition
  to the existing name, description, and parameter surface. Changing a controller route or verb
  now changes `AggregateHash`. Remaining limitation: minimal-API handlers receive empty verb and
  route in the manifest because those values come from the `MapGet`/etc. call syntax and are not
  visible to the attribute-driven pipeline at compile time.

## [1.3.0] - 2026-06-09

### Added

- **Multi-targeting: .NET 8, 9, and 10.** McpIt is now installable on .NET 8 and .NET 9 in
  addition to .NET 10. The source generator loads on .NET 8/9/10 SDK build hosts.
- **Enforced AOT gate.** The library is marked `IsAotCompatible`; the trim and AOT analyzers
  run on every build and surface warnings on user code that would break AOT.

## [1.2.0] - 2026-06-09

### Added

- **Authentication and header forwarding.** `McpEndpointsOptions.ForwardAuthorization` copies
  the incoming `Authorization` header onto each loopback call. `ForwardedHeaders` is a general
  allowlist for additional headers. Both are off by default. Forwarding requires an explicit
  `BaseAddress` to prevent credential leakage to a spoofed `Host` header.
- **`ThrowOnUnsuccessfulResponse`.** When set, non-2xx loopback responses throw
  `McpEndpointInvocationException` (carrying `StatusCode` and `ResponseBody`) instead of
  passing the error body through to the agent as a successful result.

## [1.1.1] - 2026-06-09

### Fixed

- Generator now filters out `CancellationToken` parameters (including nullable `CancellationToken?`)
  before classifying action parameters, eliminating CS0100 "duplicate parameter name" compile
  errors when an action declares a `CancellationToken` argument alongside McpIt-generated ones.

## [1.1.0] - 2026-06-09

### Added

- **Multi-targeting: .NET 8, 9, and 10.** Initial multi-TFM release.

## [1.0.1] - 2026-06-08

### Changed

- Package icon, revamped README, and marketing kit (`docs/marketing/`).

## [1.0.0] - 2026-06-08

Initial release. Build-time Roslyn source generator turning ASP.NET Core controller actions and
minimal-API endpoints into MCP tools via `[McpTool]` and `[McpToolOutput]` attributes. Includes
the `mcp-token-report` CLI tool for offline token-cost analysis.
