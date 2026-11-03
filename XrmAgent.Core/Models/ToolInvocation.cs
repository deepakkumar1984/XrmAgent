using System.Text.Json;

namespace XrmAgent.Core.Models;

/// <summary>Represents a model- or API-requested tool execution before trusted context is applied.</summary>
public sealed class ToolInvocation
{
    /// <summary>Creates an invocation and snapshots its JSON arguments.</summary>
    public ToolInvocation(
        Guid invocationId,
        string toolName,
        JsonElement arguments,
        string conversationId,
        string? idempotencyKey = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        ArgumentException.ThrowIfNullOrWhiteSpace(conversationId);
        if (invocationId == Guid.Empty) throw new ArgumentException("An invocation ID is required.", nameof(invocationId));

        InvocationId = invocationId;
        ToolName = toolName;
        Arguments = arguments.Clone();
        ConversationId = conversationId;
        IdempotencyKey = idempotencyKey;
    }

    /// <summary>Gets the unique ID used to correlate this attempted execution.</summary>
    public Guid InvocationId { get; }

    /// <summary>Gets the requested globally unique tool name.</summary>
    public string ToolName { get; }

    /// <summary>Gets the untrusted arguments that must be validated against the tool schema.</summary>
    public JsonElement Arguments { get; }

    /// <summary>Gets the conversation that initiated the operation.</summary>
    public string ConversationId { get; }

    /// <summary>Gets the caller-supplied or server-generated key for a write operation, if applicable.</summary>
    public string? IdempotencyKey { get; }
}
