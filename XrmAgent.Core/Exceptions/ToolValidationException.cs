namespace XrmAgent.Core.Exceptions;

/// <summary>Indicates that a tool definition or invocation violates a controlled validation rule.</summary>
public sealed class ToolValidationException : Exception
{
    /// <summary>Creates an exception with a safe validation message.</summary>
    public ToolValidationException(string message)
        : base(message)
    {
    }

    /// <summary>Creates an exception with a safe validation message and the causal exception.</summary>
    public ToolValidationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
