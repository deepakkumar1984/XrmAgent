using System.Text.Json;

namespace XrmAgent.Core.Models;

/// <summary>Contains the complete, safe result of a provider-backed assistant turn.</summary>
public sealed class AssistantRuntimeResult
{
    /// <summary>Creates a final assistant result.</summary>
    public AssistantRuntimeResult(
        string answer,
        JsonElement sessionState,
        IReadOnlyList<ToolExecutionRecord>? toolExecutions = null,
        IReadOnlyList<ApprovalRequest>? pendingApprovals = null)
    {
        ArgumentNullException.ThrowIfNull(answer);

        Answer = answer;
        SessionState = sessionState.Clone();
        ToolExecutions = Array.AsReadOnly((toolExecutions ?? Array.Empty<ToolExecutionRecord>()).ToArray());
        PendingApprovals = Array.AsReadOnly((pendingApprovals ?? Array.Empty<ApprovalRequest>()).ToArray());
    }

    /// <summary>Gets the user-visible answer.</summary>
    public string Answer { get; }

    /// <summary>Gets provider session state to save only after a completed turn.</summary>
    public JsonElement SessionState { get; }

    /// <summary>Gets named, sanitized tool outcomes produced during the turn.</summary>
    public IReadOnlyList<ToolExecutionRecord> ToolExecutions { get; }

    /// <summary>Gets structured approval records created during the turn.</summary>
    public IReadOnlyList<ApprovalRequest> PendingApprovals { get; }
}
