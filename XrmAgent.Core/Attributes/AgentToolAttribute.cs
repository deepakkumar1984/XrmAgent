using XrmAgent.Core.Models;

namespace XrmAgent.Core.Attributes;

/// <summary>
/// Marks a public plugin method as an approved AI-callable tool candidate.
/// </summary>
/// <remarks>
/// Startup discovery derives the argument schema from the method's typed parameters. The registry
/// validates this metadata and rejects duplicate or unsafe definitions before requests are served.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class AgentToolAttribute : Attribute
{
    /// <summary>Gets or sets the globally unique, stable function name.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Gets or sets the model-visible explanation of when to use the function.</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>Gets or sets the routing category, such as <c>Security</c> or <c>Metadata</c>.</summary>
    public string Category { get; init; } = string.Empty;

    /// <summary>Gets or sets whether the tool reads data or can change it.</summary>
    public ToolOperationKind OperationKind { get; init; } = ToolOperationKind.Unspecified;

    /// <summary>Gets or sets the application policy required to run this function.</summary>
    public string RequiredPolicy { get; init; } = string.Empty;

    /// <summary>Gets or sets whether structured user approval is required before execution.</summary>
    public bool RequiresApproval { get; init; }

    /// <summary>Gets or sets the requested execution timeout, subject to the host maximum.</summary>
    public int TimeoutSeconds { get; init; } = 30;
}
