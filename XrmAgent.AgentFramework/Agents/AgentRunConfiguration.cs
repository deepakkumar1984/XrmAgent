using XrmAgent.AgentFramework.Tools;
using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Agents;

/// <summary>Contains caller-bound instructions and schema-preserving functions for one agent turn.</summary>
public sealed class AgentRunConfiguration
{
    /// <summary>Creates a caller-bound agent run configuration.</summary>
    public AgentRunConfiguration(
        string instructions,
        IReadOnlyList<AgentToolFunction> tools,
        ToolSelection selection,
        TimeSpan maximumTurnDuration)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instructions);
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumTurnDuration.Ticks);

        Instructions = instructions;
        Tools = Array.AsReadOnly(tools.ToArray());
        Selection = selection;
        MaximumTurnDuration = maximumTurnDuration;
    }

    /// <summary>Gets the minimal trusted environment-aware instructions for this run.</summary>
    public string Instructions { get; }

    /// <summary>Gets the bounded set of model-visible functions for this run.</summary>
    public IReadOnlyList<AgentToolFunction> Tools { get; }

    /// <summary>Gets routing diagnostics for the selected function set.</summary>
    public ToolSelection Selection { get; }

    /// <summary>Gets the maximum wall-clock duration that the runtime must enforce.</summary>
    public TimeSpan MaximumTurnDuration { get; }
}
