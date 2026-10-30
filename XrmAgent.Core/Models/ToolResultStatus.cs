namespace XrmAgent.Core.Models;

/// <summary>Defines the safe outcome states returned to the agent and API layers.</summary>
public enum ToolResultStatus
{
    /// <summary>The operation completed successfully.</summary>
    Success,

    /// <summary>The supplied tool arguments did not pass validation.</summary>
    ValidationFailed,

    /// <summary>The caller is not allowed to perform the requested operation.</summary>
    Forbidden,

    /// <summary>The operation is waiting for a structured approval decision.</summary>
    ApprovalRequired,

    /// <summary>The operation exceeded its execution deadline.</summary>
    TimedOut,

    /// <summary>The operation failed with a safe application error.</summary>
    Failed,

    /// <summary>
    /// A write may have reached the remote service, but its final outcome cannot be confirmed.
    /// </summary>
    OutcomeUnknown
}
