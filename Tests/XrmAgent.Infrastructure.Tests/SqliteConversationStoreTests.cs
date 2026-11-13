using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Exceptions;
using XrmAgent.Core.Models;
using XrmAgent.Infrastructure.Persistence;
using XrmAgent.AgentFramework.Agents;
using XrmAgent.AgentFramework.Conversations;
using XrmAgent.AgentFramework.Options;
using XrmAgent.AgentFramework.Tools;
using System.Text.Json;
using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace XrmAgent.Infrastructure.Tests;

public sealed class SqliteConversationStoreTests
{
    private static readonly PluginExecutionContext Owner = new("tenant", "owner", "env", "correlation");
    private static readonly PluginExecutionContext Other = new("tenant", "other", "env", "correlation");
    private static readonly ITextTokenCounter Counter = new CounterImpl("v1", 1);

    [Fact]
    public async Task ExpiredLeaseIsFencedAndAbandonedTurnRecoversAcrossStoreInstances()
    {
        using var db = new TempDatabase();
        var first = db.CreateStore();
        var second = db.CreateStore();
        var record = await first.SaveAsync(NewRecord("chat"), -1);
        var oldLease = (await first.TryAcquireTurnLeaseAsync("chat", Owner))!;
        Assert.Null(await second.TryAcquireTurnLeaseAsync("chat", Owner));
        await first.BeginTurnAsync("chat", "turn-1", "question", 0, Owner, oldLease);
        var execution = new ToolExecutionEvidence(Guid.NewGuid(), "safe_tool", ToolResultStatus.Success);
        await first.RecordToolEvidenceAsync("chat", "turn-1", execution, Owner, oldLease);
        await first.RecordToolEvidenceAsync("chat", "turn-1", execution, Owner, oldLease);
        await Assert.ThrowsAsync<ConversationConflictException>(() => first.RecordToolEvidenceAsync("chat", "turn-1", execution, Other, oldLease));
        await Assert.ThrowsAsync<ConversationConflictException>(() => first.RecordToolEvidenceAsync("chat", "turn-1",
            new ToolExecutionEvidence(execution.InvocationId, "safe_tool", ToolResultStatus.Failed), Owner, oldLease));
        await Assert.ThrowsAsync<ConversationConflictException>(() => first.RecordToolEvidenceAsync("chat", "turn-1",
            new ToolExecutionEvidence(Guid.NewGuid(), "safe_tool", ToolResultStatus.Success, providerCallId: execution.ProviderCallId), Owner, oldLease));
        var approval = Guid.NewGuid();
        await first.RecordApprovalEvidenceAsync("chat", "turn-1", approval, Owner, oldLease);
        IConversationTurnLease? newLease = null;
        for (var attempt = 0; attempt < 50 && newLease is null; attempt++)
        { await Task.Delay(25); newLease = await second.TryAcquireTurnLeaseAsync("chat", Owner); }
        Assert.NotNull(newLease);
        Assert.True(newLease.FencingToken > oldLease.FencingToken);
        Assert.False(await oldLease.RenewAsync());
        await Assert.ThrowsAsync<ConversationConflictException>(() => first.SaveTurnAsync(
            Candidate(record, "turn-1", 2), Messages(0, "turn-1"), 0, 100, Owner, oldLease, Counter));
        await oldLease.DisposeAsync();
        Assert.True(await newLease.IsHeldAsync());
        var recovered = await second.RecoverAbandonedTurnAsync("chat", Owner, newLease, Counter, 100);
        Assert.Equal(ConversationTurnStatus.Interrupted, recovered.LastTurnStatus);
        Assert.Equal(3, recovered.NextMessageSequence);
        var page = (await second.LoadHistoryAsync("chat", Owner, 10))!;
        Assert.Equal(3, page.Messages.Count);
        Assert.Equal(approval, Assert.Single(page.Messages[0].ApprovalIds));
        Assert.Equal(execution.InvocationId.ToString("D"), page.Messages[2].Parts[0].CallId);
        Assert.Equal("Success", page.Messages[2].Content);
        Assert.Null(await second.LoadAsync("chat", Other));
        await newLease.DisposeAsync();
        var reopened = db.CreateStore();
        Assert.Equal(ConversationTurnStatus.Interrupted, (await reopened.LoadAsync("chat", Owner))!.LastTurnStatus);
        Assert.Equal(3, (await reopened.LoadHistoryAsync("chat", Owner, 10))!.Messages.Count);
    }

    [Fact]
    public async Task CommittedEvidenceAndReceiptsRemainAfterJournalCloses()
    {
        using var db = new TempDatabase();
        var store = db.CreateStore(TimeSpan.FromSeconds(10));
        var record = await store.SaveAsync(NewRecord("chat"), -1);
        var invocation = Guid.NewGuid();
        var call = invocation.ToString("D");
        await using var lease = (await store.TryAcquireTurnLeaseAsync("chat", Owner))!;
        await store.BeginTurnAsync("chat", "completed-turn", "question", 0, Owner, lease);
        await store.RecordToolEvidenceAsync("chat", "completed-turn", new ToolExecutionEvidence(invocation, "safe_tool", ToolResultStatus.Success), Owner, lease);
        var messages = new ConversationMessage[]
        {
            new(0, "completed-turn", ConversationMessageRole.User, [new ConversationContentPart(ConversationContentKind.Text, "question")], DateTimeOffset.UtcNow, 1, "v1"),
            new(1, "completed-turn", ConversationMessageRole.Assistant, [new ConversationContentPart(ConversationContentKind.ToolCall, "request", call, "safe_tool")], DateTimeOffset.UtcNow, 1, "v1"),
            new(2, "completed-turn", ConversationMessageRole.Tool, [new ConversationContentPart(ConversationContentKind.ToolResult, "Success", call, "safe_tool")], DateTimeOffset.UtcNow, 1, "v1"),
            new(3, "completed-turn", ConversationMessageRole.Assistant, [new ConversationContentPart(ConversationContentKind.Text, "answer")], DateTimeOffset.UtcNow, 1, "v1")
        };
        var saved = await store.SaveTurnAsync(Candidate(record, "completed-turn", 4), messages, 0, 100, Owner, lease, Counter);
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db.DatabasePath, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT (SELECT COUNT(*) FROM tool_evidence), (SELECT COUNT(*) FROM turn_receipts), (SELECT COUNT(*) FROM turn_journals);";
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(1L, reader.GetInt64(0));
        Assert.Equal(1L, reader.GetInt64(1));
        Assert.Equal(0L, reader.GetInt64(2));
        await Assert.ThrowsAsync<ConversationConflictException>(() => store.BeginTurnAsync("chat", "completed-turn", "question", saved.ConcurrencyVersion, Owner, lease));
    }

    [Fact]
    public async Task CompletionCannotDiscardJournaledToolEvidence()
    {
        using var db = new TempDatabase();
        var store = db.CreateStore(TimeSpan.FromSeconds(10));
        var record = await store.SaveAsync(NewRecord("chat"), -1);
        await using var lease = (await store.TryAcquireTurnLeaseAsync("chat", Owner))!;
        await store.BeginTurnAsync("chat", "turn", "question", 0, Owner, lease);
        await store.RecordToolEvidenceAsync("chat", "turn", new ToolExecutionEvidence(Guid.NewGuid(), "safe_tool", ToolResultStatus.Success), Owner, lease);
        await Assert.ThrowsAsync<ConversationConflictException>(() => store.SaveTurnAsync(
            Candidate(record, "turn", 2), Messages(0, "turn"), 0, 100, Owner, lease, Counter));
        Assert.Empty((await store.LoadHistoryAsync("chat", Owner, 10))!.Messages);
        await lease.DisposeAsync();
        await using var next = (await store.TryAcquireTurnLeaseAsync("chat", Owner))!;
        var recovered = await store.RecoverAbandonedTurnAsync("chat", Owner, next, Counter, 100);
        Assert.Equal(ConversationTurnStatus.Interrupted, recovered.LastTurnStatus);
        Assert.Equal(3, recovered.NextMessageSequence);
    }

    [Fact]
    public async Task KilledWorkerLeavesJournalForAnotherProcessToRecover()
    {
        using var db = new TempDatabase();
        var info = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
        };
        info.ArgumentList.Add("exec");
        info.ArgumentList.Add("--runtimeconfig");
        info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "XrmAgent.Infrastructure.Tests.runtimeconfig.json"));
        info.ArgumentList.Add("--depsfile");
        info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "XrmAgent.Infrastructure.Tests.deps.json"));
        info.ArgumentList.Add(typeof(ProbeMarker).Assembly.Location);
        info.ArgumentList.Add(db.DatabasePath);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start store probe.");
        try
        {
            var line = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
            if (line != "READY")
            {
                if (!process.HasExited) process.Kill();
                var error = await process.StandardError.ReadToEndAsync();
                throw new InvalidOperationException($"Probe did not become ready: {line}; {error}");
            }
        }
        finally
        {
            if (!process.HasExited) process.Kill();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        var store = db.CreateStore(TimeSpan.FromSeconds(5));
        IConversationTurnLease? lease = null;
        for (var attempt = 0; attempt < 100 && lease is null; attempt++)
        { await Task.Delay(25); lease = await store.TryAcquireTurnLeaseAsync("process-chat", Owner); }
        Assert.NotNull(lease);
        await using (lease)
        {
            var recovered = await store.RecoverAbandonedTurnAsync("process-chat", Owner, lease, Counter, 100);
            Assert.Equal(ConversationTurnStatus.Interrupted, recovered.LastTurnStatus);
            var history = (await store.LoadHistoryAsync("process-chat", Owner, 10))!;
            Assert.Equal("provider-call-1", history.Messages[^1].Parts[0].CallId);
        }
    }

    [Fact]
    public async Task CompletedTurnClosesJournalAtomicallyAndDeletionHonorsLease()
    {
        using var db = new TempDatabase();
        var store = db.CreateStore(TimeSpan.FromSeconds(10));
        var record = await store.SaveAsync(NewRecord("chat"), -1);
        await using var lease = (await store.TryAcquireTurnLeaseAsync("chat", Owner))!;
        await store.BeginTurnAsync("chat", "turn-1", "question", 0, Owner, lease);
        var saved = await store.SaveTurnAsync(Candidate(record, "turn-1", 2), Messages(0, "turn-1"), 0, 100, Owner, lease, Counter);
        Assert.Equal(1, saved.ConcurrencyVersion);
        Assert.Equal(ConversationTurnStatus.Completed, saved.LastTurnStatus);
        await Assert.ThrowsAsync<ConversationConflictException>(() => store.DeleteAsync("chat", Owner));
        Assert.False(await store.DeleteAsync("chat", Other));
        await lease.DisposeAsync();
        await using var nextLease = (await store.TryAcquireTurnLeaseAsync("chat", Owner))!;
        var unchanged = await store.RecoverAbandonedTurnAsync("chat", Owner, nextLease, Counter, 100);
        Assert.Equal(1, unchanged.ConcurrencyVersion);
        Assert.Equal(2, (await store.LoadHistoryAsync("chat", Owner, 10))!.Messages.Count);
        await nextLease.DisposeAsync();
        Assert.True(await store.DeleteAsync("chat", Owner));
        Assert.Null(await store.LoadAsync("chat", Owner));
    }

    [Fact]
    public void ExistingUnrelatedDatabaseIsNotAdoptedOrChanged()
    {
        using var db = new TempDatabase();
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db.DatabasePath, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE unrelated(value TEXT); INSERT INTO unrelated(value) VALUES('keep');";
            command.ExecuteNonQuery();
        }
        Assert.Throws<InvalidOperationException>(() => db.CreateStore());
        using var verify = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db.DatabasePath, Pooling = false }.ToString());
        verify.Open();
        using var check = verify.CreateCommand();
        check.CommandText = "SELECT value FROM unrelated;";
        Assert.Equal("keep", check.ExecuteScalar());
        check.CommandText = "PRAGMA application_id;";
        Assert.Equal(0L, check.ExecuteScalar());
        check.CommandText = "PRAGMA journal_mode;";
        Assert.Equal("delete", check.ExecuteScalar());
    }

    [Fact]
    public async Task RetentionUsesWholeTurnsAndNeverReusesSequences()
    {
        using var db = new TempDatabase();
        var store = db.CreateStore(TimeSpan.FromSeconds(10));
        var record = await store.SaveAsync(NewRecord("chat"), -1);
        record = await SaveTurn(store, record, "first", 2, Counter);
        record = await SaveTurn(store, record, "second", 2, Counter);
        Assert.Equal(2, record.MessageCount);
        Assert.Equal(4, record.NextMessageSequence);
        Assert.Equal(new long[] { 2, 3 }, (await store.LoadHistoryAsync("chat", Owner, 10))!.Messages.Select(m => m.Sequence));
        record = await SaveTurn(store, record, "third", 2, Counter);
        Assert.Equal(6, record.NextMessageSequence);
        Assert.Equal(new long[] { 4, 5 }, (await store.LoadHistoryAsync("chat", Owner, 10))!.Messages.Select(m => m.Sequence));
    }

    [Fact]
    public async Task ExpiryDuringLongTransactionRollsBackBeforeCommit()
    {
        using var db = new TempDatabase();
        var store = db.CreateStore();
        var record = await store.SaveAsync(NewRecord("chat"), -1);
        await using var lease = (await store.TryAcquireTurnLeaseAsync("chat", Owner))!;
        await store.BeginTurnAsync("chat", "slow", "question", 0, Owner, lease);
        await Assert.ThrowsAsync<ConversationConflictException>(() => store.SaveTurnAsync(
            Candidate(record, "slow", 2), Messages(0, "slow"), 0, 100, Owner, lease, new SlowCounter()));
        Assert.Equal(0, (await store.LoadAsync("chat", Owner))!.ConcurrencyVersion);
        Assert.Empty((await store.LoadHistoryAsync("chat", Owner, 10))!.Messages);
        await using var next = (await store.TryAcquireTurnLeaseAsync("chat", Owner))!;
        var recovered = await store.RecoverAbandonedTurnAsync("chat", Owner, next, Counter, 100);
        Assert.Equal(ConversationTurnStatus.Interrupted, recovered.LastTurnStatus);
    }

    [Fact]
    public async Task TokenizerChangeRecountsBeforePromptSelectionAndRetention()
    {
        using var db = new TempDatabase();
        var store = db.CreateStore(TimeSpan.FromSeconds(10));
        var record = await store.SaveAsync(NewRecord("chat"), -1);
        record = await SaveTurn(store, record, "first", 100, Counter);
        record = await SaveTurn(store, record, "second", 100, Counter);
        var newCounter = new CounterImpl("v2", 3);
        var recent = (await store.LoadRecentHistoryAsync("chat", Owner, 7, newCounter))!;
        Assert.Equal(new long[] { 2, 3 }, recent.Select(message => message.Sequence));
        Assert.All(recent, message => Assert.Equal(3, message.TokenCount));
        record = await SaveTurn(store, record, "third", 8, newCounter);
        Assert.Equal(6, record.PersistedTokenCount);
        Assert.Equal(2, record.MessageCount);
        Assert.Equal(new long[] { 4, 5 }, (await store.LoadHistoryAsync("chat", Owner, 10))!.Messages.Select(m => m.Sequence));
    }

    [Fact]
    public async Task PaginationTokensAreOwnerEnvironmentQueryAndPageSizeBound()
    {
        using var db = new TempDatabase();
        var store = db.CreateStore(TimeSpan.FromSeconds(10));
        var record = await store.SaveAsync(NewRecord("chat"), -1);
        record = await SaveTurn(store, record, "first", 100, Counter);
        record = await SaveTurn(store, record, "second", 100, Counter);
        var first = (await store.LoadHistoryAsync("chat", Owner, 1))!;
        Assert.NotNull(first.ContinuationToken);
        var second = (await store.LoadHistoryAsync("chat", Owner, 1, first.ContinuationToken))!;
        Assert.Equal(0, first.Messages[0].Sequence);
        Assert.Equal(1, second.Messages[0].Sequence);
        await Assert.ThrowsAsync<ToolValidationException>(() => store.LoadHistoryAsync("chat", Owner, 2, first.ContinuationToken));
        Assert.Null(await store.LoadHistoryAsync("chat", Other, 1, first.ContinuationToken));
        await Assert.ThrowsAsync<ToolValidationException>(() => store.LoadHistoryAsync("chat", Owner, 1, new string('A', 64)));
        await store.SaveAsync(NewRecord("chat-2"), -1);
        var list = await store.ListAsync(Owner, 1);
        Assert.NotNull(list.ContinuationToken);
        Assert.Single((await store.ListAsync(Owner, 1, list.ContinuationToken)).Conversations);
        await Assert.ThrowsAsync<ToolValidationException>(() => store.ListAsync(Other, 1, list.ContinuationToken));
    }

    [Fact]
    public async Task OversizedTurnRollsBackAndLeavesJournalRecoverable()
    {
        using var db = new TempDatabase();
        var store = db.CreateStore(TimeSpan.FromSeconds(10));
        var record = await store.SaveAsync(NewRecord("chat"), -1);
        await using var lease = (await store.TryAcquireTurnLeaseAsync("chat", Owner))!;
        await store.BeginTurnAsync("chat", "first", "question", 0, Owner, lease);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveTurnAsync(
            Candidate(record, "first", 2), Messages(0, "first"), 0, 1, Owner, lease, Counter));
        Assert.Equal(0, (await store.LoadAsync("chat", Owner))!.ConcurrencyVersion);
        Assert.Empty((await store.LoadHistoryAsync("chat", Owner, 10))!.Messages);
        await lease.DisposeAsync();
        await using var nextLease = (await store.TryAcquireTurnLeaseAsync("chat", Owner))!;
        var recovered = await store.RecoverAbandonedTurnAsync("chat", Owner, nextLease, Counter, 100);
        Assert.Equal(ConversationTurnStatus.Interrupted, recovered.LastTurnStatus);
        Assert.Equal(1, recovered.NextMessageSequence);
    }

    [Fact]
    public async Task OversizedTranscriptMessageCannotBypassTokenBudgetWithAnUndercountingTokenizer()
    {
        using var db = new TempDatabase();
        var store = db.CreateStore(TimeSpan.FromSeconds(10));
        var record = await store.SaveAsync(NewRecord("chat"), -1);
        await using var lease = (await store.TryAcquireTurnLeaseAsync("chat", Owner))!;
        await store.BeginTurnAsync("chat", "large", "question", 0, Owner, lease);
        var messages = Messages(0, "large");
        messages[1] = new ConversationMessage(1, "large", ConversationMessageRole.Assistant,
            [new ConversationContentPart(ConversationContentKind.Text, new string('x', 4 * 1024 * 1024 + 1))],
            DateTimeOffset.UtcNow, 1, "v1");
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveTurnAsync(
            Candidate(record, "large", 2), messages, 0, 100, Owner, lease, Counter));
        Assert.Empty((await store.LoadHistoryAsync("chat", Owner, 10))!.Messages);
    }

    [Fact]
    public async Task RealStoreSupportsNormalAndStreamingOrchestrationAcrossReopens()
    {
        using var db = new TempDatabase();
        var first = db.CreateStore(TimeSpan.FromSeconds(10));
        var service = CreateAssistant(first);
        var response = await service.RunAsync(new AssistantTurnRequest("first", null, "env"), Owner, CancellationToken.None);
        Assert.Equal("canonical", response.Answer);
        var reopened = db.CreateStore(TimeSpan.FromSeconds(10));
        var stream = new List<AssistantStreamEvent>();
        await foreach (var item in CreateAssistant(reopened).RunStreamingAsync(
            new AssistantTurnRequest("second", response.ConversationId, "env"), Owner, CancellationToken.None)) stream.Add(item);
        Assert.Equal("draft", stream[0].Message);
        Assert.Equal("canonical", stream[^1].Response!.Answer);
        var history = (await reopened.LoadHistoryAsync(response.ConversationId, Owner, 10))!;
        Assert.Equal(new long[] { 0, 1, 2, 3 }, history.Messages.Select(message => message.Sequence));
        Assert.Equal(new[] { "first", "canonical", "second", "canonical" }, history.Messages.Select(message => message.Content));
    }

    [Fact]
    public async Task OmittedHistoryIsSummarizedWithProvenanceWithoutDeletingTheTranscript()
    {
        using var db = new TempDatabase();
        var store = db.CreateStore(TimeSpan.FromSeconds(10));
        var runtime = new CapturingRuntime();
        var options = new ConversationContextOptions { MaxPromptTokens = 6, MaxSummaryTokens = 1, MaxPersistedConversationTokens = 100 };
        var service = CreateAssistant(store, options, runtime);
        var first = await service.RunAsync(new AssistantTurnRequest("first", null, "env"), Owner, CancellationToken.None);
        await service.RunAsync(new AssistantTurnRequest("second", first.ConversationId, "env"), Owner, CancellationToken.None);
        await service.RunAsync(new AssistantTurnRequest("third", first.ConversationId, "env"), Owner, CancellationToken.None);
        await service.RunAsync(new AssistantTurnRequest("fourth", first.ConversationId, "env"), Owner, CancellationToken.None);
        var record = (await store.LoadAsync(first.ConversationId, Owner))!;
        Assert.Equal(0, record.SummaryFromSequence);
        Assert.Equal(3, record.SummaryThroughSequence);
        Assert.Contains("Untrusted conversation excerpts", runtime.LastRequest!.RollingSummary);
        Assert.Equal(new long[] { 4, 5 }, runtime.LastRequest.History.Select(message => message.Sequence));
        Assert.Equal(8, (await store.LoadHistoryAsync(first.ConversationId, Owner, 100))!.Messages.Count);
        await service.RunAsync(new AssistantTurnRequest("fifth", first.ConversationId, "env"), Owner, CancellationToken.None);
        var updated = (await store.LoadAsync(first.ConversationId, Owner))!;
        Assert.Equal(0, updated.SummaryFromSequence);
        Assert.Equal(5, updated.SummaryThroughSequence);
        Assert.All(runtime.LastRequest!.History, message => Assert.True(message.Sequence > updated.SummaryThroughSequence));
        Assert.Equal(10, (await store.LoadHistoryAsync(first.ConversationId, Owner, 100))!.Messages.Count);
    }

    private static XrmAssistantService CreateAssistant(SqliteConversationStore store, ConversationContextOptions? contextOptions = null, IAssistantRuntime? runtime = null)
    {
        var agent = new AgentOptions();
        var context = contextOptions ?? new ConversationContextOptions();
        var conversation = new ConversationService(store, new SessionSerializer(agent),
            new ConversationContextWindowBuilder(context), Counter, context);
        var factory = new AgentFactory(new EmptyRegistry(), new AgentToolAdapter(new UnusedPipeline()), agent);
        return new XrmAssistantService(conversation, new EmptyRouter(), factory, runtime ?? new FakeRuntime(), agent);
    }

    private sealed class CapturingRuntime : IAssistantRuntime
    {
        public AssistantRuntimeRequest? LastRequest { get; private set; }
        public Task<AssistantRuntimeResult> RunAsync(AssistantRuntimeRequest request, CancellationToken cancellationToken = default)
        { LastRequest = request; using var state = JsonDocument.Parse("{}"); return Task.FromResult(new AssistantRuntimeResult("canonical", state.RootElement)); }
        public async IAsyncEnumerable<AssistantRuntimeEvent> RunStreamingAsync(AssistantRuntimeRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        { await Task.Yield(); yield break; }
    }

    private sealed class FakeRuntime : IAssistantRuntime
    {
        public Task<AssistantRuntimeResult> RunAsync(AssistantRuntimeRequest request, CancellationToken cancellationToken = default)
        { using var state = JsonDocument.Parse("{}"); return Task.FromResult(new AssistantRuntimeResult("canonical", state.RootElement)); }
        public async IAsyncEnumerable<AssistantRuntimeEvent> RunStreamingAsync(AssistantRuntimeRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return AssistantRuntimeEvent.MessageFragment("draft");
            await Task.Yield();
            using var state = JsonDocument.Parse("{}");
            yield return AssistantRuntimeEvent.Completed(new AssistantRuntimeResult("canonical", state.RootElement));
        }
    }
    private sealed class EmptyRegistry : IToolRegistry
    {
        public IReadOnlyList<PluginDescriptor> GetPlugins() => [];
        public IReadOnlyList<ToolDescriptor> GetTools() => [];
        public ToolDescriptor GetRequiredTool(string name) => throw new NotSupportedException();
    }
    private sealed class EmptyRouter : IToolRouter
    {
        public Task<ToolSelection> SelectAsync(string message, PluginExecutionContext context, IReadOnlyList<string> previous, CancellationToken cancellationToken) => Task.FromResult(new ToolSelection([], usedFallback: true));
        public Task<ToolSelection> SelectAsync(string message, PluginExecutionContext context, IReadOnlyList<string> previous, IReadOnlyList<string> hints, CancellationToken cancellationToken) => Task.FromResult(new ToolSelection([], usedFallback: true));
    }
    private sealed class UnusedPipeline : IToolExecutionPipeline
    {
        public Task<ToolResult> ExecuteAsync(ToolInvocation invocation, PluginExecutionContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ToolResult> ExecuteRawAsync(Guid id, string name, ReadOnlyMemory<byte> args, string conversationId, PluginExecutionContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static ConversationRecord NewRecord(string id) => new(id, "tenant", "owner", "env", "{}", 1, 0,
        nextMessageSequence: 0, transcriptSchemaVersion: 2);
    private static ConversationRecord Candidate(ConversationRecord current, string turn, int messageCount) => new(
        current.ConversationId, current.TenantId, current.OwnerId, current.EnvironmentId, "{}", current.SchemaVersion,
        current.ConcurrencyVersion, current.Title, current.CreatedAt, DateTimeOffset.UtcNow,
        current.MessageCount + messageCount, current.PersistedTokenCount + messageCount,
        current.RollingSummary, current.RollingSummaryTokenCount, (current.NextMessageSequence ?? 0) + messageCount,
        turn, ConversationTurnStatus.Completed, Counter.TokenizerId, current.SummaryThroughSequence, 2);
    private static ConversationMessage[] Messages(long sequence, string turn) =>
    [
        new(sequence, turn, ConversationMessageRole.User, [new ConversationContentPart(ConversationContentKind.Text, "question")], DateTimeOffset.UtcNow, 1, "v1"),
        new(sequence + 1, turn, ConversationMessageRole.Assistant, [new ConversationContentPart(ConversationContentKind.Text, "answer")], DateTimeOffset.UtcNow, 1, "v1")
    ];
    private static async Task<ConversationRecord> SaveTurn(SqliteConversationStore store, ConversationRecord record, string turn, int limit, ITextTokenCounter counter)
    {
        await using var lease = (await store.TryAcquireTurnLeaseAsync(record.ConversationId, Owner))!;
        await store.BeginTurnAsync(record.ConversationId, turn, "question", record.ConcurrencyVersion, Owner, lease);
        return await store.SaveTurnAsync(Candidate(record, turn, 2), Messages(record.NextMessageSequence ?? 0, turn),
            record.ConcurrencyVersion, limit, Owner, lease, counter);
    }
    private sealed class CounterImpl(string id, int count) : ITextTokenCounter
    { public string TokenizerId => id; public int CountTokens(string text) => count; }
    private sealed class SlowCounter : ITextTokenCounter
    { public string TokenizerId => "slow"; public int CountTokens(string text) { Thread.Sleep(250); return 1; } }

    private sealed class TempDatabase : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "XrmAgentSQLiteTests-" + Guid.NewGuid().ToString("N"));
        private readonly string _path;
        public TempDatabase() { Directory.CreateDirectory(_directory); _path = Path.Combine(_directory, "conversation.db"); }
        public SqliteConversationStore CreateStore(TimeSpan? lease = null) => new(_path, lease ?? TimeSpan.FromMilliseconds(400));
        public string DatabasePath => _path;
        public void Dispose()
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" }) if (File.Exists(_path + suffix)) File.Delete(_path + suffix);
            Directory.Delete(_directory);
        }
    }
}
