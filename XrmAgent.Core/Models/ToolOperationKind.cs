namespace XrmAgent.Core.Models;

/// <summary>Classifies whether a tool can change an approved remote environment.</summary>
public enum ToolOperationKind
{
    /// <summary>The author has not explicitly classified this operation.</summary>
    Unspecified = -1,

    /// <summary>The tool reads bounded information without changing the environment.</summary>
    Read = 0,

    /// <summary>The tool can create, update, delete, or otherwise change the environment.</summary>
    Write = 1
}
