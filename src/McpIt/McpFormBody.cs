using System;
using System.Collections;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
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
    /// not a valid MIME type, or the files are larger than <paramref name="maxUploadBytes"/>. The
    /// MCP SDK returns the message to the agent as a tool error.
    /// </exception>
    public MultipartFormDataContent ToMultipartContent(long maxUploadBytes = DefaultMaxUploadBytes)
    {
        // Check sizes and formats first, so nothing is decoded (or allocated) for a call that fails.
        var prepared = new (string Name, string FileName, string ContentType, string Base64, int Length)[_files.Count];
        long total = 0;
        for (var i = 0; i < _files.Count; i++)
        {
            var (name, file) = (_files[i].Key, _files[i].Value);
            var (base64, dataUrlType) = SplitDataUrl(name, file.ContentBase64 ?? string.Empty);
            var length = DecodedLength(name, base64);
            total += length;
            if (total > maxUploadBytes)
                throw new McpException(
                    $"The uploaded files are larger than the {maxUploadBytes} bytes this server accepts in one call " +
                    "(McpEndpointsOptions.MaxUploadBytes). Send a smaller file.");
            prepared[i] = (name, SafeFileName(file.FileName), ContentTypeOf(name, file.ContentType, dataUrlType), base64, length);
        }

        var content = new MultipartFormDataContent();
        try
        {
            foreach (var field in _fields)
                content.Add(new StringContent(field.Value, Encoding.UTF8), field.Key);

            foreach (var file in prepared)
            {
                var bytes = new byte[file.Length];
                if (!Convert.TryFromBase64String(file.Base64, bytes, out var written) || written != file.Length)
                    throw InvalidBase64(file.Name);
                var part = new ByteArrayContent(bytes);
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
