using System;

namespace McpIt;

/// <summary>
/// Declares the JSON request body of an MCP tool whose action (or minimal-API handler) reads
/// <c>Request.Body</c> itself instead of binding a <c>[FromBody]</c> parameter, for example to
/// apply <c>[RequestSizeLimit]</c>, check the content type or use custom parsing.
/// <para>
/// Without it such an action becomes a tool with an empty input schema, and every call sends an
/// empty body. With it, the generated tool gets a <c>body</c> argument whose schema is that of
/// <see cref="BodyType"/>, and sends it as the JSON request body, exactly as for a
/// <c>[FromBody]</c> parameter.
/// </para>
/// <para>
/// Place it next to <c>[McpTool]</c> on the action, handler method or lambda. If the action
/// already has a request-body parameter, the attribute is ignored and the generator reports
/// MCPGEN006, since a request can only carry one body.
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class McpToolBodyAttribute : Attribute
{
    /// <summary>
    /// Declares the request body type of the tool.
    /// </summary>
    /// <param name="bodyType">The type the action deserializes from the request body.</param>
    public McpToolBodyAttribute(Type bodyType)
    {
        BodyType = bodyType;
    }

    /// <summary>
    /// The type the action deserializes from the request body. Its JSON schema becomes the
    /// schema of the tool's <c>body</c> argument.
    /// </summary>
    public Type BodyType { get; }

    /// <summary>
    /// Optional description of the <c>body</c> argument shown to the model in the tool's input
    /// schema. Without it, MCPGEN005 lists <c>body</c> as an undescribed parameter.
    /// </summary>
    public string? Description { get; set; }
}
