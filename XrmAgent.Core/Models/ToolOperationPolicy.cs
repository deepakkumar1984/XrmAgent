namespace XrmAgent.Core.Models;

/// <summary>Enforces the host's read-only rollout until controlled-write safeguards are complete.</summary>
public static class ToolOperationPolicy
{
    /// <summary>
    /// Permits only explicitly classified reads. Changing configuration or catalog metadata alone
    /// cannot enable writes; that requires implementing and reviewing the controlled-write phase.
    /// </summary>
    public static bool IsAllowed(ToolOperationKind operationKind) => operationKind == ToolOperationKind.Read;
}
