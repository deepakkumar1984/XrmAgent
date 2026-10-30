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
        int currentMessageTokenCount)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentOutOfRangeException.ThrowIfNegative(rollingSummaryTokenCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(currentMessageTokenCount);

        if (currentMessageTokenCount > _options.MaxPromptTokens)
        {
            throw new InvalidOperationException(
                "The current message exceeds the configured prompt budget and cannot be sent safely.");
        }

        ValidateSequence(history);

        var promptTokenCount = currentMessageTokenCount;
        var includeSummary = !string.IsNullOrWhiteSpace(rollingSummary) &&
            rollingSummaryTokenCount <= _options.MaxPromptTokens - promptTokenCount;
        if (includeSummary)
        {
            promptTokenCount += rollingSummaryTokenCount;
        }

        var selectedMessages = new List<ConversationMessage>();
        for (var index = history.Count - 1; index >= 0; index--)
        {
            var message = history[index];
            if (message.TokenCount > _options.MaxPromptTokens - promptTokenCount)
            {
                // Preserve a contiguous suffix: including an older entry after this one could
                // orphan assistant or tool output from the user request that caused it.
                break;
            }

            selectedMessages.Add(message);
            promptTokenCount += message.TokenCount;
        }

        selectedMessages.Reverse();
        return new ConversationContextWindow(
            includeSummary ? rollingSummary : null,
            selectedMessages,
            promptTokenCount,
            history.Count - selectedMessages.Count);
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
