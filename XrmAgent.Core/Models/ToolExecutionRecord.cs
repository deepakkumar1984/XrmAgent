namespace XrmAgent.Core.Models;

/// <summary>Associates a sanitized tool result with the tool name that produced it.</summary>
public sealed class ToolExecutionRecord
{
    /// <summary>Creates a named execution result for transcript persistence and safe API output.</summary>
    public ToolExecutionRecord(string toolName, ToolResult result, Guid? invocationId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        ArgumentNullException.ThrowIfNull(result);
        if (invocationId == Guid.Empty) throw new ArgumentException("An invocation ID cannot be empty.", nameof(invocationId));

        ToolName = toolName;
        Result = result;
        InvocationId = invocationId ?? Guid.NewGuid();
    }

    /// <summary>Gets the stable name of the tool that was invoked.</summary>
    public string ToolName { get; }

    /// <summary>Gets the bounded, sanitized outcome.</summary>
    public ToolResult Result { get; }

    /// <summary>Gets the application invocation ID; provider call-ID mapping is added by the runtime adapter.</summary>
    public Guid InvocationId { get; }
}
