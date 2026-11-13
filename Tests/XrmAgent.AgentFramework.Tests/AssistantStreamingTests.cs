using System.Text.Json;
using XrmAgent.AgentFramework.Agents;
using XrmAgent.AgentFramework.Conversations;
using XrmAgent.AgentFramework.Options;
using XrmAgent.AgentFramework.Tools;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;
using XrmAgent.Core.Exceptions;

namespace XrmAgent.AgentFramework.Tests;

public sealed class AssistantStreamingTests
{
    private static readonly PluginExecutionContext Context = new("tenant", "caller", "environment", "correlation");

    [Fact]
    public async Task CompletedStreamPersistsAndReturnsCanonicalFinalAnswer()
    {
        var store = new Store();
        var service = CreateService(store, waitForCancellation: false);
        var events = new List<AssistantStreamEvent>();
        await foreach (var update in service.RunStreamingAsync(new AssistantTurnRequest("question", null, "environment"), Context, CancellationToken.None))
            events.Add(update);

        Assert.Equal("draft", events[0].Message);
        Assert.Equal("canonical answer", events[^1].Response!.Answer);
        Assert.Equal("canonical answer", store.SavedMessages[^1].Content);
        Assert.True(store.Lease.Disposed);
    }

    [Fact]
    public async Task CancelledStreamRecordsInterruptionAndReleasesLease()
    {
        var store = new Store();
        var service = CreateService(store, waitForCancellation: true);
        using var cancellation = new CancellationTokenSource();
        var stream = service.RunStreamingAsync(new AssistantTurnRequest("question", null, "environment"), Context, cancellation.Token)
            .GetAsyncEnumerator(cancellation.Token);
        Assert.True(await stream.MoveNextAsync());
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await stream.MoveNextAsync());
        await stream.DisposeAsync();

        Assert.Single(store.SavedMessages);
        Assert.Equal(ConversationTurnStatus.Interrupted, store.SavedMessages[0].TurnStatus);
        Assert.True(store.Lease.Disposed);
    }

    [Fact]
    public async Task DisposedPartialStreamIsRecordedAsInterruptedWithoutCancellation()
    {
        var store = new Store();
        var stream = CreateService(store, true).RunStreamingAsync(
            new AssistantTurnRequest("question", null, "environment"), Context, CancellationToken.None).GetAsyncEnumerator();
        Assert.True(await stream.MoveNextAsync());
        await stream.DisposeAsync();
        Assert.Equal(ConversationTurnStatus.Interrupted, store.SavedRecord!.LastTurnStatus);
    }

    [Fact]
    public async Task ExistingConversationDistinguishesInvisibleFromBusyBeforeRuntimeExecution()
    {
        var store = new Store();
        var service = CreateService(store, waitForCancellation: false);
        var request = new AssistantTurnRequest("question", "existing", "environment");
        await Assert.ThrowsAsync<ConversationNotFoundException>(() => service.RunAsync(request, Context, CancellationToken.None));

        await store.SaveAsync(new ConversationRecord("existing", "tenant", "other-user", "environment", "{}", 1, 0), -1);
        await Assert.ThrowsAsync<ConversationNotFoundException>(() => service.RunAsync(request, Context, CancellationToken.None));

        await store.SaveAsync(new ConversationRecord("existing", "tenant", "caller", "environment", "{}", 1, 0), -1);
        store.Busy = true;
        await Assert.ThrowsAsync<ConversationConflictException>(() => service.RunAsync(request, Context, CancellationToken.None));
    }

    [Fact]
    public async Task TypedRefusalAndApprovalOnlyResultsPersistWithoutInventingAnAnswer()
    {
        using var state = JsonDocument.Parse("{}");
        var refusal = new AssistantRuntimeResult("", state.RootElement, outputMessages:
            [new AssistantOutputMessage(ConversationMessageRole.Assistant,
                [new ConversationContentPart(ConversationContentKind.Refusal, "Cannot help", partId: "part")], "message")]);
        var store = new Store();
        var response = await CreateService(store, false, new FixedRuntime(refusal)).RunAsync(
            new AssistantTurnRequest("question", null, "environment"), Context, CancellationToken.None);
        Assert.Equal("", response.Answer);
        Assert.Equal(ConversationContentKind.Refusal, store.SavedMessages[1].Parts[0].Kind);
        Assert.Equal("message", response.Messages[0].MessageId);
        var approval = new ApprovalRequest(Guid.NewGuid(), "hash", "tenant", "caller", "environment", DateTimeOffset.UtcNow.AddMinutes(1), ApprovalDecision.Pending, false);
        var approvalOnly = new AssistantRuntimeResult("", state.RootElement, pendingApprovals: [approval]);
        var approvalStore = new Store();
        var approvalResponse = await CreateService(approvalStore, false, new FixedRuntime(approvalOnly)).RunAsync(
            new AssistantTurnRequest("question", null, "environment"), Context, CancellationToken.None);
        Assert.Single(approvalResponse.PendingApprovals);
        Assert.Single(approvalStore.SavedMessages);
        Assert.Equal(approval.ApprovalId, Assert.Single(approvalStore.SavedMessages[0].ApprovalIds));
        Assert.Equal(ConversationTurnStatus.Completed, approvalStore.SavedRecord!.LastTurnStatus);
    }

    [Fact]
    public async Task SequenceAllocationUsesMonotonicCounterInsteadOfRetainedCount()
    {
        using var json = JsonDocument.Parse("{}");
        var store = new Store();
        await store.SaveAsync(new ConversationRecord("existing", "tenant", "caller", "environment", "{}", 1, 0,
            messageCount: 2, nextMessageSequence: 42, transcriptSchemaVersion: 2), -1);
        await CreateService(store, false, new FixedRuntime(new AssistantRuntimeResult("answer", json.RootElement))).RunAsync(
            new AssistantTurnRequest("question", "existing", "environment"), Context, CancellationToken.None);
        Assert.Equal(new long[] { 42, 43 }, store.SavedMessages.Select(x => x.Sequence));
        Assert.Equal(44, store.SavedRecord!.NextMessageSequence);
    }

    [Fact]
    public async Task FailedStreamPersistsKnownToolEvidenceAndNoCompletedAnswer()
    {
        var store = new Store();
        var service = CreateService(store, false, new FailingRuntime());
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in service.RunStreamingAsync(new AssistantTurnRequest("question", null, "environment"), Context, CancellationToken.None)) { }
        });
        Assert.Equal(ConversationTurnStatus.Failed, store.SavedRecord!.LastTurnStatus);
        Assert.Equal(ConversationContentKind.ToolResult, store.SavedMessages[^1].Parts[0].Kind);
        Assert.All(store.SavedMessages, m => Assert.Equal(ConversationTurnStatus.Failed, m.TurnStatus));
    }

    [Fact]
    public async Task FailedNonStreamingRunRetainsOutcomeCapturedByTheToolWrapper()
    {
        var store = new Store();
        var agentOptions = new AgentOptions();
        var contextOptions = new ConversationContextOptions();
        var conversation = new ConversationService(store, new SessionSerializer(agentOptions),
            new ConversationContextWindowBuilder(contextOptions), new Counter(), contextOptions);
        var pipeline = new SuccessfulPipeline();
        var factory = new AgentFactory(new SingleRegistry(), new AgentToolAdapter(pipeline), agentOptions);
        var service = new XrmAssistantService(conversation, new SelectedRouter(), factory, new ToolThenFailRuntime(), agentOptions);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunAsync(
            new AssistantTurnRequest("question", null, "environment"), Context, CancellationToken.None));
        Assert.True(pipeline.Called);
        Assert.Equal("provider-call-1", Assert.Single(store.JournalEvidence).ProviderCallId);
        Assert.Equal(ConversationTurnStatus.Failed, store.SavedRecord!.LastTurnStatus);
        Assert.Equal(ConversationContentKind.ToolResult, store.SavedMessages[^1].Parts[0].Kind);
        Assert.Equal("Success", store.SavedMessages[^1].Parts[0].Text);
    }

    [Fact]
    public async Task DuplicateProviderCallIdCannotExecuteASecondTool()
    {
        var store = new Store();
        var agentOptions = new AgentOptions();
        var contextOptions = new ConversationContextOptions();
        var conversation = new ConversationService(store, new SessionSerializer(agentOptions),
            new ConversationContextWindowBuilder(contextOptions), new Counter(), contextOptions);
        var pipeline = new SuccessfulPipeline();
        var factory = new AgentFactory(new SingleRegistry(), new AgentToolAdapter(pipeline), agentOptions);
        var service = new XrmAssistantService(conversation, new SelectedRouter(), factory, new DuplicateCallRuntime(), agentOptions);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunAsync(
            new AssistantTurnRequest("question", null, "environment"), Context, CancellationToken.None));
        Assert.Equal(1, pipeline.CallCount);
        Assert.Single(store.JournalEvidence);
    }

    [Fact]
    public async Task InterruptedStreamPreservesKnownApprovalReference()
    {
        var store = new Store();
        var runtime = new ApprovalThenFailureRuntime();
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in CreateService(store, false, runtime).RunStreamingAsync(
                new AssistantTurnRequest("question", null, "environment"), Context, CancellationToken.None)) { }
        });
        Assert.Equal(runtime.ApprovalId, Assert.Single(store.SavedMessages[0].ApprovalIds));
        Assert.Equal(ConversationTurnStatus.Failed, store.SavedRecord!.LastTurnStatus);
    }

    [Fact]
    public async Task SharedDeadlineCoversRuntimeAndPersistsTimeout()
    {
        var store = new Store();
        var options = new AgentOptions { MaxTurnDurationSeconds = 1 };
        var service = CreateService(store, false, new SlowRuntime(), options);
        await Assert.ThrowsAsync<AssistantTurnTimeoutException>(() => service.RunAsync(
            new AssistantTurnRequest("question", null, "environment"), Context, CancellationToken.None));
        Assert.Equal(ConversationTurnStatus.TimedOut, store.SavedRecord!.LastTurnStatus);
    }

    [Fact]
    public async Task SharedDeadlineAlsoCoversRoutingBeforeRuntimeStarts()
    {
        var store = new Store();
        var options = new AgentOptions { MaxTurnDurationSeconds = 1 };
        var service = CreateService(store, false, new SlowRuntime(), options, new SlowRouter());
        await Assert.ThrowsAsync<AssistantTurnTimeoutException>(() => service.RunAsync(
            new AssistantTurnRequest("question", null, "environment"), Context, CancellationToken.None));
        Assert.Null(store.SavedRecord);
        Assert.True(store.Lease.Disposed);
    }

    [Fact]
    public async Task StreamingDeadlinePersistsTimeoutAndReportsTimeoutException()
    {
        var store = new Store();
        var service = CreateService(store, true, options: new AgentOptions { MaxTurnDurationSeconds = 1 });
        await Assert.ThrowsAsync<AssistantTurnTimeoutException>(async () =>
        {
            await foreach (var _ in service.RunStreamingAsync(new AssistantTurnRequest("question", null, "environment"), Context, CancellationToken.None)) { }
        });
        Assert.Equal(ConversationTurnStatus.TimedOut, store.SavedRecord!.LastTurnStatus);
    }

    [Fact]
    public async Task LeaseRenewalFailureCancelsRunningTurnAndRejectsCleanup()
    {
        var store = new Store();
        store.Lease.FailRenew = true;
        store.Lease.Interval = TimeSpan.FromMilliseconds(25);
        var service = CreateService(store, false, new SlowRuntime());
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunAsync(
            new AssistantTurnRequest("question", null, "environment"), Context, CancellationToken.None));
        Assert.Null(store.SavedRecord);
        Assert.True(store.Lease.Disposed);
    }

    [Fact]
    public async Task TypedStreamingContentAndCanonicalResultUseTheSameParts()
    {
        var store = new Store();
        var events = new List<AssistantStreamEvent>();
        await foreach (var item in CreateService(store, false, new TypedRuntime()).RunStreamingAsync(
            new AssistantTurnRequest("question", null, "environment"), Context, CancellationToken.None)) events.Add(item);
        Assert.Equal(AssistantStreamEventKind.Content, events[0].Kind);
        Assert.Equal("message", events[0].ContentMessageId);
        Assert.Equal(ConversationContentKind.ThinkingSummary, events[0].ContentPart!.Kind);
        Assert.Equal(" ", events[1].ContentPart!.Text);
        Assert.Equal("part", store.SavedMessages[1].Parts[0].PartId);
        Assert.Equal("part", events[^1].Response!.Messages[0].Parts[0].PartId);
    }

    [Fact]
    public async Task RuntimeCannotEmitMoreEventsAfterCompleted()
    {
        var store = new Store();
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in CreateService(store, false, new LateEventRuntime()).RunStreamingAsync(
                new AssistantTurnRequest("question", null, "environment"), Context, CancellationToken.None)) { }
        });
        Assert.Equal(ConversationTurnStatus.Failed, store.SavedRecord!.LastTurnStatus);
    }

    [Fact]
    public async Task ExpiredFenceCannotCommitACompletedOrInterruptedTurn()
    {
        using var json = JsonDocument.Parse("{}");
        var store = new Store { RejectFence = true };
        var service = CreateService(store, false, new FixedRuntime(new AssistantRuntimeResult("answer", json.RootElement)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunAsync(
            new AssistantTurnRequest("question", null, "environment"), Context, CancellationToken.None));
        Assert.Null(store.SavedRecord);
        Assert.Empty(store.SavedMessages);
    }

    [Fact]
    public void TypedResultsRejectOrphanAndDuplicateToolResults()
    {
        using var json = JsonDocument.Parse("{}");
        var orphan = new AssistantOutputMessage(ConversationMessageRole.Tool,
            [new ConversationContentPart(ConversationContentKind.ToolResult, "ok", "id", "tool")]);
        Assert.Throws<ArgumentException>(() => new AssistantRuntimeResult("", json.RootElement, outputMessages: [orphan]));
    }

    [Fact]
    public void CompletedTypedToolResultsMustMatchGuardedProviderAndInvocationIds()
    {
        using var json = JsonDocument.Parse("{}");
        var invocation = Guid.NewGuid();
        var messages = new[]
        {
            new AssistantOutputMessage(ConversationMessageRole.Assistant, [new ConversationContentPart(ConversationContentKind.ToolCall, "request", "provider-call", "safe_tool")]),
            new AssistantOutputMessage(ConversationMessageRole.Tool, [new ConversationContentPart(ConversationContentKind.ToolResult, "Success", "provider-call", "safe_tool")])
        };
        var unmatched = new ToolExecutionRecord("safe_tool", new ToolResult(ToolResultStatus.Success), invocation);
        Assert.Throws<ArgumentException>(() => new AssistantRuntimeResult("", json.RootElement, [unmatched], outputMessages: messages));
        var matched = new ToolExecutionRecord("safe_tool", new ToolResult(ToolResultStatus.Success), invocation, "provider-call");
        var result = new AssistantRuntimeResult("", json.RootElement, [matched], outputMessages: messages);
        Assert.Equal(invocation, result.ToolExecutions[0].InvocationId);
        Assert.Equal("provider-call", result.ToolExecutions[0].ProviderCallId);
    }

    [Fact]
    public void TypedTranscriptAndRecordRoundTripWithoutLosingSequenceOrTurnStatus()
    {
        var message = new ConversationMessage(17, "turn", ConversationMessageRole.Assistant,
            [new ConversationContentPart(ConversationContentKind.ThinkingSummary, "summary", partId: "part"),
             new ConversationContentPart(ConversationContentKind.Refusal, "refusal")],
            DateTimeOffset.UtcNow, 12, "tokenizer", "message", ConversationTurnStatus.Interrupted);
        var json = JsonSerializer.Serialize(message, XrmJson.Options);
        var restored = JsonSerializer.Deserialize<ConversationMessage>(json, XrmJson.Options)!;
        Assert.Equal(17, restored.Sequence);
        Assert.Equal("turn", restored.TurnId);
        Assert.Equal(ConversationTurnStatus.Interrupted, restored.TurnStatus);
        Assert.Equal("part", restored.Parts[0].PartId);
        Assert.Equal(ConversationContentKind.Refusal, restored.Parts[1].Kind);
        var record = new ConversationRecord("id", "tenant", "caller", "environment", "{}", 1, 3,
            messageCount: 2, nextMessageSequence: 18, lastTurnId: "turn", lastTurnStatus: ConversationTurnStatus.Interrupted,
            tokenizerId: "tokenizer", transcriptSchemaVersion: 2);
        var reloaded = JsonSerializer.Deserialize<ConversationRecord>(JsonSerializer.Serialize(record, XrmJson.Options), XrmJson.Options)!;
        Assert.Equal(18, reloaded.NextMessageSequence);
        Assert.Equal(ConversationTurnStatus.Interrupted, reloaded.LastTurnStatus);
        var legacy = new ConversationRecord("id", "tenant", "caller", "environment", "{}", 1, 0, messageCount: 2);
        var legacyReloaded = JsonSerializer.Deserialize<ConversationRecord>(JsonSerializer.Serialize(legacy, XrmJson.Options), XrmJson.Options)!;
        Assert.False(legacyReloaded.HasMonotonicSequence);
        const string oldShape = """{"conversationId":"id","tenantId":"tenant","ownerId":"caller","environmentId":"environment","serializedSession":"{}","schemaVersion":1,"concurrencyVersion":0,"createdAt":"2026-01-01T00:00:00Z","lastActivityAt":"2026-01-01T00:00:00Z","messageCount":2,"persistedTokenCount":2}""";
        var oldReloaded = JsonSerializer.Deserialize<ConversationRecord>(oldShape, XrmJson.Options)!;
        Assert.False(oldReloaded.HasMonotonicSequence);
        Assert.Equal(1, oldReloaded.TranscriptSchemaVersion);
    }

    [Fact]
    public async Task LegacyTranscriptsMustBeMigratedEvenWhenTheirNextSequenceIsKnown()
    {
        var store = new Store();
        await store.SaveAsync(new ConversationRecord("existing", "tenant", "caller", "environment", "{}", 1, 0,
            messageCount: 2, nextMessageSequence: 2, transcriptSchemaVersion: 1), -1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateService(store, false).RunAsync(
            new AssistantTurnRequest("question", "existing", "environment"), Context, CancellationToken.None));
        Assert.True(store.Lease.Disposed);
    }

    [Fact]
    public async Task TokenCountsAreRecalculatedWhenTokenizerChanges()
    {
        var store = new Store();
        await store.SaveAsync(new ConversationRecord("existing", "tenant", "caller", "environment", "{}", 1, 0,
            messageCount: 2, nextMessageSequence: 2, transcriptSchemaVersion: 2), -1);
        store.History = [
            new ConversationMessage(0, "old-turn", ConversationMessageRole.User,
                [new ConversationContentPart(ConversationContentKind.Text, "question")], DateTimeOffset.UtcNow, 100, "old-tokenizer"),
            new ConversationMessage(1, "old-turn", ConversationMessageRole.Assistant,
                [new ConversationContentPart(ConversationContentKind.Text, "answer")], DateTimeOffset.UtcNow, 100, "old-tokenizer")];
        var options = new ConversationContextOptions { MaxPromptTokens = 10 };
        var agentOptions = new AgentOptions();
        var conversation = new ConversationService(store, new SessionSerializer(agentOptions), new ConversationContextWindowBuilder(options), new Counter(), options);
        await using var state = await conversation.LoadOrCreateAsync(new AssistantTurnRequest("next", "existing", "environment"), Context, CancellationToken.None);
        Assert.Equal(3, state.ContextWindow.PromptTokenCount);
        Assert.All(state.ContextWindow.Messages, message => Assert.Equal(1, message.TokenCount));
        Assert.All(state.ContextWindow.Messages, message => Assert.Equal("unit-tokenizer-v1", message.TokenizerId));
    }

    [Fact]
    public async Task StaleTokenTotalsDoNotOverflowBeforeStoreCanRecount()
    {
        using var json = JsonDocument.Parse("{}");
        var store = new Store();
        await store.SaveAsync(new ConversationRecord("existing", "tenant", "caller", "environment", "{}", 1, 0,
            messageCount: 2, persistedTokenCount: int.MaxValue, nextMessageSequence: 2,
            tokenizerId: "old-tokenizer", transcriptSchemaVersion: 2), -1);
        await CreateService(store, false, new FixedRuntime(new AssistantRuntimeResult("answer", json.RootElement))).RunAsync(
            new AssistantTurnRequest("question", "existing", "environment"), Context, CancellationToken.None);
        Assert.Equal(2, store.SavedRecord!.PersistedTokenCount);
    }

    private static XrmAssistantService CreateService(Store store, bool waitForCancellation, IAssistantRuntime? runtime = null, AgentOptions? options = null, IToolRouter? router = null)
    {
        var agentOptions = options ?? new AgentOptions();
        var contextOptions = new ConversationContextOptions();
        var conversation = new ConversationService(store, new SessionSerializer(agentOptions),
            new ConversationContextWindowBuilder(contextOptions), new Counter(), contextOptions);
        var factory = new AgentFactory(new EmptyRegistry(), new AgentToolAdapter(new UnusedPipeline()), agentOptions);
        return new XrmAssistantService(conversation, router ?? new EmptyRouter(), factory, runtime ?? new Runtime(waitForCancellation), agentOptions);
    }

    private sealed class FixedRuntime(AssistantRuntimeResult result) : IAssistantRuntime
    {
        public Task<AssistantRuntimeResult> RunAsync(AssistantRuntimeRequest request, CancellationToken cancellationToken = default) => Task.FromResult(result);
        public async IAsyncEnumerable<AssistantRuntimeEvent> RunStreamingAsync(AssistantRuntimeRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        { await Task.Yield(); yield return AssistantRuntimeEvent.Completed(result); }
    }
    private sealed class SlowRuntime : IAssistantRuntime
    {
        public async Task<AssistantRuntimeResult> RunAsync(AssistantRuntimeRequest request, CancellationToken cancellationToken = default)
        { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); throw new NotSupportedException(); }
        public async IAsyncEnumerable<AssistantRuntimeEvent> RunStreamingAsync(AssistantRuntimeRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); yield break; }
    }
    private sealed class FailingRuntime : IAssistantRuntime
    {
        public Task<AssistantRuntimeResult> RunAsync(AssistantRuntimeRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async IAsyncEnumerable<AssistantRuntimeEvent> RunStreamingAsync(AssistantRuntimeRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return AssistantRuntimeEvent.ToolOutcome(new ToolExecutionRecord("safe_tool", new ToolResult(ToolResultStatus.Success)));
            await Task.Yield();
            throw new InvalidOperationException("failed");
        }
    }
    private sealed class TypedRuntime : IAssistantRuntime
    {
        public Task<AssistantRuntimeResult> RunAsync(AssistantRuntimeRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async IAsyncEnumerable<AssistantRuntimeEvent> RunStreamingAsync(AssistantRuntimeRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var part = new ConversationContentPart(ConversationContentKind.ThinkingSummary, "Displayable", partId: "part");
            yield return AssistantRuntimeEvent.Content("message", part);
            yield return AssistantRuntimeEvent.Content("message", new ConversationContentPart(ConversationContentKind.Text, " ", partId: "whitespace", phase: ConversationContentPhase.Progress));
            await Task.Yield();
            using var state = JsonDocument.Parse("{}");
            yield return AssistantRuntimeEvent.Completed(new AssistantRuntimeResult("", state.RootElement,
                outputMessages: [new AssistantOutputMessage(ConversationMessageRole.Assistant, [part], "message")]));
        }
    }
    private sealed class ApprovalThenFailureRuntime : IAssistantRuntime
    {
        public Guid ApprovalId { get; } = Guid.NewGuid();
        public Task<AssistantRuntimeResult> RunAsync(AssistantRuntimeRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async IAsyncEnumerable<AssistantRuntimeEvent> RunStreamingAsync(AssistantRuntimeRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return AssistantRuntimeEvent.ApprovalNeeded(new ApprovalRequest(ApprovalId, "hash", "tenant", "caller", "environment", DateTimeOffset.UtcNow.AddMinutes(1), ApprovalDecision.Pending, false));
            await Task.Yield();
            throw new InvalidOperationException("failed");
        }
    }
    private sealed class LateEventRuntime : IAssistantRuntime
    {
        public Task<AssistantRuntimeResult> RunAsync(AssistantRuntimeRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async IAsyncEnumerable<AssistantRuntimeEvent> RunStreamingAsync(AssistantRuntimeRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            using var state = JsonDocument.Parse("{}");
            yield return AssistantRuntimeEvent.Completed(new AssistantRuntimeResult("answer", state.RootElement));
            await Task.Yield();
            yield return AssistantRuntimeEvent.MessageFragment("late");
        }
    }

    private sealed class Runtime(bool waitForCancellation) : IAssistantRuntime
    {
        public Task<AssistantRuntimeResult> RunAsync(AssistantRuntimeRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async IAsyncEnumerable<AssistantRuntimeEvent> RunStreamingAsync(AssistantRuntimeRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return AssistantRuntimeEvent.MessageFragment("draft");
            if (waitForCancellation) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            using var state = JsonDocument.Parse("{}");
            yield return AssistantRuntimeEvent.Completed(new AssistantRuntimeResult("canonical answer", state.RootElement));
        }
    }

    private sealed class Store : IConversationStore
    {
        private ConversationRecord? _record;
        internal Lease Lease { get; } = new();
        internal bool Busy { get; set; }
        internal bool RejectFence { get; set; }
        internal ConversationRecord? SavedRecord { get; private set; }
        internal IReadOnlyList<ConversationMessage> History { get; set; } = [];
        internal List<ToolExecutionEvidence> JournalEvidence { get; } = [];
        internal List<Guid> JournalApprovals { get; } = [];
        internal bool JournalStarted { get; private set; }
        internal IReadOnlyList<ConversationMessage> SavedMessages { get; private set; } = [];
        public Task<ConversationRecord> SaveAsync(ConversationRecord record, long expectedVersion, CancellationToken cancellationToken = default)
        { _record = record; Lease.Id = record.ConversationId; return Task.FromResult(record); }
        public Task<ConversationRecord?> LoadAsync(string id, PluginExecutionContext context, CancellationToken cancellationToken = default) => Task.FromResult(_record);
        public Task<IReadOnlyList<ConversationMessage>?> LoadRecentHistoryAsync(string id, PluginExecutionContext context, int maxTokens, ITextTokenCounter tokenCounter, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ConversationMessage>?>(History);
        public Task<IReadOnlyList<ConversationMessage>?> LoadSummarySourceAsync(string id, PluginExecutionContext context, long? afterSequence, long beforeSequence, int maxMessages, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ConversationMessage>?>(History.Where(message => message.Sequence < beforeSequence && (afterSequence is null || message.Sequence > afterSequence)).TakeLast(maxMessages).ToArray());
        public Task<IConversationTurnLease?> TryAcquireTurnLeaseAsync(string id, PluginExecutionContext context, CancellationToken cancellationToken = default) => Task.FromResult<IConversationTurnLease?>(Busy ? null : Lease);
        public Task<ConversationRecord> RecoverAbandonedTurnAsync(string id, PluginExecutionContext context, IConversationTurnLease lease, ITextTokenCounter tokenCounter, int maximumPersistedTokenCount, CancellationToken cancellationToken = default) => Task.FromResult(_record!);
        public Task BeginTurnAsync(string id, string turnId, string userMessage, long expectedVersion, PluginExecutionContext context, IConversationTurnLease lease, CancellationToken cancellationToken = default)
        { JournalStarted = true; return Task.CompletedTask; }
        public Task RecordToolEvidenceAsync(string id, string turnId, ToolExecutionEvidence evidence, PluginExecutionContext context, IConversationTurnLease lease, CancellationToken cancellationToken = default)
        { JournalEvidence.Add(evidence); return Task.CompletedTask; }
        public Task RecordApprovalEvidenceAsync(string id, string turnId, Guid approvalId, PluginExecutionContext context, IConversationTurnLease lease, CancellationToken cancellationToken = default)
        { JournalApprovals.Add(approvalId); return Task.CompletedTask; }
        public Task<ConversationRecord> SaveTurnAsync(ConversationRecord record, IReadOnlyList<ConversationMessage> messages, long expectedVersion, int maxTokens, PluginExecutionContext context, IConversationTurnLease lease, ITextTokenCounter tokenCounter, CancellationToken cancellationToken = default)
        {
            if (RejectFence || lease.FencingToken != Lease.FencingToken || Lease.Disposed) throw new ConversationConflictException();
            SavedMessages = messages; SavedRecord = record; _record = record; return Task.FromResult(record);
        }
        public Task<ConversationPage> ListAsync(PluginExecutionContext context, int pageSize, string? token = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ConversationHistoryPage?> LoadHistoryAsync(string id, PluginExecutionContext context, int pageSize, string? token = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> DeleteAsync(string id, PluginExecutionContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class Lease : IConversationTurnLease
    {
        internal string Id { get; set; } = string.Empty;
        internal bool Disposed { get; private set; }
        internal bool FailRenew { get; set; }
        internal bool Expired { get; private set; }
        internal TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(30);
        public string ConversationId => Id;
        public long FencingToken => 1;
        public TimeSpan RenewalInterval => Interval;
        public Task<bool> IsHeldAsync(CancellationToken cancellationToken = default) => Task.FromResult(!Disposed && !Expired);
        public Task<bool> RenewAsync(CancellationToken cancellationToken = default) { Expired = FailRenew; return Task.FromResult(!Disposed && !Expired); }
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }
    private sealed class Counter : ITextTokenCounter { public string TokenizerId => "unit-tokenizer-v1"; public int CountTokens(string text) => 1; }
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
    private sealed class SlowRouter : IToolRouter
    {
        public async Task<ToolSelection> SelectAsync(string message, PluginExecutionContext context, IReadOnlyList<string> previous, CancellationToken cancellationToken)
        { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); throw new NotSupportedException(); }
        public async Task<ToolSelection> SelectAsync(string message, PluginExecutionContext context, IReadOnlyList<string> previous, IReadOnlyList<string> hints, CancellationToken cancellationToken)
        { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); throw new NotSupportedException(); }
    }
    private sealed class SelectedRouter : IToolRouter
    {
        public Task<ToolSelection> SelectAsync(string message, PluginExecutionContext context, IReadOnlyList<string> previous, CancellationToken cancellationToken) => Task.FromResult(new ToolSelection(["safe_tool"]));
        public Task<ToolSelection> SelectAsync(string message, PluginExecutionContext context, IReadOnlyList<string> previous, IReadOnlyList<string> hints, CancellationToken cancellationToken) => Task.FromResult(new ToolSelection(["safe_tool"]));
    }
    private sealed class SingleRegistry : IToolRegistry
    {
        private readonly ToolDescriptor _tool;
        public SingleRegistry()
        {
            using var schema = JsonDocument.Parse("""{"type":"object","properties":{},"required":[],"additionalProperties":false}""");
            _tool = new ToolDescriptor("safe_tool", "test", "Read", schema.RootElement, typeof(SingleRegistry),
                typeof(SingleRegistry).GetMethod(nameof(FakeMethod))!, ToolOperationKind.Read, "Test.Read", false, 30);
        }
        public void FakeMethod() { }
        public IReadOnlyList<PluginDescriptor> GetPlugins() => [];
        public IReadOnlyList<ToolDescriptor> GetTools() => [_tool];
        public ToolDescriptor GetRequiredTool(string name) => _tool;
    }
    private sealed class SuccessfulPipeline : IToolExecutionPipeline
    {
        public bool Called => CallCount > 0;
        public int CallCount { get; private set; }
        public Task<ToolResult> ExecuteAsync(ToolInvocation invocation, PluginExecutionContext context, CancellationToken cancellationToken = default)
        { CallCount++; return Task.FromResult(new ToolResult(ToolResultStatus.Success)); }
        public Task<ToolResult> ExecuteRawAsync(Guid id, string name, ReadOnlyMemory<byte> args, string conversationId, PluginExecutionContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
    private sealed class ToolThenFailRuntime : IAssistantRuntime
    {
        public async Task<AssistantRuntimeResult> RunAsync(AssistantRuntimeRequest request, CancellationToken cancellationToken = default)
        {
            using var args = JsonDocument.Parse("{}");
            await request.Tools[0].InvokeAsync(args.RootElement, "provider-call-1", cancellationToken);
            throw new InvalidOperationException("runtime failed after tool returned");
        }
        public async IAsyncEnumerable<AssistantRuntimeEvent> RunStreamingAsync(AssistantRuntimeRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        { await Task.Yield(); yield break; }
    }
    private sealed class DuplicateCallRuntime : IAssistantRuntime
    {
        public async Task<AssistantRuntimeResult> RunAsync(AssistantRuntimeRequest request, CancellationToken cancellationToken = default)
        {
            using var args = JsonDocument.Parse("{}");
            await request.Tools[0].InvokeAsync(args.RootElement, "same-call", cancellationToken);
            await request.Tools[0].InvokeAsync(args.RootElement, "same-call", cancellationToken);
            throw new NotSupportedException();
        }
        public async IAsyncEnumerable<AssistantRuntimeEvent> RunStreamingAsync(AssistantRuntimeRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        { await Task.Yield(); yield break; }
    }
    private sealed class UnusedPipeline : IToolExecutionPipeline
    {
        public Task<ToolResult> ExecuteAsync(ToolInvocation invocation, PluginExecutionContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ToolResult> ExecuteRawAsync(Guid id, string name, ReadOnlyMemory<byte> args, string conversationId, PluginExecutionContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
