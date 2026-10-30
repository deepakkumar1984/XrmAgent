using XrmAgent.AgentFramework.Options;

namespace XrmAgent.AgentFramework.Tools;

/// <summary>Indicates that a per-turn tool-call or elapsed-time budget was exhausted.</summary>
internal sealed class ToolExecutionBudgetExceededException : Exception
{
    /// <summary>Creates a budget-exhaustion exception with a safe diagnostic message.</summary>
    internal ToolExecutionBudgetExceededException(string message)
        : base(message)
    {
    }
}

/// <summary>Tracks the per-turn call and elapsed-time budget shared by all selected tool functions.</summary>
public sealed class ToolExecutionBudget
{
    private readonly AgentOptions _options;
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private int _callCount;

    /// <summary>Creates a budget from validated host options.</summary>
    public ToolExecutionBudget(AgentOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>Reserves one tool call or throws if the call/time budget is exhausted.</summary>
    public void ReserveCall()
    {
        if (DateTimeOffset.UtcNow - _startedAt > TimeSpan.FromSeconds(_options.MaxTurnDurationSeconds))
        {
            throw new ToolExecutionBudgetExceededException(
                "The assistant turn's tool execution time budget is exhausted.");
        }

        var callCount = Interlocked.Increment(ref _callCount);
        if (callCount > _options.MaxToolCallsPerTurn)
        {
            throw new ToolExecutionBudgetExceededException(
                "The assistant turn's tool call budget is exhausted.");
        }
    }
}
