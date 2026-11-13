namespace XrmAgent.Core.Models;

/// <summary>An immutable snapshot of the exact provider request body the adapter will transmit.</summary>
public sealed class PreparedModelRequest
{
    public const int AbsoluteMaxBytes = 16 * 1024 * 1024;
    private readonly byte[] _payload;
    public PreparedModelRequest(ReadOnlyMemory<byte> payload, int maximumOutputTokens, bool usesOpaqueHistory = false, bool isStreaming = false)
    {
        if (payload.Length == 0 || payload.Length > AbsoluteMaxBytes) throw new ArgumentOutOfRangeException(nameof(payload));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumOutputTokens);
        _payload = payload.ToArray();
        MaximumOutputTokens = maximumOutputTokens;
        UsesOpaqueHistory = usesOpaqueHistory;
        IsStreaming = isStreaming;
    }
    public int ByteLength => _payload.Length;
    public int MaximumOutputTokens { get; }
    public bool UsesOpaqueHistory { get; }
    public bool IsStreaming { get; }
    /// <summary>Gets a copy, preventing later mutation of the checked request.</summary>
    public byte[] GetPayload() => _payload.ToArray();
}
