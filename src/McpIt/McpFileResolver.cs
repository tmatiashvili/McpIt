using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace McpIt;

/// <summary>
/// (1.8.0+) Reads the file an agent names by <see cref="McpFileArgument.ResourceUri"/>. Set one as
/// <see cref="McpEndpointsOptions.FileResolver"/> to accept resource URIs; without one they are
/// refused.
/// </summary>
/// <param name="uri">The absolute URI the agent sent. Untrusted input.</param>
/// <param name="context">The upload the URI belongs to and the MCP request it came with.</param>
/// <param name="cancellationToken">
/// Cancelled when the MCP request is cancelled or <see cref="McpEndpointsOptions.FileResolveTimeout"/>
/// elapses.
/// </param>
/// <returns>
/// The file, or <c>null</c> when the URI is unknown or not allowed (the agent gets a tool error
/// saying the resource was not found or is not allowed).
/// </returns>
/// <remarks>
/// The resolver decides what may be read. McpIt never fetches a URI itself, and a resolver that
/// fetches arbitrary URLs would let any agent make the server request internal addresses (SSRF):
/// accept only the schemes and hosts (or ids) you mean to serve, and check that the caller
/// (<see cref="McpFileResolveContext.HttpContext"/>'s user) may read that file. An exception other
/// than <see cref="ModelContextProtocol.McpException"/> reaches the agent as a generic "could not
/// be read" error without its message; throw <see cref="ModelContextProtocol.McpException"/> to
/// give the agent a specific reason.
/// </remarks>
public delegate ValueTask<McpResolvedFile?> McpFileResolver(
    Uri uri, McpFileResolveContext context, CancellationToken cancellationToken);

/// <summary>(1.8.0+) What a <see cref="McpFileResolver"/> is asked to read, and for whom.</summary>
public sealed class McpFileResolveContext
{
    /// <summary>Creates a context.</summary>
    /// <param name="partName">The multipart part name the file is sent as.</param>
    /// <param name="file">The file argument as the agent sent it.</param>
    /// <param name="maxBytes">How many bytes the file may have.</param>
    /// <param name="httpContext">The incoming MCP request, or <c>null</c>.</param>
    public McpFileResolveContext(string partName, McpFileArgument file, long maxBytes, HttpContext? httpContext)
    {
        PartName = partName ?? throw new ArgumentNullException(nameof(partName));
        File = file ?? throw new ArgumentNullException(nameof(file));
        MaxBytes = maxBytes;
        HttpContext = httpContext;
    }

    /// <summary>The multipart part name the file is sent as (e.g. <c>file</c> or <c>Items[0].File</c>).</summary>
    public string PartName { get; }

    /// <summary>The file argument as the agent sent it (file name, content type, resource URI).</summary>
    public McpFileArgument File { get; }

    /// <summary>
    /// How many bytes this file may have: <see cref="McpEndpointsOptions.MaxUploadBytes"/> less the
    /// files before it in the same call. Larger content fails the call; a resolver that knows the
    /// size can refuse early.
    /// </summary>
    public long MaxBytes { get; }

    /// <summary>
    /// The incoming MCP request, when the tool runs inside one: its <c>User</c> for authorization,
    /// its <c>RequestServices</c> for scoped services. <c>null</c> outside an HTTP request.
    /// </summary>
    public HttpContext? HttpContext { get; }

    /// <summary>The MCP request's scoped services (<c>HttpContext.RequestServices</c>), or <c>null</c>.</summary>
    public IServiceProvider? Services => HttpContext?.RequestServices;
}

/// <summary>
/// (1.8.0+) A file a <see cref="McpFileResolver"/> found. McpIt reads <see cref="Content"/> up to the
/// remaining <see cref="McpEndpointsOptions.MaxUploadBytes"/> (never more than one byte past it)
/// and then disposes it.
/// </summary>
public sealed class McpResolvedFile : IAsyncDisposable
{
    /// <summary>A file whose content is read from <paramref name="content"/>.</summary>
    public McpResolvedFile(Stream content)
    {
        Content = content ?? throw new ArgumentNullException(nameof(content));
    }

    /// <summary>A file whose content is <paramref name="content"/>.</summary>
    public McpResolvedFile(byte[] content)
        : this(new MemoryStream(content ?? throw new ArgumentNullException(nameof(content)), writable: false))
    {
        Length = content.Length;
    }

    /// <summary>The file's bytes. Read once, from its current position, then disposed.</summary>
    public Stream Content { get; }

    /// <summary>The file's MIME type, used when the agent gave no <see cref="McpFileArgument.ContentType"/>.</summary>
    public string? ContentType { get; init; }

    /// <summary>The file's name, used when the agent's <see cref="McpFileArgument.FileName"/> is empty.</summary>
    public string? FileName { get; init; }

    /// <summary>
    /// The size in bytes, when known. A size over the limit fails the call before anything is read;
    /// the limit is enforced while reading either way.
    /// </summary>
    public long? Length { get; init; }

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => Content.DisposeAsync();
}
