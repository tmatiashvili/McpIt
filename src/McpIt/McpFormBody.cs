using System;
using System.Buffers;
using System.Collections;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol;

namespace McpIt;

/// <summary>
/// A <c>multipart/form-data</c> request body: form fields and files, in the names model binding
/// reads them by. Generated tools pass one as the <c>body</c> of
/// <see cref="IMcpEndpointInvoker.InvokeToolAsync"/> (with <c>bodyType</c>
/// <c>typeof(McpFormBody)</c>) for actions that take <c>IFormFile</c>, <c>IFormFileCollection</c>
/// or <c>[FromForm]</c> arguments; <see cref="HttpClientMcpEndpointInvoker"/> sends it with
/// <see cref="ToMultipartContent"/> instead of serializing it to JSON.
/// </summary>
/// <remarks>
/// Building the body records values only; the base64 content of files is checked and decoded by
/// <see cref="ToMultipartContent"/>. Plain <c>[FromForm]</c> posts without files are sent as
/// <c>multipart/form-data</c> too, which MVC and minimal APIs bind like
/// <c>application/x-www-form-urlencoded</c>.
/// </remarks>
public sealed class McpFormBody
{
    /// <summary>Default for <see cref="McpEndpointsOptions.MaxUploadBytes"/>: 10 MiB.</summary>
    public const long DefaultMaxUploadBytes = 10L * 1024 * 1024;

    private const int MaxFileNameLength = 255;
    private const string DefaultContentType = "application/octet-stream";

    private readonly List<KeyValuePair<string, string>> _fields = new();
    private readonly List<KeyValuePair<string, McpFileArgument>> _files = new();

    /// <summary>Form fields (name, invariant-culture value), in the order they were added.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Fields => _fields;

    /// <summary>Files (part name, file), in the order they were added.</summary>
    public IReadOnlyList<KeyValuePair<string, McpFileArgument>> Files => _files;

    /// <summary>
    /// Adds a form field. Nothing is added for <c>null</c>; a collection (other than a string) adds
    /// the name once per non-null item, as model binding reads repeated keys. Values are formatted
    /// with the invariant culture (dates in round-trip <c>O</c> format, booleans as
    /// <c>true</c>/<c>false</c>).
    /// </summary>
    /// <returns>This instance, for chaining.</returns>
    public McpFormBody AddField(string name, object? value)
    {
        if (name is null) throw new ArgumentNullException(nameof(name));
        if (value is null) return this;
        if (value is not string && value is IEnumerable items)
        {
            foreach (var item in items)
                if (item is not null) _fields.Add(new(name, QueryStringBuilder.Format(item)));
            return this;
        }
        _fields.Add(new(name, QueryStringBuilder.Format(value)));
        return this;
    }

    /// <summary>Adds a file part named <paramref name="name"/>. Nothing is added for <c>null</c>.</summary>
    /// <returns>This instance, for chaining.</returns>
    public McpFormBody AddFile(string name, McpFileArgument? file)
    {
        if (name is null) throw new ArgumentNullException(nameof(name));
        if (file is not null) _files.Add(new(name, file));
        return this;
    }

    /// <summary>
    /// Adds one file part named <paramref name="name"/> per non-null file, as model binding reads an
    /// <c>IFormFileCollection</c>, <c>IFormFile[]</c> or <c>List&lt;IFormFile&gt;</c>.
    /// </summary>
    /// <returns>This instance, for chaining.</returns>
    public McpFormBody AddFiles(string name, IEnumerable<McpFileArgument?>? files)
    {
        if (name is null) throw new ArgumentNullException(nameof(name));
        if (files is null) return this;
        foreach (var file in files)
            if (file is not null) _files.Add(new(name, file));
        return this;
    }

    /// <summary>
    /// (1.8.0+) Adds the parts of a collection of objects under indexed names, as model binding reads
    /// a <c>List&lt;Item&gt;</c> or <c>Item[]</c> member of a <c>[FromForm]</c> model:
    /// <paramref name="addItem"/> is called with <c>name[0]</c>, <c>name[1]</c>, ... and adds that
    /// item's parts (<c>name[0].Title</c>, <c>name[0].File</c>). Null items are skipped without
    /// leaving a gap in the indexes, since model binding stops at the first missing index.
    /// </summary>
    /// <returns>This instance, for chaining.</returns>
    public McpFormBody AddItems<T>(string name, IEnumerable<T?>? items, Action<McpFormBody, string, T> addItem)
        where T : class
    {
        if (name is null) throw new ArgumentNullException(nameof(name));
        if (addItem is null) throw new ArgumentNullException(nameof(addItem));
        if (items is null) return this;
        var index = 0;
        foreach (var item in items)
        {
            if (item is null) continue;
            addItem(this, name + "[" + index.ToString(CultureInfo.InvariantCulture) + "]", item);
            index++;
        }
        return this;
    }

    /// <summary>
    /// Builds the <c>multipart/form-data</c> content: one text part per field, then one file part
    /// per file with its file name and content type.
    /// </summary>
    /// <param name="maxUploadBytes">
    /// Largest total decoded size of all files, in bytes (see
    /// <see cref="McpEndpointsOptions.MaxUploadBytes"/>). Checked from the base64 length before any
    /// file is decoded.
    /// </param>
    /// <exception cref="McpException">
    /// A file's content is not valid base64 (or a non-base64 <c>data:</c> URL), its content type is
    /// not a valid MIME type, the files are larger than <paramref name="maxUploadBytes"/>, a file
    /// has both or neither of <c>contentBase64</c> and <c>resourceUri</c>, or a file names a
    /// <see cref="McpFileArgument.ResourceUri"/> (this overload has no resolver; use
    /// <see cref="ToMultipartContentAsync"/>). The MCP SDK returns the message to the agent as a tool
    /// error.
    /// </exception>
    public MultipartFormDataContent ToMultipartContent(long maxUploadBytes = DefaultMaxUploadBytes)
        => Build(Prepare(maxUploadBytes, resolverEnabled: false, out _));

    /// <summary>
    /// (1.8.0+) Builds the <c>multipart/form-data</c> content as <see cref="ToMultipartContent"/> does,
    /// and reads files given by <see cref="McpFileArgument.ResourceUri"/> through
    /// <see cref="McpEndpointsOptions.FileResolver"/>. Resolved content is read up to the remaining
    /// <see cref="McpEndpointsOptions.MaxUploadBytes"/> (at most one byte past it, to detect an
    /// oversized file) and sent as is, without base64.
    /// </summary>
    /// <param name="options">
    /// <see cref="McpEndpointsOptions.MaxUploadBytes"/>, <see cref="McpEndpointsOptions.FileResolver"/>
    /// and <see cref="McpEndpointsOptions.FileResolveTimeout"/> apply.
    /// </param>
    /// <param name="httpContext">The incoming MCP request, passed to the resolver; <c>null</c> outside one.</param>
    /// <param name="cancellationToken">Cancels resolving and reading.</param>
    /// <exception cref="McpException">
    /// As for <see cref="ToMultipartContent"/>; also when resource URIs are used without a resolver,
    /// a URI is not absolute, the resolver returns <c>null</c>, throws or times out, or the resolved
    /// content is too large. Messages never include a resolver exception's message.
    /// </exception>
    public async Task<MultipartFormDataContent> ToMultipartContentAsync(
        McpEndpointsOptions options, HttpContext? httpContext = null, CancellationToken cancellationToken = default)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        var max = options.MaxUploadBytes;
        var prepared = Prepare(max, options.FileResolver is not null, out var total);

        foreach (var file in prepared)
        {
            if (file.ResourceUri is not { } uri) continue;
            var argument = file.Argument;
            var context = new McpFileResolveContext(file.Name, argument, max - total, httpContext);
            var (bytes, length, resolvedName, resolvedType) = await ResolveAsync(
                options.FileResolver!, uri, context, max, options.FileResolveTimeout, cancellationToken).ConfigureAwait(false);
            total += length;
            file.Bytes = bytes;
            file.Length = length;
            file.FileName = SafeFileName(string.IsNullOrWhiteSpace(argument.FileName) ? resolvedName : argument.FileName);
            file.ContentType = ContentTypeOf(file.Name, argument.ContentType, resolvedType);
        }
        return Build(prepared);
    }

    // A file part before it is built: base64 text to decode, or bytes a resolver returned.
    private sealed class PreparedFile
    {
        public PreparedFile(string name, McpFileArgument argument) => (Name, Argument) = (name, argument);
        public string Name { get; }
        public McpFileArgument Argument { get; }
        public Uri? ResourceUri { get; set; }
        public string FileName { get; set; } = string.Empty;
        public string ContentType { get; set; } = DefaultContentType;
        public string? Base64 { get; set; }
        public byte[]? Bytes { get; set; }
        public int Length { get; set; }
    }

    // Checks every file's shape, formats and base64 sizes first, so nothing is decoded, resolved or
    // allocated for a call that fails.
    private PreparedFile[] Prepare(long maxUploadBytes, bool resolverEnabled, out long base64Total)
    {
        var prepared = new PreparedFile[_files.Count];
        long total = 0;
        for (var i = 0; i < _files.Count; i++)
        {
            var (name, file) = (_files[i].Key, _files[i].Value);
            var entry = prepared[i] = new PreparedFile(name, file);
            var hasUri = !string.IsNullOrWhiteSpace(file.ResourceUri);
            if (hasUri && !string.IsNullOrEmpty(file.ContentBase64))
                throw new McpException(
                    $"The file '{name}' has both contentBase64 and resourceUri. Send exactly one of them.");
            if (hasUri)
            {
                if (!resolverEnabled)
                    throw new McpException(
                        $"The file '{name}' names a resourceUri, but this server does not accept resource URIs " +
                        "(McpEndpointsOptions.FileResolver is not set). Send the file's bytes base64-encoded in contentBase64.");
                if (!Uri.TryCreate(file.ResourceUri!.Trim(), UriKind.Absolute, out var uri))
                    throw new McpException($"The resourceUri of file '{name}' is not an absolute URI.");
                entry.ResourceUri = uri;
                continue;
            }
            if (file.ContentBase64 is null)
                throw new McpException(
                    $"The file '{name}' has no content. Send the file's bytes base64-encoded in contentBase64" +
                    (resolverEnabled ? " or name it with resourceUri." : "."));

            var (base64, dataUrlType) = SplitDataUrl(name, file.ContentBase64);
            var length = DecodedLength(name, base64);
            total += length;
            if (total > maxUploadBytes) throw TooLarge(maxUploadBytes);
            entry.Base64 = base64;
            entry.Length = length;
            entry.FileName = SafeFileName(file.FileName);
            entry.ContentType = ContentTypeOf(name, file.ContentType, dataUrlType);
        }
        base64Total = total;
        return prepared;
    }

    private MultipartFormDataContent Build(PreparedFile[] prepared)
    {
        var content = new MultipartFormDataContent();
        try
        {
            foreach (var field in _fields)
                content.Add(new StringContent(field.Value, Encoding.UTF8), field.Key);

            foreach (var file in prepared)
            {
                var bytes = file.Bytes;
                if (bytes is null)
                {
                    bytes = new byte[file.Length];
                    if (!Convert.TryFromBase64String(file.Base64!, bytes, out var written) || written != file.Length)
                        throw InvalidBase64(file.Name);
                }
                var part = new ByteArrayContent(bytes, 0, file.Length);
                part.Headers.ContentType = MediaTypeHeaderValue.Parse(file.ContentType);
                content.Add(part, file.Name, file.FileName);
            }
            return content;
        }
        catch
        {
            content.Dispose();
            throw;
        }
    }

    // Calls the resolver and reads its content, at most one byte past what is left of the limit.
    // Only the caller's cancellation propagates as such; a timeout, null, an exception or too much
    // content become McpExceptions with a fixed message (an McpException from the resolver passes).
    private static async Task<(byte[] Bytes, int Length, string? FileName, string? ContentType)> ResolveAsync(
        McpFileResolver resolver, Uri uri, McpFileResolveContext context, long maxUploadBytes, TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var name = context.PartName;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (timeout != Timeout.InfiniteTimeSpan) cts.CancelAfter(timeout);
        try
        {
            var file = await resolver(uri, context, cts.Token).ConfigureAwait(false)
                ?? throw new McpException($"The resourceUri of file '{name}' was not found or is not allowed on this server.");
            await using (file.ConfigureAwait(false))
            {
                var limit = Math.Min(context.MaxBytes, Array.MaxLength - 1L);
                if (file.Length > context.MaxBytes) throw TooLarge(maxUploadBytes);

                using var buffer = new MemoryStream(file.Length is { } known && known <= limit ? (int)known : 0);
                var chunk = ArrayPool<byte>.Shared.Rent(81920);
                try
                {
                    while (true)
                    {
                        var toRead = (int)Math.Min(chunk.Length, limit - buffer.Length + 1);
                        var read = await file.Content.ReadAsync(chunk.AsMemory(0, toRead), cts.Token).ConfigureAwait(false);
                        if (read == 0) break;
                        buffer.Write(chunk, 0, read);
                        if (buffer.Length > limit) throw TooLarge(maxUploadBytes);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(chunk);
                }
                return (buffer.GetBuffer(), (int)buffer.Length, file.FileName, file.ContentType);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex) when (cts.IsCancellationRequested)
        {
            throw new McpException(
                $"Reading the file '{name}' from its resourceUri took longer than {timeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)} seconds " +
                "(McpEndpointsOptions.FileResolveTimeout).", ex);
        }
        catch (McpException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The resolver's message can carry paths, hosts or credentials: the agent gets a fixed one.
            throw new McpException($"The file '{name}' could not be read from its resourceUri.", ex);
        }
    }

    private static McpException TooLarge(long maxUploadBytes) =>
        new($"The uploaded files are larger than the {maxUploadBytes} bytes this server accepts in one call " +
            "(McpEndpointsOptions.MaxUploadBytes). Send a smaller file.");

    // "data:<type>;base64,<data>" -> (<data>, <type>); anything else is taken as plain base64.
    private static (string Base64, string? MediaType) SplitDataUrl(string name, string value)
    {
        if (!value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return (value, null);
        var comma = value.IndexOf(',');
        if (comma < 0)
            throw InvalidBase64(name);
        var header = value.Substring(5, comma - 5);
        if (!header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
            throw new McpException(
                $"The file '{name}' is a data: URL without ';base64'. Send the content base64-encoded.");
        var mediaType = header.Substring(0, header.Length - ";base64".Length);
        return (value.Substring(comma + 1), mediaType.Length == 0 ? null : mediaType);
    }

    // Exact decoded size of a base64 string (whitespace ignored, as Convert does), without decoding it.
    private static int DecodedLength(string name, string base64)
    {
        long chars = 0;
        var padding = 0;
        foreach (var c in base64)
        {
            if (c is ' ' or '\t' or '\r' or '\n') continue;
            chars++;
            if (c == '=') padding++;
            else if (padding > 0) throw InvalidBase64(name);
        }
        if (chars % 4 != 0 || padding > 2) throw InvalidBase64(name);
        var length = chars / 4 * 3 - padding;
        return length > int.MaxValue ? int.MaxValue : (int)length;
    }

    private static McpException InvalidBase64(string name) =>
        new($"The content of file '{name}' is not valid base64. Send the file's bytes base64-encoded in contentBase64.");

    private static string ContentTypeOf(string name, string? contentType, string? dataUrlType)
    {
        var value = string.IsNullOrWhiteSpace(contentType) ? dataUrlType ?? DefaultContentType : contentType!.Trim();
        if (!MediaTypeHeaderValue.TryParse(value, out var parsed) || parsed.MediaType is null || parsed.MediaType.IndexOf('/') <= 0)
            throw new McpException($"The content type '{value}' of file '{name}' is not a valid MIME type (e.g. application/pdf).");
        return value;
    }

    // The name the endpoint sees: no directory part, no control characters or quotes, at most 255
    // characters; "file" when nothing is left. Endpoints must still treat it as untrusted.
    internal static string SafeFileName(string? fileName)
    {
        var name = fileName ?? string.Empty;
        var slash = name.LastIndexOfAny(new[] { '/', '\\' });
        if (slash >= 0) name = name.Substring(slash + 1);

        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
            if (!char.IsControl(c) && c != '"') sb.Append(c);
        name = sb.ToString().Trim();
        if (name is "." or "..") name = string.Empty;
        if (name.Length > MaxFileNameLength) name = name.Substring(0, MaxFileNameLength);
        return name.Length == 0 ? "file" : name;
    }
}
