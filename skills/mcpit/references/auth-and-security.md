# Auth and security with McpIt

## Why protected endpoints return 401

Generated tools call the endpoint through a loopback HTTP request. By default that request
carries no headers, so `[Authorize]` endpoints reject it. Forward what the MCP client sent:

```csharp
builder.Services.AddMcpEndpoints(options =>
{
    options.BaseAddress = new Uri("https://localhost:5001/"); // required when forwarding
    options.ForwardAuthorization = true;                      // copy the Authorization header
    options.ForwardedHeaders.Add("X-Api-Key");                // and others by name
});
```

- Forwarding only works when the MCP client authenticated to `/mcp` itself, so there is a header
  to copy. Protect the MCP endpoint, e.g. `app.MapMcp("/mcp").RequireAuthorization();`.
- **`BaseAddress` is mandatory when forwarding.** Without it, the loopback host comes from the
  client-controlled `Host` header, which could send credentials to a spoofed host, so startup
  throws. Set it to the app's own trusted address, read from configuration in production.
- For service-to-service credentials that do not depend on the caller, register a
  `DelegatingHandler` on the typed `IMcpEndpointInvoker` HttpClient instead of forwarding.

## Client IP for rate limits and IP rules

The loopback request comes from `127.0.0.1`/`::1`, so per-IP rate limiters, IP allow/block lists
and audit logs see every MCP caller as localhost (and limiters that exempt loopback stop
throttling them). Turn on `ForwardClientAddress` (1.6.1+) and let the app trust loopback as a proxy:

```csharp
builder.Services.AddMcpEndpoints(o => o.ForwardClientAddress = true);
builder.Services.Configure<ForwardedHeadersOptions>(o =>
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor); // loopback is a KnownProxy by default
app.UseForwardedHeaders();                                 // before rate limiting / auth / logging
```

- Appends the MCP request's `Connection.RemoteIpAddress` to `X-Forwarded-For`
  (`<incoming chain>, <remote ip>`) and passes `X-Real-IP` through. Trust stays with
  `ForwardedHeadersMiddleware` (`KnownProxies`/`KnownNetworks`); keep loopback in them if you
  replace the defaults.
- Off by default. Does not require `BaseAddress` (no credentials are sent). Supersedes
  `X-Forwarded-For`/`X-Real-IP` in `ForwardedHeaders`, so values are not duplicated.
- No HttpContext or unknown remote address: nothing is added.
- Exposing `[AllowAnonymous]` actions (login, password reset) as tools: enable it first, or
  their IP throttling does not apply to MCP callers.

## What the agent sees on failures

- A non-2xx answer is a tool error (`isError: true`): `HTTP 400 Bad Request: <body>`, body capped
  at `MaxErrorBodyLength` (2000). In 1.6.1 and earlier it was returned as a normal result unless
  `ThrowOnUnsuccessfulResponse` was set.
- Error pages with internals: `options.ErrorDetail = McpErrorDetail.Status` (status only) or
  `McpErrorDetail.None`.
- `options.ThrowOnUnsuccessfulResponse = true` throws `McpEndpointInvocationException` for server-side
  code; it is an `McpException`, so the agent still gets the `ErrorDetail` text.
- Images, audio and files come back as MCP image/audio/resource content up to `MaxBinaryBytes`
  (1 MiB); `MaxBinaryBytes = 0` returns a one-line description instead.
- Uploads: `options.MaxUploadBytes` (default 10 MiB) caps the decoded files of one call, checked
  before decoding. File names lose directory parts and control characters, but the endpoint must
  still treat `IFormFile.FileName` as untrusted. Minimal-API form handlers need
  `.DisableAntiforgery()` (the loopback call has no antiforgery token).
- Uploads by resource URI (1.8.0+): `options.FileResolver = (uri, ctx, ct) => ...` reads files
  agents name with `resourceUri`. McpIt never fetches URIs itself; unset (the default), a
  `resourceUri` is a tool error. The resolver is the allow-list and owns the SSRF risk: accept only
  your own scheme/host/ids, never hand the URI to an `HttpClient` unchecked (internal addresses,
  cloud metadata), and check `ctx.HttpContext.User` may read the file. Return `null` for anything
  else. Resolved content counts toward `MaxUploadBytes` and is read at most one byte past the
  limit; `FileResolveTimeout` (30 s) bounds each file. Resolver exceptions reach the agent as a
  fixed "could not be read" message (no exception text); throw `McpException` for a specific one.
- Slow endpoints: `options.Timeout` (default 100 s), or per tool `[McpTool(TimeoutSeconds = n)]`
  (1.8.0+; capped by `options.Timeout`, so raise that or set `Timeout.InfiniteTimeSpan` for longer
  values). A timed-out write may still commit; make slow writes idempotent before letting agents
  retry them.

## Per-tool scope gate

```csharp
/// <summary>Cancels an order. Requires the "orders:write" scope.</summary>
[HttpDelete("{id}")]
[McpTool(Name = "cancelOrder", AllowDestructive = true, RequiredScope = "orders:write")]
public ActionResult<Order> CancelOrder(int id) { ... }
```

- Reads `scope` and `scp` claims, splits on spaces, exact match.
- With JwtBearer, set `options.MapInboundClaims = false`, otherwise `scp` is renamed to a URI
  claim type the gate does not read.
- On failure the tool returns
  `{"error":"forbidden","tool":"cancelOrder","requiredScope":"orders:write"}` without calling the
  endpoint.

## Checklist before exposing a write endpoint

1. The user explicitly agreed the agent may perform this action.
2. The endpoint already enforces authorization for normal HTTP callers. McpIt does not bypass it.
3. Consider `RequiredScope` so only agents granted that scope can use the tool.
4. The description says plainly what the action changes and that it cannot be undone, if so.
5. `[McpToolOutput]` keeps sensitive response fields (emails, tokens, internal ids) away from
   the model where they are not needed.
