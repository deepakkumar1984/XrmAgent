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
    public async Task CancelledStreamReleasesLeaseWithoutClaimingACompletedTurn()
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

        Assert.Empty(store.SavedMessages);
        Assert.True(store.Lease.Disposed);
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

    private static XrmAssistantService CreateService(Store store, bool waitForCancellation)
    {
        var agentOptions = new AgentOptions();
        var contextOptions = new ConversationContextOptions();
        var conversation = new ConversationService(store, new SessionSerializer(agentOptions),
            new ConversationContextWindowBuilder(contextOptions), new Counter(), contextOptions);
        var factory = new AgentFactory(new EmptyRegistry(), new AgentToolAdapter(new UnusedPipeline()), agentOptions);
        return new XrmAssistantService(conversation, new EmptyRouter(), factory, new Runtime(waitForCancellation));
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
        internal IReadOnlyList<ConversationMessage> SavedMessages { get; private set; } = [];
        public Task<ConversationRecord> SaveAsync(ConversationRecord record, long expectedVersion, CancellationToken cancellationToken = default)
        { _record = record; Lease.Id = record.ConversationId; return Task.FromResult(record); }
        public Task<ConversationRecord?> LoadAsync(string id, PluginExecutionContext context, CancellationToken cancellationToken = default) => Task.FromResult(_record);
        public Task<IReadOnlyList<ConversationMessage>?> LoadRecentHistoryAsync(string id, PluginExecutionContext context, int maxTokens, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ConversationMessage>?>([]);
        public Task<IConversationTurnLease?> TryAcquireTurnLeaseAsync(string id, PluginExecutionContext context, CancellationToken cancellationToken = default) => Task.FromResult<IConversationTurnLease?>(Busy ? null : Lease);
        public Task<ConversationRecord> SaveTurnAsync(ConversationRecord record, IReadOnlyList<ConversationMessage> messages, long expectedVersion, int maxTokens, PluginExecutionContext context, CancellationToken cancellationToken = default)
        { SavedMessages = messages; return Task.FromResult(record); }
        public Task<ConversationPage> ListAsync(PluginExecutionContext context, int pageSize, string? token = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ConversationHistoryPage?> LoadHistoryAsync(string id, PluginExecutionContext context, int pageSize, string? token = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> DeleteAsync(string id, PluginExecutionContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class Lease : IConversationTurnLease
    {
        internal string Id { get; set; } = string.Empty;
        internal bool Disposed { get; private set; }
        public string ConversationId => Id;
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }
    private sealed class Counter : ITextTokenCounter { public int CountTokens(string text) => 1; }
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
}
