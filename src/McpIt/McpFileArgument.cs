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
    /// type of a <c>data:</c> URL in <see cref="ContentBase64"/>, otherwise
    /// <c>application/octet-stream</c>.
    /// </summary>
    [Description("MIME type, e.g. \"application/pdf\". Optional; defaults to application/octet-stream.")]
    public string? ContentType { get; set; }

    /// <summary>
    /// The file's bytes, base64-encoded. A <c>data:&lt;type&gt;;base64,...</c> URL is accepted too.
    /// The decoded size of all files in one call is limited by
    /// <see cref="McpEndpointsOptions.MaxUploadBytes"/>.
    /// </summary>
    [Description("The file content, base64-encoded.")]
    [JsonRequired]
    public string ContentBase64 { get; set; } = string.Empty;
}
