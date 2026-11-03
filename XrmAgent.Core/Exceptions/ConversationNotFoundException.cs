namespace XrmAgent.Core.Exceptions;

/// <summary>Indicates an absent or caller-inaccessible conversation without revealing which.</summary>
public sealed class ConversationNotFoundException : Exception
{
    public ConversationNotFoundException() : base("The conversation was not found.") { }
}
