using XrmAgent.AgentFramework.Options;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Conversations;

/// <summary>
/// Selects a contiguous recent transcript suffix that fits within the configured prompt budget.
/// </summary>
/// <remarks>
/// The full transcript remains in <see cref="IConversationStore"/>. This builder intentionally
/// never sends an unbounded history to a provider, even when a provider advertises a larger window.
/// </remarks>
public sealed class ConversationContextWindowBuilder
{
    private readonly ConversationContextOptions _options;

    /// <summary>Creates a builder using host-validated conversation limits.</summary>
    public ConversationContextWindowBuilder(ConversationContextOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_options.MaxPromptTokens);
    }

    /// <summary>
    /// Builds a bounded context for the next turn. The current caller message is counted separately
    /// because it has not yet been appended to the persisted transcript.
    /// </summary>
    public ConversationContextWindow Build(
        IReadOnlyList<ConversationMessage> history,
        string? rollingSummary,
        int rollingSummaryTokenCount,
        int currentMessageTokenCount,
        int reservedTokenCount = 0)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentOutOfRangeException.ThrowIfNegative(rollingSummaryTokenCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(currentMessageTokenCount);
        ArgumentOutOfRangeException.ThrowIfNegative(reservedTokenCount);

        if ((long)currentMessageTokenCount + reservedTokenCount > _options.MaxPromptTokens)
        {
            throw new InvalidOperationException(
                "The current message exceeds the configured prompt budget and cannot be sent safely.");
        }

        ValidateSequence(history);

        var promptTokenCount = currentMessageTokenCount + reservedTokenCount;
        var includeSummary = !string.IsNullOrWhiteSpace(rollingSummary) &&
            rollingSummaryTokenCount <= _options.MaxPromptTokens - promptTokenCount;
        if (includeSummary)
        {
            promptTokenCount += rollingSummaryTokenCount;
        }

        var groups = GroupTurns(history);
        var selectedMessages = new List<ConversationMessage>();
        for (var index = groups.Count - 1; index >= 0; index--)
        {
            var group = groups[index];
            if (!IsComplete(group)) break;
            var groupSize = group.Sum(message => (long)message.TokenCount);
            if (groupSize > _options.MaxPromptTokens - promptTokenCount)
            {
                break;
            }
            selectedMessages.InsertRange(0, group);
            promptTokenCount += (int)groupSize;
        }
        return new ConversationContextWindow(
            includeSummary ? rollingSummary : null,
            selectedMessages,
            promptTokenCount,
            history.Count - selectedMessages.Count);
    }

    private static List<List<ConversationMessage>> GroupTurns(IReadOnlyList<ConversationMessage> history)
    {
        var groups = new List<List<ConversationMessage>>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        List<ConversationMessage>? current = null;
        foreach (var message in history)
        {
            if (message.Role == ConversationMessageRole.User)
            {
                if (message.TurnId is not null && !seen.Add(message.TurnId))
                    throw new InvalidOperationException("Turn IDs must form contiguous groups.");
                current = [message];
                groups.Add(current);
            }
            else if (current is not null)
            {
                if (current[0].TurnId != message.TurnId)
                    throw new InvalidOperationException("Messages must belong to their user turn.");
                current.Add(message);
            }
            // A store may return a suffix starting inside a turn. Never include the orphan.
        }
        return groups;
    }

    private static bool IsComplete(List<ConversationMessage> group)
    {
        // Approval resolution is not yet represented in transcript state, so keep such turns out
        // of the model history until a later phase can reconcile them explicitly.
        if (group.Any(m => m.TurnStatus != ConversationTurnStatus.Completed) || group[0].ApprovalIds.Count > 0) return false;
        var calls = new Dictionary<string, string>(StringComparer.Ordinal);
        var completed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var message in group)
        foreach (var part in message.Parts)
        {
            if (message.Role == ConversationMessageRole.Tool && part.Kind != ConversationContentKind.ToolResult) return false;
            if (part.Kind == ConversationContentKind.ToolCall && !calls.TryAdd(part.CallId!, part.ToolName!)) return false;
            if (part.Kind == ConversationContentKind.ToolResult &&
                (!calls.TryGetValue(part.CallId!, out var name) || name != part.ToolName || !completed.Add(part.CallId!))) return false;
        }
        return calls.Count == completed.Count;
    }

    private static void ValidateSequence(IReadOnlyList<ConversationMessage> history)
    {
        for (var index = 1; index < history.Count; index++)
        {
            if (history[index - 1].Sequence >= history[index].Sequence)
            {
                throw new InvalidOperationException(
                    "Conversation history must have strictly increasing message sequence numbers.");
            }
        }
    }
}
