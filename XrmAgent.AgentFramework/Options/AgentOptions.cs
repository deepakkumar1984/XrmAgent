namespace XrmAgent.AgentFramework.Options;

/// <summary>Defines host-enforced limits for an assistant turn and each tool operation.</summary>
public sealed class AgentOptions
{
    /// <summary>Gets or sets the maximum number of tool calls permitted in one assistant turn.</summary>
    public int MaxToolCallsPerTurn { get; init; } = 12;

    /// <summary>Gets or sets the total wall-clock budget for one assistant turn.</summary>
    public int MaxTurnDurationSeconds { get; init; } = 120;

    /// <summary>Gets or sets the maximum serialized byte count permitted in a tool result.</summary>
    public int MaxToolResultBytes { get; init; } = 32_768;

    /// <summary>Gets or sets the maximum serialized byte count permitted in tool arguments.</summary>
    public int MaxToolArgumentBytes { get; init; } = 32_768;

    /// <summary>Gets or sets the maximum serialized framework-session byte count per conversation.</summary>
    public int MaxSerializedSessionBytes { get; init; } = 1_048_576;

    /// <summary>Validates all positive host limits during startup.</summary>
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxToolCallsPerTurn);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxTurnDurationSeconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxToolResultBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxToolArgumentBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxSerializedSessionBytes);
    }
}
