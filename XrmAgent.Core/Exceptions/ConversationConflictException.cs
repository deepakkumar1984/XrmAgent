namespace XrmAgent.Core.Exceptions;

/// <summary>Indicates a busy conversation or an optimistic-concurrency conflict.</summary>
public sealed class ConversationConflictException : Exception
{
    public ConversationConflictException() : base("The conversation is busy or has changed.") { }
}
