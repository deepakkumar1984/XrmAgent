using XrmAgent.Core.Models;

namespace XrmAgent.Core.Abstractions;

/// <summary>Persists redacted evidence of a completed, denied, or pending tool operation.</summary>
public interface IAuditWriter
{
    /// <summary>
    /// Records safe execution evidence. Implementations must not persist credentials, raw
    /// exceptions, or other sensitive result data by default.
    /// </summary>
    Task WriteAsync(
        ToolInvocation invocation,
        ToolResult result,
        PluginExecutionContext context,
        CancellationToken cancellationToken = default);
}
