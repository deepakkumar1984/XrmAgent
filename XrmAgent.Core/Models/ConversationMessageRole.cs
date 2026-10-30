namespace XrmAgent.Core.Models;

/// <summary>Identifies the source of a persisted conversation message.</summary>
public enum ConversationMessageRole
{
    /// <summary>A message supplied by the authenticated caller.</summary>
    User,

    /// <summary>A user-visible answer produced by the assistant.</summary>
    Assistant,

    /// <summary>A sanitized function request or result retained for conversation continuity.</summary>
    Tool
}
