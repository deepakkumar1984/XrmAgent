namespace XrmAgent.Core.Models;

/// <summary>Returns a bounded page of transcript entries for one authorized conversation.</summary>
public sealed class ConversationHistoryPage
{
    /// <summary>Creates an immutable transcript page and its opaque continuation token.</summary>
    public ConversationHistoryPage(
        IEnumerable<ConversationMessage> messages,
        string? continuationToken = null)
    {
        ArgumentNullException.ThrowIfNull(messages);

        Messages = Array.AsReadOnly(messages.ToArray());
        ContinuationToken = continuationToken;
    }

    /// <summary>Gets transcript messages in chronological order.</summary>
    public IReadOnlyList<ConversationMessage> Messages { get; }

    /// <summary>Gets an opaque token for the next page, if additional transcript entries exist.</summary>
    public string? ContinuationToken { get; }
}
