using System.Text;
using XrmAgent.AgentFramework.Conversations;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Agents;

/// <summary>Coordinates one owner-bound assistant turn without embedding provider SDK code.</summary>
public sealed class XrmAssistantService
{
    private readonly ConversationService _conversationService;
    private readonly IToolRouter _toolRouter;
    private readonly AgentFactory _agentFactory;
    private readonly IAssistantRuntime _runtime;

    /// <summary>Creates the assistant orchestrator from routing, persistence, and runtime collaborators.</summary>
    public XrmAssistantService(
        ConversationService conversationService,
        IToolRouter toolRouter,
        AgentFactory agentFactory,
        IAssistantRuntime runtime)
    {
        _conversationService = conversationService ?? throw new ArgumentNullException(nameof(conversationService));
        _toolRouter = toolRouter ?? throw new ArgumentNullException(nameof(toolRouter));
        _agentFactory = agentFactory ?? throw new ArgumentNullException(nameof(agentFactory));
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
    }

    /// <summary>Runs a complete chat turn, then atomically persists the new user and assistant messages.</summary>
    public async Task<AssistantTurnResponse> RunAsync(
        AssistantTurnRequest request,
        PluginExecutionContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        await using var turnState = await _conversationService.LoadOrCreateAsync(request, context, cancellationToken);
        var selection = await _toolRouter.SelectAsync(
            request.Message,
            context,
            GetPreviousToolNames(turnState.ContextWindow.Messages),
            request.PluginHints,
            cancellationToken);
        var configuration = await _agentFactory.CreateAsync(
            selection,
            context,
            turnState.Record.ConversationId,
            cancellationToken);
        var runtimeResult = await _runtime.RunAsync(
            CreateRuntimeRequest(configuration, turnState, request, context),
            cancellationToken);
        var savedRecord = await _conversationService.AppendTurnAsync(
            turnState,
            request.Message,
            runtimeResult.Answer,
            runtimeResult.SessionState,
            runtimeResult.ToolExecutions,
            cancellationToken);

        return new AssistantTurnResponse(
            runtimeResult.Answer,
            savedRecord.ConversationId,
            runtimeResult.ToolExecutions.Select(execution => execution.Result).ToArray(),
            runtimeResult.PendingApprovals);
    }

    /// <summary>
    /// Streams safe events and persists a turn only after the runtime supplies its final completed
    /// result. A disconnected/incomplete stream leaves the current conversation unchanged.
    /// </summary>
    public async IAsyncEnumerable<AssistantStreamEvent> RunStreamingAsync(
        AssistantTurnRequest request,
        PluginExecutionContext context,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        await using var turnState = await _conversationService.LoadOrCreateAsync(request, context, cancellationToken);
        var selection = await _toolRouter.SelectAsync(
            request.Message,
            context,
            GetPreviousToolNames(turnState.ContextWindow.Messages),
            request.PluginHints,
            cancellationToken);
        var configuration = await _agentFactory.CreateAsync(
            selection,
            context,
            turnState.Record.ConversationId,
            cancellationToken);
        var answer = new StringBuilder();

        await foreach (var runtimeEvent in _runtime.RunStreamingAsync(
            CreateRuntimeRequest(configuration, turnState, request, context),
            cancellationToken)
            .WithCancellation(cancellationToken))
        {
            switch (runtimeEvent.Kind)
            {
                case AssistantRuntimeEventKind.Message:
                    if (runtimeEvent.Message is not null)
                    {
                        answer.Append(runtimeEvent.Message);
                        yield return new AssistantStreamEvent(
                            AssistantStreamEventKind.Message,
                            message: runtimeEvent.Message);
                    }

                    break;
                case AssistantRuntimeEventKind.ToolExecution when runtimeEvent.ToolExecution is not null:
                    yield return new AssistantStreamEvent(
                        AssistantStreamEventKind.ToolResult,
                        toolResult: runtimeEvent.ToolExecution.Result);
                    break;
                case AssistantRuntimeEventKind.ApprovalRequired when runtimeEvent.Approval is not null:
                    yield return new AssistantStreamEvent(
                        AssistantStreamEventKind.ApprovalRequired,
                        approval: runtimeEvent.Approval);
                    break;
                case AssistantRuntimeEventKind.Completed when runtimeEvent.CompletedResult is not null:
                    var completed = runtimeEvent.CompletedResult;
                    var finalAnswer = answer.Length == 0 ? completed.Answer : answer.ToString();
                    var savedRecord = await _conversationService.AppendTurnAsync(
                        turnState,
                        request.Message,
                        finalAnswer,
                        completed.SessionState,
                        completed.ToolExecutions,
                        cancellationToken);
                    yield return new AssistantStreamEvent(
                        AssistantStreamEventKind.Completed,
                        message: savedRecord.ConversationId);
                    yield break;
                default:
                    throw new InvalidOperationException("The assistant runtime emitted an invalid event.");
            }
        }

        throw new InvalidOperationException(
            "The assistant runtime ended a stream without a completed result; no conversation state was persisted.");
    }

    private static IReadOnlyList<string> GetPreviousToolNames(IReadOnlyList<ConversationMessage> messages) =>
        messages
            .Where(message => message.Role == ConversationMessageRole.Tool && !string.IsNullOrWhiteSpace(message.ToolName))
            .Select(message => message.ToolName!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    private static AssistantRuntimeRequest CreateRuntimeRequest(
        AgentRunConfiguration configuration,
        ConversationTurnState turnState,
        AssistantTurnRequest request,
        PluginExecutionContext context) =>
        new(
            configuration.Instructions,
            configuration.Tools.Cast<IAssistantTool>().ToArray(),
            turnState.Record.ConversationId,
            turnState.SessionState,
            turnState.ContextWindow.RollingSummary,
            turnState.ContextWindow.Messages,
            request.Message,
            context,
            configuration.MaximumTurnDuration);
}
