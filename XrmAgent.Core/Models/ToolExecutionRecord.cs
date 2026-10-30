namespace XrmAgent.Core.Models;

/// <summary>Associates a sanitized tool result with the tool name that produced it.</summary>
public sealed class ToolExecutionRecord
{
    /// <summary>Creates a named execution result for transcript persistence and safe API output.</summary>
    public ToolExecutionRecord(string toolName, ToolResult result)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        ArgumentNullException.ThrowIfNull(result);

        ToolName = toolName;
        Result = result;
    }

    /// <summary>Gets the stable name of the tool that was invoked.</summary>
    public string ToolName { get; }

    /// <summary>Gets the bounded, sanitized outcome.</summary>
    public ToolResult Result { get; }
}
