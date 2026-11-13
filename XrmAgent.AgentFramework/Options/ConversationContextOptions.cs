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

    /// <summary>Gets or sets the maximum prompt tokens reserved for lossy untrusted history excerpts.</summary>
    public int MaxSummaryTokens { get; init; } = 1024;
    /// <summary>Maximum stored messages sampled to build one explicitly lossy summary.</summary>
    public int MaxSummarySourceMessages { get; init; } = 64;

    /// <summary>Validates options against the context limit advertised by the selected model.</summary>
    public void Validate(int providerContextWindowTokens)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxPromptTokens);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ReservedOutputTokens);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxPersistedConversationTokens);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxHistoryPageSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxSummaryTokens);
        if (MaxSummarySourceMessages is <= 0 or > 64) throw new ArgumentOutOfRangeException(nameof(MaxSummarySourceMessages));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(providerContextWindowTokens);

        if ((long)MaxPromptTokens + ReservedOutputTokens > providerContextWindowTokens)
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
