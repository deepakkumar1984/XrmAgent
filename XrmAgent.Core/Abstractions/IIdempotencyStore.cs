using XrmAgent.Core.Models;

namespace XrmAgent.Core.Abstractions;

/// <summary>Coordinates one-time execution of idempotent write operations.</summary>
public interface IIdempotencyStore
{
    /// <summary>
    /// Atomically reserves the invocation's idempotency key.
    /// Returns <see langword="false"/> when the operation was already reserved or completed.
    /// </summary>
    Task<bool> TryBeginAsync(
        ToolInvocation invocation,
        PluginExecutionContext context,
        CancellationToken cancellationToken = default);

    /// <summary>Records the terminal outcome so a retry can be handled safely.</summary>
    Task CompleteAsync(
        ToolInvocation invocation,
        ToolResult result,
        PluginExecutionContext context,
        CancellationToken cancellationToken = default);
}
