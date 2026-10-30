namespace XrmAgent.AgentFramework.Options;

/// <summary>Defines the host-controlled token and retention limits for persisted chat sessions.</summary>
public sealed class ConversationContextOptions
{
    /// <summary>
    /// Gets or sets the maximum prompt tokens used for rolling summary, prior history, and the new
    /// caller message. The default supports a 128K-token chat context.
    /// </summary>
    public int MaxPromptTokens { get; init; } = 128_000;

    /// <summary>
    /// Gets or sets tokens reserved for the model's answer and tool-call continuation.
    /// </summary>
    public int ReservedOutputTokens { get; init; } = 16_000;

    /// <summary>
    /// Gets or sets the maximum persisted transcript tokens before configured retention or archival
    /// policy must compact older messages.
    /// </summary>
    public int MaxPersistedConversationTokens { get; init; } = 1_000_000;

    /// <summary>Gets or sets the maximum number of transcript entries returned by one API page.</summary>
    public int MaxHistoryPageSize { get; init; } = 100;

    /// <summary>Validates options against the context limit advertised by the selected model.</summary>
    public void Validate(int providerContextWindowTokens)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxPromptTokens);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ReservedOutputTokens);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxPersistedConversationTokens);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxHistoryPageSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(providerContextWindowTokens);

        if (MaxPromptTokens + ReservedOutputTokens > providerContextWindowTokens)
        {
            throw new InvalidOperationException(
                "The configured prompt and output token budgets exceed the selected model's context window.");
        }

        if (MaxPersistedConversationTokens < MaxPromptTokens)
        {
            throw new InvalidOperationException(
                "The persisted conversation budget must be at least as large as the active prompt budget.");
        }
    }
}
