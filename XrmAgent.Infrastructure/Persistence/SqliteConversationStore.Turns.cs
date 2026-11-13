using System.Text.Json;
using Microsoft.Data.Sqlite;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Exceptions;
using XrmAgent.Core.Models;

namespace XrmAgent.Infrastructure.Persistence;

public sealed partial class SqliteConversationStore
{
    public Task<ConversationRecord> SaveTurnAsync(ConversationRecord record, IReadOnlyList<ConversationMessage> appendedMessages,
        long expectedVersion, int maximumPersistedTokenCount, PluginExecutionContext context, IConversationTurnLease lease,
        ITextTokenCounter tokenCounter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(appendedMessages);
        ArgumentNullException.ThrowIfNull(tokenCounter);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumPersistedTokenCount);
        using var connection = Open(cancellationToken);
        using var transaction = connection.BeginTransaction(deferred: false);
        var current = RequireLease(connection, transaction, record.ConversationId, context, lease);
        var journal = RequireActiveJournal(connection, transaction, record.ConversationId, record.LastTurnId ?? string.Empty, context, lease);
        if (current.ConcurrencyVersion != expectedVersion || journal.Version != expectedVersion)
            throw new ConversationConflictException();
        var saved = CommitTurn(connection, transaction, current, record, journal, appendedMessages,
            context, lease, tokenCounter, maximumPersistedTokenCount, cancellationToken);
        RequireLease(connection, transaction, record.ConversationId, context, lease);
        transaction.Commit();
        return Task.FromResult(saved);
    }

    public Task<ConversationRecord> RecoverAbandonedTurnAsync(string conversationId, PluginExecutionContext context,
        IConversationTurnLease lease, ITextTokenCounter tokenCounter, int maximumPersistedTokenCount,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tokenCounter);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumPersistedTokenCount);
        using var connection = Open(cancellationToken);
        using var transaction = connection.BeginTransaction(deferred: false);
        var current = RequireLease(connection, transaction, conversationId, context, lease);
        var journal = LoadJournal(connection, transaction, conversationId);
        if (journal is null) { transaction.Commit(); return Task.FromResult(current); }
        if (journal.Fence >= lease.FencingToken || journal.Version != current.ConcurrencyVersion || !current.HasMonotonicSequence)
            throw new ConversationConflictException();
        var evidence = LoadEvidence(connection, transaction, conversationId, journal.TurnId);
        var approvals = LoadApprovals(connection, transaction, conversationId, journal.TurnId);
        var messages = new List<ConversationMessage>();
        var now = DateTimeOffset.UtcNow;
        var next = current.NextMessageSequence ?? 0;
        Add(ConversationMessageRole.User, [new ConversationContentPart(ConversationContentKind.Text, journal.UserMessage)], approvals);
        foreach (var item in evidence)
        {
            var call = item.ProviderCallId;
            Add(ConversationMessageRole.Assistant, [new ConversationContentPart(ConversationContentKind.ToolCall, "Tool call", call, item.ToolName)], null);
            Add(ConversationMessageRole.Tool, [new ConversationContentPart(ConversationContentKind.ToolResult, item.Status.ToString(), call, item.ToolName)], null);
        }
        void Add(ConversationMessageRole role, IReadOnlyList<ConversationContentPart> parts, IReadOnlyList<Guid>? ids)
        {
            var count = CountParts(tokenCounter, parts);
            messages.Add(new ConversationMessage(checked(next + messages.Count), journal.TurnId, role, parts,
                now, count, tokenCounter.TokenizerId, turnStatus: ConversationTurnStatus.Interrupted, approvalIds: ids));
        }
        var candidate = new ConversationRecord(current.ConversationId, current.TenantId, current.OwnerId,
            current.EnvironmentId, current.SerializedSession, current.SchemaVersion, current.ConcurrencyVersion,
            current.Title, current.CreatedAt, now, checked(current.MessageCount + messages.Count), 0,
            current.RollingSummary, current.RollingSummaryTokenCount, checked(next + messages.Count),
            journal.TurnId, ConversationTurnStatus.Interrupted, tokenCounter.TokenizerId, current.SummaryThroughSequence, 2,
            current.SummaryFromSequence);
        var saved = CommitTurn(connection, transaction, current, candidate, journal, messages,
            context, lease, tokenCounter, maximumPersistedTokenCount, cancellationToken);
        RequireLease(connection, transaction, conversationId, context, lease);
        transaction.Commit();
        return Task.FromResult(saved);
    }

    private ConversationRecord CommitTurn(SqliteConnection connection, SqliteTransaction transaction,
        ConversationRecord current, ConversationRecord candidate, Journal journal, IReadOnlyList<ConversationMessage> incoming,
        PluginExecutionContext context, IConversationTurnLease lease, ITextTokenCounter counter, int maximumTokens, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(counter.TokenizerId) || current.TranscriptSchemaVersion < 2 && current.MessageCount > 0 ||
            !current.HasMonotonicSequence || incoming.Count == 0 || incoming.Count > MaxTurnMessages || candidate.ConversationId != current.ConversationId ||
            candidate.TenantId != current.TenantId || candidate.OwnerId != current.OwnerId || candidate.EnvironmentId != current.EnvironmentId ||
            candidate.CreatedAt != current.CreatedAt || candidate.ConcurrencyVersion != current.ConcurrencyVersion ||
            candidate.LastTurnId != journal.TurnId || candidate.LastTurnStatus is null || candidate.TranscriptSchemaVersion != 2 ||
            incoming[0].Role != ConversationMessageRole.User || incoming[0].Content != journal.UserMessage ||
            candidate.NextMessageSequence != checked((current.NextMessageSequence ?? 0) + incoming.Count))
            throw new ConversationConflictException();
        ValidateSession(candidate.SerializedSession);
        if ((candidate.SummaryFromSequence.HasValue != candidate.SummaryThroughSequence.HasValue) ||
            (candidate.SummaryFromSequence.HasValue != !string.IsNullOrWhiteSpace(candidate.RollingSummary)) ||
            candidate.SummaryThroughSequence >= (current.NextMessageSequence ?? 0) ||
            candidate.RollingSummary is not null && System.Text.Encoding.UTF8.GetByteCount(candidate.RollingSummary) > 262_144)
            throw new ConversationConflictException();
        var approvals = LoadApprovals(connection, transaction, current.ConversationId, journal.TurnId);
        if (approvals.Except(incoming[0].ApprovalIds).Any()) throw new ConversationConflictException();
        var calls = new Dictionary<string, string>(StringComparer.Ordinal);
        var results = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < incoming.Count; i++)
        {
            var message = incoming[i];
            if (message.Sequence != checked((current.NextMessageSequence ?? 0) + i) || message.TurnId != journal.TurnId ||
                message.TurnStatus != candidate.LastTurnStatus || i > 0 && message.Role == ConversationMessageRole.User)
                throw new ConversationConflictException();
            if (message.Parts.Count > 1024 || message.Parts.Sum(part => (long)part.Text.Length) > MaxMessageBytes ||
                System.Text.Encoding.UTF8.GetByteCount(Serialize(message)) > MaxMessageBytes)
                throw new InvalidOperationException("Transcript message exceeds the local storage limit.");
            foreach (var part in message.Parts)
            {
                if (part.Kind == ConversationContentKind.ToolCall && !calls.TryAdd(part.CallId!, part.ToolName!))
                    throw new ConversationConflictException();
                if (part.Kind == ConversationContentKind.ToolResult &&
                    (!calls.TryGetValue(part.CallId!, out var name) || name != part.ToolName || !results.TryAdd(part.CallId!, part.ToolName!)))
                    throw new ConversationConflictException();
            }
        }
        var evidence = LoadEvidence(connection, transaction, current.ConversationId, journal.TurnId);
        if (results.Count != evidence.Count || evidence.Any(item => !results.TryGetValue(item.ProviderCallId, out var name) || name != item.ToolName) ||
            calls.Count != results.Count && incoming[0].ApprovalIds.Count == 0)
            throw new ConversationConflictException();
        var oldMessages = LoadAllMessages(connection, transaction, current.ConversationId);
        if (oldMessages.Count != current.MessageCount) throw new InvalidOperationException("Stored conversation count is inconsistent.");
        ValidateStoredHistory(oldMessages, current.NextMessageSequence ?? 0);
        var recounted = oldMessages.Select(message => Recount(message, counter)).ToList();
        var newMessages = incoming.Select(message => Recount(message, counter, force: true)).ToArray();
        var newTokens = newMessages.Sum(message => (long)message.TokenCount);
        if (newTokens > maximumTokens) throw new InvalidOperationException("The new turn exceeds the transcript retention limit.");
        var total = recounted.Sum(message => (long)message.TokenCount) + newTokens;
        while (total > maximumTokens && recounted.Count > 0)
        {
            var turnId = recounted[0].TurnId;
            var remove = recounted.TakeWhile(message => message.TurnId == turnId).ToArray();
            total -= remove.Sum(message => (long)message.TokenCount);
            recounted.RemoveRange(0, remove.Length);
        }
        cancellationToken.ThrowIfCancellationRequested();
        // Replace the retained rows under the same write transaction, keeping sequence values intact.
        Execute(connection, transaction, "DELETE FROM messages WHERE conversation_id=$id;", ("$id", current.ConversationId));
        foreach (var message in recounted.Concat(newMessages))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Execute(connection, transaction, "INSERT INTO messages(conversation_id,sequence,turn_id,message_json) VALUES($id,$sequence,$turn,$json);",
                ("$id", current.ConversationId), ("$sequence", message.Sequence), ("$turn", message.TurnId!), ("$json", Serialize(message)));
        }
        var summaryTokens = string.IsNullOrWhiteSpace(candidate.RollingSummary) ? 0 : counter.CountTokens(candidate.RollingSummary);
        if (summaryTokens < 0 || candidate.RollingSummary is not null && candidate.RollingSummary.Length > 0 && summaryTokens == 0)
            throw new InvalidOperationException("Tokenizer returned an invalid summary count.");
        var saved = new ConversationRecord(current.ConversationId, current.TenantId, current.OwnerId, current.EnvironmentId,
            candidate.SerializedSession, candidate.SchemaVersion, checked(current.ConcurrencyVersion + 1), current.Title,
            current.CreatedAt, candidate.LastActivityAt, checked(recounted.Count + newMessages.Length), checked((int)total),
            candidate.RollingSummary, summaryTokens, candidate.NextMessageSequence, candidate.LastTurnId,
            candidate.LastTurnStatus, counter.TokenizerId, candidate.SummaryThroughSequence, 2, candidate.SummaryFromSequence);
        // Long retention work must not commit after the lease has expired while renewal was blocked.
        RequireLease(connection, transaction, current.ConversationId, context, lease);
        var changed = Execute(connection, transaction,
            "UPDATE conversations SET record_json=$json,version=$newVersion,last_activity_ticks=$ticks,message_count=$count WHERE id=$id AND version=$oldVersion;",
            ("$json", Serialize(saved)), ("$newVersion", saved.ConcurrencyVersion), ("$ticks", saved.LastActivityAt.UtcTicks),
            ("$count", saved.MessageCount), ("$id", saved.ConversationId), ("$oldVersion", current.ConcurrencyVersion));
        if (changed != 1) throw new ConversationConflictException();
        Execute(connection, transaction, "INSERT INTO turn_receipts(conversation_id,turn_id,status) VALUES($id,$turn,$status);",
            ("$id", saved.ConversationId), ("$turn", journal.TurnId), ("$status", (int)saved.LastTurnStatus!.Value));
        Execute(connection, transaction, "DELETE FROM turn_journals WHERE conversation_id=$id AND turn_id=$turn;", ("$id", saved.ConversationId), ("$turn", journal.TurnId));
        return saved;
    }

    public Task<IReadOnlyList<ConversationMessage>?> LoadRecentHistoryAsync(string conversationId, PluginExecutionContext context,
        int maxTokens, ITextTokenCounter tokenCounter, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTokens);
        ArgumentNullException.ThrowIfNull(tokenCounter);
        using var connection = Open(cancellationToken);
        // The owner check and rows are read in one snapshot to avoid a cross-owner/delete race.
        using var transaction = connection.BeginTransaction(deferred: true);
        if (LoadRecord(connection, transaction, conversationId, context) is null) return Task.FromResult<IReadOnlyList<ConversationMessage>?>(null);
        var selected = new List<ConversationMessage>();
        var currentGroup = new List<ConversationMessage>();
        long? cursor = null;
        long selectedTokens = 0;
        var done = false;
        while (!done)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var command = Command(connection, transaction,
                "SELECT message_json,sequence FROM messages WHERE conversation_id=$id AND ($cursor IS NULL OR sequence<$cursor) ORDER BY sequence DESC LIMIT 128;",
                ("$id", conversationId), ("$cursor", (object?)cursor!));
            using var reader = command.ExecuteReader();
            var page = new List<ConversationMessage>();
            while (reader.Read()) { page.Add(Recount(Deserialize<ConversationMessage>(reader.GetString(0)), tokenCounter)); cursor = reader.GetInt64(1); }
            foreach (var message in page)
            {
                if (currentGroup.Count > 0 && message.TurnId != currentGroup[0].TurnId)
                {
                    if (!AddGroup()) { done = true; break; }
                    currentGroup.Clear();
                }
                currentGroup.Add(message);
            }
            if (page.Count < 128) { if (!done) AddGroup(); done = true; }
        }
        transaction.Commit();
        return Task.FromResult<IReadOnlyList<ConversationMessage>?>(selected);

        bool AddGroup()
        {
            if (currentGroup.Count == 0) return true;
            if (currentGroup[^1].Role != ConversationMessageRole.User) throw new InvalidOperationException("Stored turn is incomplete.");
            var count = currentGroup.Sum(message => (long)message.TokenCount);
            if (selectedTokens + count > maxTokens) return false;
            selected.InsertRange(0, currentGroup.AsEnumerable().Reverse());
            selectedTokens += count;
            return true;
        }
    }

    private static ConversationMessage Recount(ConversationMessage message, ITextTokenCounter counter, bool force = false)
    {
        if (string.IsNullOrWhiteSpace(counter.TokenizerId) || string.IsNullOrWhiteSpace(message.TurnId))
            throw new InvalidOperationException("Typed messages and a versioned tokenizer are required.");
        var count = !force && message.TokenizerId == counter.TokenizerId ? message.TokenCount : CountParts(counter, message.Parts);
        return new ConversationMessage(message.Sequence, message.TurnId, message.Role, message.Parts, message.CreatedAt,
            count, counter.TokenizerId, message.MessageId, message.TurnStatus, message.ApprovalIds);
    }

    public Task<IReadOnlyList<ConversationMessage>?> LoadSummarySourceAsync(string conversationId, PluginExecutionContext context,
        long? afterSequence, long beforeSequence, int maxMessages, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(conversationId);
        ArgumentNullException.ThrowIfNull(context);
        if (afterSequence < 0 || beforeSequence < 0 || maxMessages is <= 0 or > 1024)
            throw new ArgumentOutOfRangeException(nameof(maxMessages));
        using var connection = Open(cancellationToken);
        using var transaction = connection.BeginTransaction(deferred: true);
        if (LoadRecord(connection, transaction, conversationId, context) is null) return Task.FromResult<IReadOnlyList<ConversationMessage>?>(null);
        using var command = Command(connection, transaction, """
            SELECT message_json FROM messages WHERE conversation_id=$id AND sequence<$before AND ($after IS NULL OR sequence>$after)
            ORDER BY sequence DESC LIMIT $limit;
            """, ("$id", conversationId), ("$before", beforeSequence), ("$after", (object?)afterSequence!), ("$limit", maxMessages));
        using var reader = command.ExecuteReader();
        var messages = new List<ConversationMessage>();
        while (reader.Read()) { cancellationToken.ThrowIfCancellationRequested(); messages.Add(Deserialize<ConversationMessage>(reader.GetString(0))); }
        messages.Reverse();
        return Task.FromResult<IReadOnlyList<ConversationMessage>?>(messages);
    }
    private static int CountParts(ITextTokenCounter counter, IReadOnlyList<ConversationContentPart> parts)
    {
        var count = counter.CountTokens(JsonSerializer.Serialize(parts));
        return count > 0 ? count : throw new InvalidOperationException("Tokenizer returned an invalid count.");
    }
    private static List<ConversationMessage> LoadAllMessages(SqliteConnection connection, SqliteTransaction transaction, string id)
    {
        using var command = Command(connection, transaction, "SELECT message_json FROM messages WHERE conversation_id=$id ORDER BY sequence;", ("$id", id));
        using var reader = command.ExecuteReader();
        var messages = new List<ConversationMessage>();
        while (reader.Read()) messages.Add(Deserialize<ConversationMessage>(reader.GetString(0)));
        return messages;
    }
    private static void ValidateStoredHistory(IReadOnlyList<ConversationMessage> messages, long nextSequence)
    {
        var seenTurns = new HashSet<string>(StringComparer.Ordinal);
        string? currentTurn = null;
        ConversationTurnStatus? status = null;
        long prior = -1;
        foreach (var message in messages)
        {
            if (message.Sequence <= prior || message.Sequence >= nextSequence || string.IsNullOrWhiteSpace(message.TurnId))
                throw new InvalidOperationException("Stored conversation sequences are invalid.");
            prior = message.Sequence;
            if (message.TurnId != currentTurn)
            {
                if (message.Role != ConversationMessageRole.User || !seenTurns.Add(message.TurnId))
                    throw new InvalidOperationException("Stored conversation turn boundaries are invalid.");
                currentTurn = message.TurnId;
                status = message.TurnStatus;
            }
            else if (message.Role == ConversationMessageRole.User || message.TurnStatus != status)
                throw new InvalidOperationException("Stored conversation turn is inconsistent.");
        }
    }
    private static List<ToolExecutionEvidence> LoadEvidence(SqliteConnection connection, SqliteTransaction transaction, string id, string turn)
    {
        using var command = Command(connection, transaction, "SELECT evidence_json FROM tool_evidence WHERE conversation_id=$id AND turn_id=$turn ORDER BY ordinal;", ("$id", id), ("$turn", turn));
        using var reader = command.ExecuteReader();
        var evidence = new List<ToolExecutionEvidence>();
        while (reader.Read()) evidence.Add(Deserialize<ToolExecutionEvidence>(reader.GetString(0)));
        return evidence;
    }
    private static Guid[] LoadApprovals(SqliteConnection connection, SqliteTransaction transaction, string id, string turn)
    {
        using var command = Command(connection, transaction, "SELECT approval_id FROM approval_evidence WHERE conversation_id=$id AND turn_id=$turn ORDER BY approval_id;", ("$id", id), ("$turn", turn));
        using var reader = command.ExecuteReader();
        var approvals = new List<Guid>();
        while (reader.Read()) approvals.Add(Guid.Parse(reader.GetString(0)));
        return approvals.ToArray();
    }
}
