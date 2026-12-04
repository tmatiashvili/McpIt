using System.ComponentModel;
using System.Text.Json.Serialization;

namespace McpIt;

/// <summary>
/// A file the agent passes to a tool whose endpoint takes an upload (<c>IFormFile</c>,
/// <c>IFormFileCollection</c>, <c>IFormFile[]</c>, <c>List&lt;IFormFile&gt;</c> or a
/// <c>[FromForm]</c> model with file properties). Generated tools use this type for those
/// arguments, so the tool's input schema asks for a name, a MIME type and base64 content instead
/// of describing the <c>IFormFile</c> interface; the loopback call sends it as a
/// <c>multipart/form-data</c> file part (see <see cref="McpFormBody"/>).
/// <para>
/// The content comes from exactly one of <see cref="ContentBase64"/> or (1.8.0+)
/// <see cref="ResourceUri"/>. The input schema lists both as optional, because a JSON schema built
/// from a .NET type cannot say "one of"; the property descriptions tell the agent, and the call
/// fails with a tool error when both or neither are given.
/// </para>
/// </summary>
public sealed class McpFileArgument
{
    /// <summary>
    /// The file name the endpoint sees as <c>IFormFile.FileName</c>. Directory parts and control
    /// characters are removed before sending; an empty name becomes <c>file</c>. Treat it as
    /// untrusted in the endpoint, as with any upload.
    /// </summary>
    [Description("File name including its extension, e.g. \"invoice.pdf\".")]
    [JsonRequired]
    public string FileName { get; set; } = string.Empty;

    /// <summary>
    /// The MIME type the endpoint sees as <c>IFormFile.ContentType</c>. Optional; defaults to the
    /// type of a <c>data:</c> URL in <see cref="ContentBase64"/>, or the type the
    /// <see cref="McpEndpointsOptions.FileResolver"/> reports for a <see cref="ResourceUri"/>,
    /// otherwise <c>application/octet-stream</c>.
    /// </summary>
    [Description("MIME type, e.g. \"application/pdf\". Optional; defaults to application/octet-stream.")]
    public string? ContentType { get; set; }

    /// <summary>
    /// The file's bytes, base64-encoded. A <c>data:&lt;type&gt;;base64,...</c> URL is accepted too.
    /// The decoded size of all files in one call is limited by
    /// <see cref="McpEndpointsOptions.MaxUploadBytes"/>. Give this or <see cref="ResourceUri"/>, not
    /// both; an empty string is an empty file.
    /// </summary>
    [Description("The file content, base64-encoded. Give either contentBase64 or resourceUri, not both.")]
    public string? ContentBase64 { get; set; }

    /// <summary>
    /// (1.8.0+) A URI the server reads the file from instead of <see cref="ContentBase64"/>, so a
    /// large file does not pass through the model's context as base64. Works only when the app sets
    /// <see cref="McpEndpointsOptions.FileResolver"/>; McpIt itself never fetches a URI. Otherwise
    /// the call fails with a tool error saying resource URIs are not enabled. The resolved content
    /// counts toward <see cref="McpEndpointsOptions.MaxUploadBytes"/>.
    /// </summary>
    [Description("Optional, instead of contentBase64: a URI of the file (e.g. an MCP resource URI) for servers that accept them.")]
    public string? ResourceUri { get; set; }
}
