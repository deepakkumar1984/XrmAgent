using XrmAgent.Core.Models;

namespace XrmAgent.Core.Abstractions;

/// <summary>
/// Dispatches a validated invocation to a request-scoped plugin tool instance.
/// </summary>
/// <remarks>
/// The guarded execution pipeline is the only permitted caller. This boundary deliberately does
/// not make authorization decisions because authorization must occur before dispatch.
/// </remarks>
public interface IToolInvoker
{
    Task<ToolResult> InvokeAsync(
        ToolDescriptor tool,
        ToolInvocation invocation,
        CancellationToken cancellationToken = default);
}
