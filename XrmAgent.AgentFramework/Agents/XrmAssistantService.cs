using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using XrmAgent.AgentFramework.Conversations;
using XrmAgent.AgentFramework.Options;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Exceptions;
using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Agents;

/// <summary>Coordinates a leased, deadline-bound conversation turn.</summary>
public sealed class XrmAssistantService
    : IAssistantService
{
    private readonly ConversationService _conversationService;
    private readonly IToolRouter _toolRouter;
    private readonly AgentFactory _agentFactory;
    private readonly IAssistantRuntime _runtime;
    private readonly AgentOptions _options;

    public XrmAssistantService(ConversationService conversationService, IToolRouter toolRouter,
        AgentFactory agentFactory, IAssistantRuntime runtime, AgentOptions? options = null)
    {
        _conversationService = conversationService ?? throw new ArgumentNullException(nameof(conversationService));
        _toolRouter = toolRouter ?? throw new ArgumentNullException(nameof(toolRouter));
        _agentFactory = agentFactory ?? throw new ArgumentNullException(nameof(agentFactory));
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _options = options ?? new AgentOptions();
        _options.Validate();
    }

    public async Task<AssistantTurnResponse> RunAsync(AssistantTurnRequest request, PluginExecutionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(_options.MaxTurnDurationSeconds));
        using var turn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            var stopwatch = Stopwatch.StartNew();
            await using var state = await _conversationService.LoadOrCreateAsync(request, context, turn.Token);
            await using var monitor = new LeaseMonitor(state.Lease, turn);
            var evidence = new TurnEvidence();
            var started = false;
            var saved = false;
            try
            {
                var runtimeRequest = await PrepareAsync(request, context, state, evidence, stopwatch, turn.Token);
                await _conversationService.BeginTurnAsync(state, request.Message, turn.Token);
                started = true;
                var result = await _runtime.RunAsync(runtimeRequest, turn.Token);
                turn.Token.ThrowIfCancellationRequested();
                EnsureEvidence(result, evidence);
                var record = await _conversationService.AppendTurnAsync(state, request.Message, result,
                    ConversationTurnStatus.Completed, result.ToolExecutions, turn.Token);
                saved = true;
                return Response(result, record.ConversationId);
            }
            finally
            {
                if (started && !saved)
                    await SaveInterruptionAsync(state, request.Message, evidence, cancellationToken, timeout.Token);
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new AssistantTurnTimeoutException();
        }
    }

    public async IAsyncEnumerable<AssistantStreamEvent> RunStreamingAsync(AssistantTurnRequest request,
        PluginExecutionContext context, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(_options.MaxTurnDurationSeconds));
        using var turn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        var stopwatch = Stopwatch.StartNew();
        await using var state = await TranslateTimeoutAsync(_conversationService.LoadOrCreateAsync(request, context, turn.Token), cancellationToken, timeout.Token);
        await using var monitor = new LeaseMonitor(state.Lease, turn);
        var evidence = new TurnEvidence();
        var seenEvents = new HashSet<Guid>();
        var started = false;
        var saved = false;
        var awaitingConsumer = false;
        try
        {
            var runtimeRequest = await TranslateTimeoutAsync(PrepareAsync(request, context, state, evidence, stopwatch, turn.Token), cancellationToken, timeout.Token);
            await TranslateTimeoutAsync(BeginStreamingTurnAsync(state, request.Message, turn.Token), cancellationToken, timeout.Token);
            started = true;
            AssistantRuntimeResult? completed = null;
            await using (var enumerator = _runtime.RunStreamingAsync(runtimeRequest, turn.Token).GetAsyncEnumerator(turn.Token))
            {
                while (await TranslateTimeoutAsync(enumerator.MoveNextAsync().AsTask(), cancellationToken, timeout.Token))
                {
                    ThrowIfTurnCancelled(turn.Token, cancellationToken, timeout.Token);
                    var update = enumerator.Current;
                    if (completed is not null) throw new InvalidOperationException("The runtime emitted an event after completion.");
                    switch (update.Kind)
                    {
                        case AssistantRuntimeEventKind.Message when update.Message is not null:
                            awaitingConsumer = true;
                            yield return new AssistantStreamEvent(AssistantStreamEventKind.Message, message: update.Message);
                            awaitingConsumer = false;
                            break;
                        case AssistantRuntimeEventKind.Content when update.ContentPart is not null && update.ContentMessageId is not null:
                            awaitingConsumer = true;
                            yield return new AssistantStreamEvent(AssistantStreamEventKind.Content,
                                contentMessageId: update.ContentMessageId, contentPart: update.ContentPart);
                            awaitingConsumer = false;
                            break;
                        case AssistantRuntimeEventKind.ToolExecution when update.ToolExecution is not null:
                            if (!seenEvents.Add(update.ToolExecution.InvocationId)) throw new InvalidOperationException("Duplicate tool event.");
                            if (evidence.Add(update.ToolExecution)) await RecordToolAsync(state, update.ToolExecution);
                            awaitingConsumer = true;
                            yield return new AssistantStreamEvent(AssistantStreamEventKind.ToolResult, toolExecution: update.ToolExecution);
                            awaitingConsumer = false;
                            break;
                        case AssistantRuntimeEventKind.ApprovalRequired when update.Approval is not null:
                            if (evidence.AddApproval(update.Approval.ApprovalId)) await RecordApprovalAsync(state, update.Approval.ApprovalId);
                            awaitingConsumer = true;
                            yield return new AssistantStreamEvent(AssistantStreamEventKind.ApprovalRequired, approval: update.Approval);
                            awaitingConsumer = false;
                            break;
                        case AssistantRuntimeEventKind.Completed when update.CompletedResult is not null:
                            completed = update.CompletedResult;
                            break;
                        default:
                            throw new InvalidOperationException("The runtime emitted an invalid event.");
                    }
                }
            }
            if (completed is null) throw new InvalidOperationException("The runtime ended without a completed result.");
            ThrowIfTurnCancelled(turn.Token, cancellationToken, timeout.Token);
            EnsureEvidence(completed, evidence);
            var record = await TranslateTimeoutAsync(_conversationService.AppendTurnAsync(state, request.Message, completed,
                ConversationTurnStatus.Completed, completed.ToolExecutions, turn.Token), cancellationToken, timeout.Token);
            saved = true;
            yield return new AssistantStreamEvent(AssistantStreamEventKind.Completed, response: Response(completed, record.ConversationId));
        }
        finally
        {
            if (started && !saved)
                await SaveInterruptionAsync(state, request.Message, evidence, cancellationToken, timeout.Token, awaitingConsumer);
        }
    }

    private async Task<AssistantRuntimeRequest> PrepareAsync(AssistantTurnRequest request, PluginExecutionContext context,
        ConversationTurnState state, TurnEvidence evidence, Stopwatch stopwatch, CancellationToken token)
    {
        var previous = state.ContextWindow.Messages.Where(m => m.Role == ConversationMessageRole.Tool && !string.IsNullOrWhiteSpace(m.ToolName))
            .Select(m => m.ToolName!).Distinct(StringComparer.Ordinal).ToArray();
        var selection = await _toolRouter.SelectAsync(request.Message, context, previous, request.PluginHints, token);
        var config = await _agentFactory.CreateAsync(selection, context, state.Record.ConversationId, token);
        var tools = config.Tools.Select(t => (IAssistantTool)new TurnTool(t, state, token, evidence, this)).ToArray();
        var window = await _conversationService.RebuildContextAsync(state, request.Message, config.Instructions, tools, token);
        var remaining = TimeSpan.FromSeconds(_options.MaxTurnDurationSeconds) - stopwatch.Elapsed;
        token.ThrowIfCancellationRequested();
        if (remaining <= TimeSpan.Zero) throw new AssistantTurnTimeoutException();
        return new AssistantRuntimeRequest(config.Instructions, tools, state.Record.ConversationId, state.SessionState,
            window.RollingSummary, window.Messages, request.Message, context, remaining,
            _conversationService.MaxPromptTokens, _conversationService.ReservedOutputTokens);
    }

    private async Task SaveInterruptionAsync(ConversationTurnState state, string message, TurnEvidence evidence,
        CancellationToken caller, CancellationToken timeout, bool consumerStopped = false)
    {
        var status = caller.IsCancellationRequested ? ConversationTurnStatus.Interrupted :
            timeout.IsCancellationRequested ? ConversationTurnStatus.TimedOut :
            consumerStopped ? ConversationTurnStatus.Interrupted : ConversationTurnStatus.Failed;
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try { await _conversationService.AppendTurnAsync(state, message, null, status, evidence.Snapshot(), cleanup.Token, evidence.Approvals()); }
        catch (Exception ex) { throw new InvalidOperationException("The interrupted turn could not be recorded.", ex); }
    }

    private async Task<bool> BeginStreamingTurnAsync(ConversationTurnState state, string message, CancellationToken token)
    {
        await _conversationService.BeginTurnAsync(state, message, token);
        return true;
    }

    private async Task RecordToolAsync(ConversationTurnState state, ToolExecutionRecord execution)
    {
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await _conversationService.RecordToolEvidenceAsync(state, execution, cleanup.Token);
    }

    private async Task RecordApprovalAsync(ConversationTurnState state, Guid approvalId)
    {
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await _conversationService.RecordApprovalEvidenceAsync(state, approvalId, cleanup.Token);
    }

    private static AssistantTurnResponse Response(AssistantRuntimeResult result, string conversationId) =>
        new(result.Answer, conversationId, result.ToolExecutions, result.PendingApprovals, result.OutputMessages);

    private static async Task<T> TranslateTimeoutAsync<T>(Task<T> operation, CancellationToken caller, CancellationToken timeout)
    {
        try { return await operation; }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !caller.IsCancellationRequested)
        { throw new AssistantTurnTimeoutException(); }
    }

    private static void ThrowIfTurnCancelled(CancellationToken turn, CancellationToken caller, CancellationToken timeout)
    {
        if (timeout.IsCancellationRequested && !caller.IsCancellationRequested) throw new AssistantTurnTimeoutException();
        turn.ThrowIfCancellationRequested();
    }

    private static void EnsureEvidence(AssistantRuntimeResult result, TurnEvidence evidence)
    {
        var completed = result.ToolExecutions.ToDictionary(item => item.InvocationId);
        foreach (var observed in evidence.Snapshot())
            if (!completed.TryGetValue(observed.InvocationId, out var final) || final.ToolName != observed.ToolName ||
                final.Result.Status != observed.Result.Status || final.ProviderCallId != observed.ProviderCallId)
                throw new InvalidOperationException("The runtime completion omitted or changed a known tool outcome.");
        var approvals = result.PendingApprovals.Select(item => item.ApprovalId).ToHashSet();
        if (evidence.Approvals().Any(id => !approvals.Contains(id)))
            throw new InvalidOperationException("The runtime completion omitted a known pending approval.");
    }

    private sealed class TurnTool(IAssistantTool inner, ConversationTurnState state, CancellationToken turn,
        TurnEvidence evidence, XrmAssistantService owner) : IAssistantTool
    {
        public ToolDescriptor Descriptor => inner.Descriptor;
        public async Task<ToolExecutionRecord> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken = default)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(turn, cancellationToken);
            linked.Token.ThrowIfCancellationRequested();
            if (!await state.Lease.IsHeldAsync(linked.Token)) throw new ConversationConflictException();
            var result = await inner.InvokeAsync(arguments, linked.Token);
            if (evidence.Add(result)) await owner.RecordToolAsync(state, result);
            linked.Token.ThrowIfCancellationRequested();
            return result;
        }
        public async Task<ToolExecutionRecord> InvokeAsync(JsonElement arguments, string providerCallId, CancellationToken cancellationToken = default)
        {
            ToolExecutionRecord.ValidateProviderCallId(providerCallId);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(turn, cancellationToken);
            linked.Token.ThrowIfCancellationRequested();
            if (!await state.Lease.IsHeldAsync(linked.Token)) throw new ConversationConflictException();
            evidence.ReserveProviderCall(providerCallId);
            var result = await inner.InvokeAsync(arguments, providerCallId, linked.Token);
            if (evidence.Add(result)) await owner.RecordToolAsync(state, result);
            linked.Token.ThrowIfCancellationRequested();
            return result;
        }
        public async Task<ToolExecutionRecord> InvokeRawAsync(ReadOnlyMemory<byte> arguments, CancellationToken cancellationToken = default)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(turn, cancellationToken);
            linked.Token.ThrowIfCancellationRequested();
            if (!await state.Lease.IsHeldAsync(linked.Token)) throw new ConversationConflictException();
            var result = await inner.InvokeRawAsync(arguments, linked.Token);
            if (evidence.Add(result)) await owner.RecordToolAsync(state, result);
            linked.Token.ThrowIfCancellationRequested();
            return result;
        }
        public async Task<ToolExecutionRecord> InvokeRawAsync(ReadOnlyMemory<byte> arguments, string providerCallId, CancellationToken cancellationToken = default)
        {
            ToolExecutionRecord.ValidateProviderCallId(providerCallId);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(turn, cancellationToken);
            linked.Token.ThrowIfCancellationRequested();
            if (!await state.Lease.IsHeldAsync(linked.Token)) throw new ConversationConflictException();
            evidence.ReserveProviderCall(providerCallId);
            var result = await inner.InvokeRawAsync(arguments, providerCallId, linked.Token);
            if (evidence.Add(result)) await owner.RecordToolAsync(state, result);
            linked.Token.ThrowIfCancellationRequested();
            return result;
        }
    }

    private sealed class TurnEvidence
    {
        private long _sequence;
        private readonly ConcurrentDictionary<Guid, (long Sequence, ToolExecutionRecord Record)> _items = new();
        private readonly ConcurrentDictionary<Guid, byte> _approvals = new();
        private readonly ConcurrentDictionary<string, Guid> _providerCalls = new(StringComparer.Ordinal);
        public void ReserveProviderCall(string providerCallId)
        {
            if (!_providerCalls.TryAdd(providerCallId, Guid.Empty))
                throw new InvalidOperationException("A provider tool call ID cannot be reused.");
        }
        public bool Add(ToolExecutionRecord record)
        {
            while (true)
            {
                if (_providerCalls.TryGetValue(record.ProviderCallId, out var claimed))
                {
                    if (claimed == Guid.Empty)
                    {
                        if (_providerCalls.TryUpdate(record.ProviderCallId, record.InvocationId, Guid.Empty)) break;
                        continue;
                    }
                    if (claimed != record.InvocationId) throw new InvalidOperationException("A provider tool call ID cannot be reused.");
                    break;
                }
                if (_providerCalls.TryAdd(record.ProviderCallId, record.InvocationId)) break;
            }
            var added = _items.TryAdd(record.InvocationId, (Interlocked.Increment(ref _sequence), record));
            if (!added && _items.TryGetValue(record.InvocationId, out var existing) &&
                (existing.Record.ToolName != record.ToolName || existing.Record.Result.Status != record.Result.Status ||
                 existing.Record.Result.ApprovalId != record.Result.ApprovalId || existing.Record.ProviderCallId != record.ProviderCallId))
                throw new InvalidOperationException("Conflicting tool evidence for an invocation.");
            if (record.Result.Status == ToolResultStatus.ApprovalRequired && record.Result.ApprovalId is Guid id) AddApproval(id);
            return added;
        }
        public bool AddApproval(Guid id)
        {
            if (id == Guid.Empty) throw new InvalidOperationException("Approval ID is required.");
            return _approvals.TryAdd(id, 0);
        }
        public Guid[] Approvals() => _approvals.Keys.Order().ToArray();
        public ToolExecutionRecord[] Snapshot() => _items.Values.OrderBy(item => item.Sequence).Select(item => item.Record).ToArray();
    }

    private sealed class LeaseMonitor : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _task;
        public LeaseMonitor(IConversationTurnLease lease, CancellationTokenSource turn)
        {
            if (lease.RenewalInterval <= TimeSpan.Zero || lease.RenewalInterval.TotalMilliseconds > 4_294_967_294d)
                throw new InvalidOperationException("Invalid lease renewal interval.");
            _task = WatchAsync(lease, turn);
        }
        private async Task WatchAsync(IConversationTurnLease lease, CancellationTokenSource turn)
        {
            try
            {
                while (true)
                {
                    await Task.Delay(lease.RenewalInterval, _stop.Token);
                    if (!await lease.RenewAsync(_stop.Token)) { turn.Cancel(); return; }
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (Exception) { turn.Cancel(); }
        }
        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            await _task;
            _stop.Dispose();
        }
    }
}
