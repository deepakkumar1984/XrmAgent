using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Conversations;

/// <summary>Contains the summary and contiguous recent history selected for one model request.</summary>
public sealed class ConversationContextWindow
{
    /// <summary>Creates a bounded context window.</summary>
    public ConversationContextWindow(
        string? rollingSummary,
        IReadOnlyList<ConversationMessage> messages,
        int promptTokenCount,
        int omittedMessageCount)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentOutOfRangeException.ThrowIfNegative(promptTokenCount);
        ArgumentOutOfRangeException.ThrowIfNegative(omittedMessageCount);

        RollingSummary = rollingSummary;
        Messages = Array.AsReadOnly(messages.ToArray());
        PromptTokenCount = promptTokenCount;
        OmittedMessageCount = omittedMessageCount;
    }

    /// <summary>Gets the optional bounded summary of older persisted messages.</summary>
    public string? RollingSummary { get; }

    /// <summary>Gets the contiguous chronological history that fits in the prompt budget.</summary>
    public IReadOnlyList<ConversationMessage> Messages { get; }

    /// <summary>Gets prompt tokens consumed by the summary, history, and current caller message.</summary>
    public int PromptTokenCount { get; }

    /// <summary>Gets the number of oldest history entries excluded from this model request.</summary>
    public int OmittedMessageCount { get; }
}
