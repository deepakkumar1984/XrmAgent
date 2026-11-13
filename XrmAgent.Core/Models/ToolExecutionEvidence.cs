namespace XrmAgent.Core.Models;

/// <summary>Minimal, non-secret evidence that a tool returned; arguments and result data are excluded.</summary>
public sealed record ToolExecutionEvidence
{
    public ToolExecutionEvidence(Guid invocationId, string toolName, ToolResultStatus status, Guid? approvalId = null, string? providerCallId = null)
    {
        if (invocationId == Guid.Empty) throw new ArgumentException("An invocation ID is required.", nameof(invocationId));
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        if (toolName.Length > 256 || !toolName.All(character => char.IsAsciiLetterOrDigit(character) || character == '_'))
            throw new ArgumentOutOfRangeException(nameof(toolName));
        if (!Enum.IsDefined(status)) throw new ArgumentOutOfRangeException(nameof(status));
        if (approvalId == Guid.Empty || (approvalId.HasValue && status != ToolResultStatus.ApprovalRequired) ||
            (status == ToolResultStatus.ApprovalRequired && !approvalId.HasValue))
            throw new ArgumentException("Invalid approval evidence.", nameof(approvalId));
        InvocationId = invocationId;
        ToolName = toolName;
        Status = status;
        ApprovalId = approvalId;
        ProviderCallId = providerCallId ?? invocationId.ToString("D");
        ToolExecutionRecord.ValidateProviderCallId(ProviderCallId);
    }

    public Guid InvocationId { get; }
    public string ToolName { get; }
    public ToolResultStatus Status { get; }
    public Guid? ApprovalId { get; }
    public string ProviderCallId { get; }

    public static ToolExecutionEvidence FromRecord(ToolExecutionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new ToolExecutionEvidence(record.InvocationId, record.ToolName, record.Result.Status, record.Result.ApprovalId, record.ProviderCallId);
    }
}
