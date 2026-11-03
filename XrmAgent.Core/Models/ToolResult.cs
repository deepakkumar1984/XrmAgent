using System.Text.Json;

namespace XrmAgent.Core.Models;

/// <summary>Contains bounded, model-safe output from one attempted tool execution.</summary>
public sealed class ToolResult
{
    /// <summary>Creates a result and snapshots the optional JSON payload.</summary>
    public ToolResult(
        ToolResultStatus status,
        JsonElement? data = null,
        string? errorCode = null,
        string? continuationToken = null,
        bool isTruncated = false,
        Guid? approvalId = null)
    {
        Status = status;
        Data = data?.Clone();
        ErrorCode = errorCode;
        ContinuationToken = continuationToken;
        IsTruncated = isTruncated;
        ApprovalId = approvalId;
    }

    /// <summary>Gets the terminal or pending state of the operation.</summary>
    public ToolResultStatus Status { get; }

    /// <summary>Gets sanitized structured data, when the result contains data.</summary>
    public JsonElement? Data { get; }

    /// <summary>Gets a stable safe error code, never a raw exception message.</summary>
    public string? ErrorCode { get; }

    /// <summary>Gets an opaque token for retrieving the next bounded result page.</summary>
    public string? ContinuationToken { get; }

    /// <summary>Gets whether data was shortened to meet the configured output limit.</summary>
    public bool IsTruncated { get; }

    /// <summary>Gets the public approval reference, when this result requires a decision.</summary>
    public Guid? ApprovalId { get; }
}
