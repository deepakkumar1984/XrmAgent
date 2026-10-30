namespace XrmAgent.Core.Models;

/// <summary>Returns a bounded page of owner-visible conversation sessions.</summary>
public sealed class ConversationPage
{
    /// <summary>Creates an immutable session page and its opaque continuation token.</summary>
    public ConversationPage(
        IEnumerable<ConversationSummary> conversations,
        string? continuationToken = null)
    {
        ArgumentNullException.ThrowIfNull(conversations);

        Conversations = Array.AsReadOnly(conversations.ToArray());
        ContinuationToken = continuationToken;
    }

    /// <summary>Gets the sessions in the requested page.</summary>
    public IReadOnlyList<ConversationSummary> Conversations { get; }

    /// <summary>Gets an opaque token for the next page, if more sessions exist.</summary>
    public string? ContinuationToken { get; }
}
