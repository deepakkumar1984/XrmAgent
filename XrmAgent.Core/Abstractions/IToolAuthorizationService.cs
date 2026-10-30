using XrmAgent.Core.Models;

namespace XrmAgent.Core.Abstractions;

/// <summary>Authorizes the trusted caller and environment for a specific tool invocation.</summary>
public interface IToolAuthorizationService
{
    /// <summary>
    /// Determines whether a tool may be disclosed to the caller for routing or API discovery.
    /// </summary>
    /// <remarks>
    /// A successful result here does not replace the required execution-time check performed by
    /// <see cref="AuthorizeAsync"/>.
    /// </remarks>
    Task<bool> IsAuthorizedAsync(
        ToolDescriptor tool,
        PluginExecutionContext context,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Throws or returns a controlled authorization failure when the operation is not permitted.
    /// This check must run immediately before dispatch, not only while tools are routed.
    /// </summary>
    Task AuthorizeAsync(
        ToolDescriptor tool,
        PluginExecutionContext context,
        CancellationToken cancellationToken = default);
}
