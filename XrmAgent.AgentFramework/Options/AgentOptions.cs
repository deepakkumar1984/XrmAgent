namespace XrmAgent.AgentFramework.Options;

/// <summary>Defines host-enforced limits for an assistant turn and each tool operation.</summary>
public sealed class AgentOptions
{
    /// <summary>Smallest limit that can contain a valid sanitized result envelope.</summary>
    public const int MinimumToolResultBytes = 256;
    /// <summary>Gets or sets the maximum number of tool calls permitted in one assistant turn.</summary>
    public int MaxToolCallsPerTurn { get; init; } = 20;

    /// <summary>Gets or sets the total wall-clock budget for one assistant turn.</summary>
    public int MaxTurnDurationSeconds { get; init; } = 300;

    /// <summary>Gets or sets the maximum serialized byte count permitted in a tool result.</summary>
    public int MaxToolResultBytes { get; init; } = 64_000;

    /// <summary>Gets or sets the maximum serialized byte count permitted in tool arguments.</summary>
    public int MaxToolArgumentBytes { get; init; } = 64_000;

    /// <summary>Gets or sets the maximum serialized framework-session byte count per conversation.</summary>
    public int MaxSerializedSessionBytes { get; init; } = 1_048_576;

    /// <summary>Validates all positive host limits during startup.</summary>
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxToolCallsPerTurn);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxTurnDurationSeconds);
        if (MaxTurnDurationSeconds > 4_294_967)
            throw new ArgumentOutOfRangeException(nameof(MaxTurnDurationSeconds), "Turn duration exceeds the supported cancellation timer range.");
        if (MaxToolResultBytes < MinimumToolResultBytes)
            throw new ArgumentOutOfRangeException(nameof(MaxToolResultBytes), $"The result limit must be at least {MinimumToolResultBytes} bytes.");
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxToolArgumentBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxSerializedSessionBytes);
    }
}
