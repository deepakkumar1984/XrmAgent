using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Exceptions;
using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Tests;

/// <summary>Exercises the storage contract using a test-only, process-local transactional store.</summary>
public sealed class ConversationLeaseContractTests
{
    private static readonly PluginExecutionContext Context = new("tenant", "owner", "environment", "correlation");
    private static readonly ITextTokenCounter Counter = new TestCounter();

    [Fact]
    public async Task ConcurrentAcquisitionHasOneWinnerAndExpiredFenceCannotCommit()
    {
        var store = new TestStore();
        var record = await store.SaveAsync(NewRecord(), -1);
        var attempts = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => store.TryAcquireTurnLeaseAsync("id", Context))));
        var first = Assert.Single(attempts, lease => lease is not null)!;
        store.Advance(TimeSpan.FromSeconds(11));
        Assert.False(await first.RenewAsync());
        var second = (await store.TryAcquireTurnLeaseAsync("id", Context))!;
        Assert.True(second.FencingToken > first.FencingToken);
        var messages = Turn(0, "turn-1");
        await Assert.ThrowsAsync<ConversationConflictException>(() => store.SaveTurnAsync(
            Candidate(record, 2, "turn-1"), messages, record.ConcurrencyVersion, 100, Context, first, Counter));
        await first.DisposeAsync();
        Assert.True(await second.IsHeldAsync());
        var saved = await store.SaveTurnAsync(Candidate(record, 2, "turn-1"), messages,
            record.ConcurrencyVersion, 100, Context, second, Counter);
        Assert.Equal(1, saved.ConcurrencyVersion);
        Assert.Equal(2, store.Messages.Count);
        await second.DisposeAsync();
    }

    [Fact]
    public async Task RetentionDoesNotReuseSequenceAndStaleVersionCannotAppend()
    {
        var store = new TestStore();
        var record = await store.SaveAsync(NewRecord(), -1);
        await using (var lease = (await store.TryAcquireTurnLeaseAsync("id", Context))!)
            record = await store.SaveTurnAsync(Candidate(record, 2, "first"), Turn(0, "first"), record.ConcurrencyVersion, 2, Context, lease, Counter);
        await using (var lease = (await store.TryAcquireTurnLeaseAsync("id", Context))!)
        {
            await Assert.ThrowsAsync<ConversationConflictException>(() => store.SaveTurnAsync(
                Candidate(record, 4, "second"), Turn(2, "second"), record.ConcurrencyVersion - 1, 2, Context, lease, Counter));
            Assert.Equal(new long[] { 0, 1 }, store.Messages.Select(m => m.Sequence));
            record = await store.SaveTurnAsync(Candidate(record, 4, "second"), Turn(2, "second"), record.ConcurrencyVersion, 2, Context, lease, Counter);
        }
        Assert.Equal(2, record.MessageCount);
        Assert.Equal(4, record.NextMessageSequence);
        Assert.Equal(new long[] { 2, 3 }, store.Messages.Select(m => m.Sequence));
        await using (var lease = (await store.TryAcquireTurnLeaseAsync("id", Context))!)
            record = await store.SaveTurnAsync(Candidate(record, 6, "third"), Turn(4, "third"), record.ConcurrencyVersion, 2, Context, lease, Counter);
        Assert.Equal(new long[] { 4, 5 }, store.Messages.Select(m => m.Sequence));
        Assert.Equal(6, record.NextMessageSequence);
    }

    private static ConversationRecord NewRecord() => new("id", "tenant", "owner", "environment", "{}", 1, 0,
        nextMessageSequence: 0, transcriptSchemaVersion: 2);

    private static ConversationRecord Candidate(ConversationRecord old, long next, string turn) => new(
        old.ConversationId, old.TenantId, old.OwnerId, old.EnvironmentId, old.SerializedSession, old.SchemaVersion,
        old.ConcurrencyVersion, old.Title, old.CreatedAt, DateTimeOffset.UtcNow, old.MessageCount + 2,
        old.PersistedTokenCount + 2, old.RollingSummary, old.RollingSummaryTokenCount, next,
        turn, ConversationTurnStatus.Completed, Counter.TokenizerId, old.SummaryThroughSequence, 2);

    private static ConversationMessage[] Turn(long sequence, string turn) =>
    [
        new(sequence, turn, ConversationMessageRole.User, [new ConversationContentPart(ConversationContentKind.Text, "question")], DateTimeOffset.UtcNow, 1, Counter.TokenizerId),
        new(sequence + 1, turn, ConversationMessageRole.Assistant, [new ConversationContentPart(ConversationContentKind.Text, "answer")], DateTimeOffset.UtcNow, 1, Counter.TokenizerId)
    ];

    private sealed class TestCounter : ITextTokenCounter { public string TokenizerId => "lease-test-v1"; public int CountTokens(string text) => 1; }

    // This deterministic fake models atomic checks under a lock. It is not a production store.
    private sealed class TestStore : IConversationStore
    {
        private readonly object _gate = new();
        private ConversationRecord? _record;
        private readonly List<ConversationMessage> _messages = [];
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        private DateTimeOffset _expires;
        private long _fence;
        private bool _leased;
        public IReadOnlyList<ConversationMessage> Messages { get { lock (_gate) return _messages.ToArray(); } }
        public void Advance(TimeSpan duration) { lock (_gate) _now += duration; }
        private bool Held(long fence) => _leased && _fence == fence && _expires > _now;

        public Task<IConversationTurnLease?> TryAcquireTurnLeaseAsync(string id, PluginExecutionContext context, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (_record is null || !Owned(context) || id != _record.ConversationId || (_leased && _expires > _now))
                    return Task.FromResult<IConversationTurnLease?>(null);
                _leased = true;
                _expires = _now.AddSeconds(10);
                return Task.FromResult<IConversationTurnLease?>(new Lease(this, ++_fence));
            }
        }
        public Task<ConversationRecord> RecoverAbandonedTurnAsync(string id, PluginExecutionContext context, IConversationTurnLease lease, ITextTokenCounter tokenCounter, int maximumPersistedTokenCount, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task BeginTurnAsync(string id, string turnId, string userMessage, long expectedVersion, PluginExecutionContext context, IConversationTurnLease lease, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task RecordToolEvidenceAsync(string id, string turnId, ToolExecutionEvidence evidence, PluginExecutionContext context, IConversationTurnLease lease, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task RecordApprovalEvidenceAsync(string id, string turnId, Guid approvalId, PluginExecutionContext context, IConversationTurnLease lease, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ConversationRecord> SaveTurnAsync(ConversationRecord record, IReadOnlyList<ConversationMessage> appendedMessages,
            long expectedVersion, int maximumPersistedTokenCount, PluginExecutionContext context, IConversationTurnLease lease,
            ITextTokenCounter tokenCounter, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (_record is null || !Owned(context) || _record.ConcurrencyVersion != expectedVersion || !Held(lease.FencingToken) ||
                    lease.ConversationId != _record.ConversationId || appendedMessages.Count == 0 ||
                    appendedMessages[0].Sequence != _record.NextMessageSequence ||
                    appendedMessages.Where((m, i) => m.Sequence != _record.NextMessageSequence + i).Any() ||
                    record.NextMessageSequence != _record.NextMessageSequence + appendedMessages.Count)
                    throw new ConversationConflictException();
                _messages.AddRange(appendedMessages);
                while (_messages.Sum(m => m.TokenCount) > maximumPersistedTokenCount)
                {
                    var oldestTurn = _messages[0].TurnId;
                    _messages.RemoveAll(m => m.TurnId == oldestTurn);
                }
                _record = new ConversationRecord(record.ConversationId, record.TenantId, record.OwnerId, record.EnvironmentId,
                    record.SerializedSession, record.SchemaVersion, expectedVersion + 1, record.Title, record.CreatedAt, record.LastActivityAt,
                    _messages.Count, _messages.Sum(m => m.TokenCount), record.RollingSummary, record.RollingSummaryTokenCount,
                    record.NextMessageSequence, record.LastTurnId, record.LastTurnStatus, record.TokenizerId, record.SummaryThroughSequence, record.TranscriptSchemaVersion);
                return Task.FromResult(_record);
            }
        }

        public Task<ConversationRecord> SaveAsync(ConversationRecord record, long expectedVersion, CancellationToken cancellationToken = default)
        { lock (_gate) { if (_record is not null || expectedVersion != -1) throw new ConversationConflictException(); _record = record; return Task.FromResult(record); } }
        public Task<ConversationRecord?> LoadAsync(string id, PluginExecutionContext context, CancellationToken cancellationToken = default)
        { lock (_gate) return Task.FromResult(_record is not null && id == _record.ConversationId && Owned(context) ? _record : null); }
        public Task<IReadOnlyList<ConversationMessage>?> LoadRecentHistoryAsync(string id, PluginExecutionContext context, int maxTokens, ITextTokenCounter counter, CancellationToken cancellationToken = default)
        { lock (_gate) return Task.FromResult<IReadOnlyList<ConversationMessage>?>(Owned(context) ? _messages.ToArray() : null); }
        public Task<IReadOnlyList<ConversationMessage>?> LoadSummarySourceAsync(string id, PluginExecutionContext context, long? afterSequence, long beforeSequence, int maxMessages, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        private bool Owned(PluginExecutionContext context) => _record is not null && _record.TenantId == context.TenantId && _record.OwnerId == context.CallerId && _record.EnvironmentId == context.EnvironmentId;
        public Task<ConversationPage> ListAsync(PluginExecutionContext context, int pageSize, string? continuationToken = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ConversationHistoryPage?> LoadHistoryAsync(string id, PluginExecutionContext context, int pageSize, string? continuationToken = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> DeleteAsync(string id, PluginExecutionContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        private sealed class Lease(TestStore store, long fence) : IConversationTurnLease
        {
            public string ConversationId => "id";
            public long FencingToken => fence;
            public TimeSpan RenewalInterval => TimeSpan.FromSeconds(5);
            public Task<bool> IsHeldAsync(CancellationToken cancellationToken = default) { lock (store._gate) return Task.FromResult(store.Held(fence)); }
            public Task<bool> RenewAsync(CancellationToken cancellationToken = default)
            { lock (store._gate) { if (!store.Held(fence)) return Task.FromResult(false); store._expires = store._now.AddSeconds(10); return Task.FromResult(true); } }
            public ValueTask DisposeAsync() { lock (store._gate) { if (store.Held(fence)) store._leased = false; } return ValueTask.CompletedTask; }
        }
    }
}
