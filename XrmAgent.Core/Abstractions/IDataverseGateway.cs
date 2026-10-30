using XrmAgent.Core.Models;

namespace XrmAgent.Core.Abstractions;

/// <summary>
/// Isolates plugin business logic from Dataverse SDK types and connection details.
/// </summary>
public interface IDataverseGateway
{
    /// <summary>Runs a bounded, approved read query in the trusted execution context.</summary>
    Task<ToolResult> QueryAsync(
        DataverseQuery query,
        PluginExecutionContext context,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs an explicitly supported command. Implementations must reject unknown command names
    /// rather than forwarding arbitrary SDK requests.
    /// </summary>
    Task<ToolResult> ExecuteAsync(
        DataverseCommand command,
        PluginExecutionContext context,
        CancellationToken cancellationToken = default);
}
