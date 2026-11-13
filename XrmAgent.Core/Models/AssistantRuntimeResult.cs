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
        IReadOnlyList<ApprovalRequest>? pendingApprovals = null,
        IReadOnlyList<AssistantOutputMessage>? outputMessages = null)
    {
        ArgumentNullException.ThrowIfNull(answer);

        Answer = answer;
        SessionState = sessionState.Clone();
        ToolExecutions = Array.AsReadOnly((toolExecutions ?? Array.Empty<ToolExecutionRecord>()).ToArray());
        if (ToolExecutions.Any(execution => execution is null) ||
            ToolExecutions.Select(execution => execution.InvocationId).Distinct().Count() != ToolExecutions.Count ||
            ToolExecutions.Select(execution => execution.ProviderCallId).Distinct(StringComparer.Ordinal).Count() != ToolExecutions.Count)
            throw new ArgumentException("Tool executions require unique IDs.", nameof(toolExecutions));
        PendingApprovals = Array.AsReadOnly((pendingApprovals ?? Array.Empty<ApprovalRequest>()).ToArray());
        if (PendingApprovals.Any(approval => approval is null || approval.ApprovalId == Guid.Empty) ||
            PendingApprovals.Select(approval => approval.ApprovalId).Distinct().Count() != PendingApprovals.Count)
            throw new ArgumentException("Pending approvals require unique IDs.", nameof(pendingApprovals));
        var output = outputMessages?.ToArray() ?? LegacyOutput(answer, ToolExecutions);
        if (output.Any(m => m is null) || output.Select(m => m.MessageId).Distinct(StringComparer.Ordinal).Count() != output.Length)
            throw new ArgumentException("Output messages must be unique and non-null.", nameof(outputMessages));
        var projectedAnswer = string.Concat(output.Where(message => message.Role == ConversationMessageRole.Assistant)
            .SelectMany(message => message.Parts)
            .Where(part => part.Kind == ConversationContentKind.Text && part.Phase != ConversationContentPhase.Progress)
            .Select(part => part.Text));
        if (!string.Equals(answer, projectedAnswer, StringComparison.Ordinal))
            throw new ArgumentException("The answer must match the final typed text projection.", nameof(answer));
        if (output.Length == 0 && PendingApprovals.Count == 0)
            throw new ArgumentException("A completed result must contain output or a pending approval.");
        var calls = new Dictionary<string, string>(StringComparer.Ordinal);
        var returned = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in output.SelectMany(message => message.Parts))
        {
            if (part.Kind == ConversationContentKind.ToolCall && !calls.TryAdd(part.CallId!, part.ToolName!))
                throw new ArgumentException("A tool call ID cannot be reused.", nameof(outputMessages));
            if (part.Kind == ConversationContentKind.ToolResult &&
                (!calls.TryGetValue(part.CallId!, out var name) || name != part.ToolName || !returned.Add(part.CallId!)))
                throw new ArgumentException("A tool result must follow its matching call exactly once.", nameof(outputMessages));
        }
        var executions = ToolExecutions.ToDictionary(execution => execution.ProviderCallId, StringComparer.Ordinal);
        if (returned.Count != executions.Count || returned.Any(id => !executions.TryGetValue(id, out var execution) || calls[id] != execution.ToolName))
            throw new ArgumentException("Typed tool results must match the guarded execution records.", nameof(outputMessages));
        OutputMessages = Array.AsReadOnly(output);
    }

    /// <summary>Gets the user-visible answer.</summary>
    public string Answer { get; }

    /// <summary>Gets provider session state to save only after a completed turn.</summary>
    public JsonElement SessionState { get; }

    /// <summary>Gets named, sanitized tool outcomes produced during the turn.</summary>
    public IReadOnlyList<ToolExecutionRecord> ToolExecutions { get; }

    /// <summary>Gets structured approval records created during the turn.</summary>
    public IReadOnlyList<ApprovalRequest> PendingApprovals { get; }
    public IReadOnlyList<AssistantOutputMessage> OutputMessages { get; }

    private static AssistantOutputMessage[] LegacyOutput(string answer, IReadOnlyList<ToolExecutionRecord> executions)
    {
        var messages = new List<AssistantOutputMessage>();
        foreach (var execution in executions)
        {
            var id = execution.ProviderCallId;
            messages.Add(new AssistantOutputMessage(ConversationMessageRole.Assistant,
                [new ConversationContentPart(ConversationContentKind.ToolCall, "Tool call", id, execution.ToolName)]));
            messages.Add(new AssistantOutputMessage(ConversationMessageRole.Tool,
                [new ConversationContentPart(ConversationContentKind.ToolResult, execution.Result.Status.ToString(), id, execution.ToolName)]));
        }
        if (!string.IsNullOrEmpty(answer))
            messages.Add(new AssistantOutputMessage(ConversationMessageRole.Assistant, [new ConversationContentPart(ConversationContentKind.Text, answer)]));
        return messages.ToArray();
    }
}
