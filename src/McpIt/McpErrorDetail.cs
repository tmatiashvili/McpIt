namespace McpIt;

/// <summary>
/// How much of a failed (non-2xx) endpoint answer a generated tool shows the agent.
/// Set through <see cref="McpEndpointsOptions.ErrorDetail"/>.
/// </summary>
public enum McpErrorDetail
{
    /// <summary>
    /// Only that the call failed, without status code or body. For apps that do not want to reveal
    /// anything about their errors to the agent.
    /// </summary>
    None = 0,

    /// <summary>The status code and reason phrase, for example <c>HTTP 404 Not Found</c>.</summary>
    Status = 1,

    /// <summary>
    /// The status code, reason phrase and the response body, capped at
    /// <see cref="McpEndpointsOptions.MaxErrorBodyLength"/> characters, for example
    /// <c>HTTP 400 Bad Request: {"detail":"month must be 1-12"}</c>. The default: a validation
    /// message or a problem detail is what lets the agent correct its call.
    /// </summary>
    StatusAndBody = 2,
}
