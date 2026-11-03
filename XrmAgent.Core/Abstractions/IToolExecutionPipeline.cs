using XrmAgent.Core.Models;

namespace XrmAgent.Core.Abstractions;

/// <summary>Runs every requested tool through the application's guarded execution sequence.</summary>
/// <remarks>
/// This application contract is intentionally separate from <see cref="IToolInvoker"/>. The
/// invoker performs low-level dispatch, while an implementation of this interface enforces
/// validation, authorization, approval, idempotency, result bounds, and audit requirements.
/// </remarks>
public interface IToolExecutionPipeline
{
    /// <summary>Executes one tool invocation using the trusted caller and environment context.</summary>
    Task<ToolResult> ExecuteAsync(
        ToolInvocation invocation,
        PluginExecutionContext context,
        CancellationToken cancellationToken = default);

    /// <summary>Parses bounded raw JSON and accounts for malformed attempted calls before dispatch.</summary>
    Task<ToolResult> ExecuteRawAsync(
        Guid invocationId,
        string toolName,
        ReadOnlyMemory<byte> arguments,
        string conversationId,
        PluginExecutionContext context,
        CancellationToken cancellationToken = default);
}
