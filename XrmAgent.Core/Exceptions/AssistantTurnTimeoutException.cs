namespace XrmAgent.Core.Exceptions;

/// <summary>The host's turn deadline expired independently of a caller disconnect.</summary>
public sealed class AssistantTurnTimeoutException : TimeoutException
{
    public AssistantTurnTimeoutException() : base("The assistant turn exceeded its time limit.") { }
}
