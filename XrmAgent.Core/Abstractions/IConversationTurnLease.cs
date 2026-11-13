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

    /// <summary>Monotonically increasing token issued by the shared store for this acquisition.</summary>
    long FencingToken { get; }

    /// <summary>Checks ownership and expiry against the authoritative store.</summary>
    Task<bool> IsHeldAsync(CancellationToken cancellationToken = default);

    /// <summary>Renews only this still-live lease; expired leases cannot be revived.</summary>
    Task<bool> RenewAsync(CancellationToken cancellationToken = default);

    /// <summary>Maximum interval between renewals, set by the lease provider below its expiry.</summary>
    TimeSpan RenewalInterval { get; }
}
