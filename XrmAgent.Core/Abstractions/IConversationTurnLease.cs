namespace XrmAgent.Core.Abstractions;

/// <summary>Represents exclusive ownership of an owner-bound conversation turn.</summary>
/// <remarks>
/// The lease prevents concurrent turns from executing side effects against the same session before
/// optimistic concurrency detects a stale save. Implementations use a distributed primitive when
/// multiple hosts serve requests.
/// </remarks>
public interface IConversationTurnLease : IAsyncDisposable
{
    /// <summary>Gets the owner-bound conversation protected by this lease.</summary>
    string ConversationId { get; }
}
