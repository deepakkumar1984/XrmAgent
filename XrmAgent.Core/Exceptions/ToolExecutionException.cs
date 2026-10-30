namespace XrmAgent.Core.Exceptions;

/// <summary>Indicates a controlled tool-dispatch failure before it is mapped to a safe result.</summary>
public sealed class ToolExecutionException : Exception
{
    /// <summary>Creates an exception with an application-safe error code.</summary>
    public ToolExecutionException(string errorCode, string message)
        : base(message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        ErrorCode = errorCode;
    }

    /// <summary>Creates an exception with an application-safe error code and causal exception.</summary>
    public ToolExecutionException(string errorCode, string message, Exception innerException)
        : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        ErrorCode = errorCode;
    }

    /// <summary>Gets the stable code that callers can safely map to a <c>ToolResult</c>.</summary>
    public string ErrorCode { get; }
}
