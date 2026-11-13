using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using XrmAgent.AgentFramework.Options;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Exceptions;
using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Tools;

/// <summary>Executes every tool call through validation, authorization, approval, idempotency, and audit controls.</summary>
public sealed class ToolExecutionPipeline : IToolExecutionPipeline
{
    private readonly IToolRegistry _registry;
    private readonly IToolAuthorizationService _authorizationService;
    private readonly IApprovalService _approvalService;
    private readonly IIdempotencyStore _idempotencyStore;
    private readonly IToolInvoker _toolInvoker;
    private readonly IAuditWriter _auditWriter;
    private readonly ToolArgumentValidator _argumentValidator;
    private readonly ToolResultSanitizer _resultSanitizer;
    private readonly ToolExecutionBudget _budget;
    private readonly AgentOptions _options;

    /// <summary>Creates the guarded execution pipeline from Core contracts and AgentFramework policies.</summary>
    public ToolExecutionPipeline(
        IToolRegistry registry,
        IToolAuthorizationService authorizationService,
        IApprovalService approvalService,
        IIdempotencyStore idempotencyStore,
        IToolInvoker toolInvoker,
        IAuditWriter auditWriter,
        ToolArgumentValidator argumentValidator,
        ToolResultSanitizer resultSanitizer,
        ToolExecutionBudget budget,
        AgentOptions options)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _authorizationService = authorizationService ?? throw new ArgumentNullException(nameof(authorizationService));
        _approvalService = approvalService ?? throw new ArgumentNullException(nameof(approvalService));
        _idempotencyStore = idempotencyStore ?? throw new ArgumentNullException(nameof(idempotencyStore));
        _toolInvoker = toolInvoker ?? throw new ArgumentNullException(nameof(toolInvoker));
        _auditWriter = auditWriter ?? throw new ArgumentNullException(nameof(auditWriter));
        _argumentValidator = argumentValidator ?? throw new ArgumentNullException(nameof(argumentValidator));
        _resultSanitizer = resultSanitizer ?? throw new ArgumentNullException(nameof(resultSanitizer));
        _budget = budget ?? throw new ArgumentNullException(nameof(budget));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>Runs a tool invocation and returns only a sanitized, structured result.</summary>
    public async Task<ToolResult> ExecuteAsync(
        ToolInvocation invocation,
        PluginExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            // Every attempted call consumes budget, even an unknown, blocked, or invalid call.
            _budget.ReserveCall();
        }
        catch (ToolExecutionBudgetExceededException)
        {
            return await RecordOutcomeAsync(
                invocation,
                new ToolResult(ToolResultStatus.Failed, errorCode: "execution_budget_exhausted"),
                context,
                cancellationToken);
        }

        return await ExecuteReservedAsync(invocation, context, cancellationToken);
    }

    private async Task<ToolResult> ExecuteReservedAsync(ToolInvocation invocation, PluginExecutionContext context, CancellationToken cancellationToken)
    {
        ToolDescriptor tool;
        try
        {
            tool = _registry.GetRequiredTool(invocation.ToolName);
        }
        catch (ToolValidationException)
        {
            return await RecordOutcomeAsync(invocation,
                new ToolResult(ToolResultStatus.ValidationFailed, errorCode: "invalid_tool_arguments"), context, cancellationToken);
        }

        if (!ToolOperationPolicy.IsAllowed(tool.OperationKind))
        {
            return await RecordOutcomeAsync(
                invocation,
                new ToolResult(ToolResultStatus.Forbidden, errorCode: "writes_disabled"),
                context,
                cancellationToken);
        }

        ToolInvocation canonicalInvocation;
        try
        {
            canonicalInvocation = CanonicalizeInvocation(invocation, tool, context);
            await _authorizationService.AuthorizeAsync(tool, context, cancellationToken);
        }
        catch (ToolValidationException)
        {
            return await RecordOutcomeAsync(
                invocation,
                new ToolResult(ToolResultStatus.ValidationFailed, errorCode: "invalid_tool_arguments"),
                context,
                cancellationToken);
        }
        catch (UnauthorizedAccessException)
        {
            return await RecordOutcomeAsync(
                invocation,
                new ToolResult(ToolResultStatus.Forbidden, errorCode: "forbidden"),
                context,
                cancellationToken);
        }

        if (tool.RequiresApproval)
        {
            var approval = await _approvalService.RequireApprovalAsync(canonicalInvocation, context, cancellationToken);
            if (approval.Decision != ApprovalDecision.Approved || approval.IsConsumed)
            {
                var approvalResult = approval.Decision switch
                {
                    ApprovalDecision.Rejected => new ToolResult(ToolResultStatus.Forbidden, errorCode: "approval_rejected"),
                    ApprovalDecision.Expired => new ToolResult(ToolResultStatus.Forbidden, errorCode: "approval_expired"),
                    _ => new ToolResult(ToolResultStatus.ApprovalRequired, errorCode: "approval_required", approvalId: approval.ApprovalId)
                };
                return await RecordOutcomeAsync(canonicalInvocation, approvalResult, context, cancellationToken);
            }
        }

        var idempotencyReserved = false;
        if (tool.OperationKind == ToolOperationKind.Write)
        {
            idempotencyReserved = await _idempotencyStore.TryBeginAsync(canonicalInvocation, context, cancellationToken);
            if (!idempotencyReserved)
            {
                return await RecordOutcomeAsync(
                    canonicalInvocation,
                    new ToolResult(ToolResultStatus.Failed, errorCode: "idempotency_conflict"),
                    context,
                    cancellationToken);
            }
        }

        ToolResult result;
        using var timeoutCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCancellation.CancelAfter(TimeSpan.FromSeconds(Math.Min(tool.TimeoutSeconds, _options.MaxTurnDurationSeconds)));
        try
        {
            result = _resultSanitizer.Sanitize(
                await _toolInvoker.InvokeAsync(tool, canonicalInvocation, timeoutCancellation.Token));
        }
        catch (OperationCanceledException)
        {
            result = new ToolResult(
                tool.OperationKind == ToolOperationKind.Write
                    ? ToolResultStatus.OutcomeUnknown
                    : ToolResultStatus.TimedOut,
                errorCode: "tool_timeout");
        }
        catch (ToolValidationException)
        {
            result = new ToolResult(ToolResultStatus.ValidationFailed, errorCode: "invalid_tool_arguments");
        }
        catch (ToolExecutionException executionException)
        {
            result = new ToolResult(ToolResultStatus.Failed, errorCode: executionException.ErrorCode);
        }
        catch (Exception)
        {
            // The remote operation may already have reached a write endpoint when an unexpected
            // plugin or reflection failure occurs, so callers must reconcile rather than retry it.
            result = new ToolResult(
                tool.OperationKind == ToolOperationKind.Write
                    ? ToolResultStatus.OutcomeUnknown
                    : ToolResultStatus.Failed,
                errorCode: tool.OperationKind == ToolOperationKind.Write
                    ? "tool_outcome_unknown"
                    : "tool_execution_failed");
        }

        // Auditing and idempotency cleanup have their own bounded window after cancellation.
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        if (idempotencyReserved)
        {
            await _idempotencyStore.CompleteAsync(
                canonicalInvocation,
                result,
                context,
                cleanup.Token);
        }

        return await RecordOutcomeAsync(canonicalInvocation, result, context, cleanup.Token);
    }

    /// <summary>Rejects malformed or oversized raw JSON while still reserving one attempted-call budget.</summary>
    public async Task<ToolResult> ExecuteRawAsync(Guid invocationId, string toolName, ReadOnlyMemory<byte> arguments,
        string conversationId, PluginExecutionContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        // Raw rejected input is never recorded. The empty object is only an audit placeholder.
        using var empty = JsonDocument.Parse("{}");
        var rejected = new ToolInvocation(invocationId, toolName, empty.RootElement, conversationId);
        try { _budget.ReserveCall(); }
        catch (ToolExecutionBudgetExceededException)
        {
            return await RecordOutcomeAsync(rejected, new ToolResult(ToolResultStatus.Failed, errorCode: "execution_budget_exhausted"), context, cancellationToken);
        }

        JsonElement parsed;
        try
        {
            if (arguments.Length > _options.MaxToolArgumentBytes) throw new JsonException("Arguments exceed the configured limit.");
            using var document = JsonDocument.Parse(arguments, new JsonDocumentOptions { MaxDepth = 32 });
            parsed = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return await RecordOutcomeAsync(rejected, new ToolResult(ToolResultStatus.ValidationFailed, errorCode: "invalid_tool_arguments"), context, cancellationToken);
        }

        return await ExecuteReservedAsync(new ToolInvocation(invocationId, toolName, parsed, conversationId), context, cancellationToken);
    }

    private ToolInvocation CanonicalizeInvocation(
        ToolInvocation invocation,
        ToolDescriptor tool,
        PluginExecutionContext context)
    {
        var canonicalArguments = _argumentValidator.ValidateAndCanonicalize(tool, invocation.Arguments);
        var idempotencyKey = tool.OperationKind == ToolOperationKind.Write
            ? invocation.IdempotencyKey ?? CreateServerIdempotencyKey(invocation, context, canonicalArguments)
            : invocation.IdempotencyKey;

        return new ToolInvocation(
            invocation.InvocationId,
            invocation.ToolName,
            canonicalArguments,
            invocation.ConversationId,
            idempotencyKey);
    }

    private async Task<ToolResult> RecordOutcomeAsync(
        ToolInvocation invocation,
        ToolResult result,
        PluginExecutionContext context,
        CancellationToken cancellationToken)
    {
        var sanitizedResult = _resultSanitizer.Sanitize(result);
        await _auditWriter.WriteAsync(invocation, sanitizedResult, context, cancellationToken);
        return sanitizedResult;
    }

    private static string CreateServerIdempotencyKey(
        ToolInvocation invocation,
        PluginExecutionContext context,
        JsonElement canonicalArguments)
    {
        var material = string.Join(
            "\n",
            context.TenantId,
            context.CallerId,
            context.EnvironmentId,
            invocation.ConversationId,
            invocation.ToolName,
            canonicalArguments.GetRawText());
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
    }
}
