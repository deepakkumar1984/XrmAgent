using System.Reflection;
using System.Text.Json;

namespace XrmAgent.Core.Models;

/// <summary>
/// Immutable metadata that separates a tool's model-visible schema from its internal CLR binding.
/// </summary>
public sealed class ToolDescriptor
{
    /// <summary>Creates a descriptor discovered from an approved plugin method.</summary>
    public ToolDescriptor(
        string name,
        string pluginId,
        string description,
        JsonElement argumentSchema,
        Type implementationType,
        MethodInfo implementationMethod,
        ToolOperationKind operationKind,
        string requiredPolicy,
        bool requiresApproval,
        int timeoutSeconds)
        : this(name, pluginId, description, argumentSchema, implementationType, implementationMethod,
            operationKind, requiredPolicy, requiresApproval, timeoutSeconds, category: null)
    {
    }

    /// <summary>Creates a descriptor with an explicit routing category.</summary>
    public ToolDescriptor(
        string name,
        string pluginId,
        string description,
        JsonElement argumentSchema,
        Type implementationType,
        MethodInfo implementationMethod,
        ToolOperationKind operationKind,
        string requiredPolicy,
        bool requiresApproval,
        int timeoutSeconds,
        string? category)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(implementationType);
        ArgumentNullException.ThrowIfNull(implementationMethod);
        ArgumentException.ThrowIfNullOrWhiteSpace(requiredPolicy);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutSeconds);
        if (operationKind is not (ToolOperationKind.Read or ToolOperationKind.Write))
        {
            throw new ArgumentOutOfRangeException(nameof(operationKind), "Tool operations must explicitly be classified as read or write.");
        }

        if (category is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(category);
        }

        ToolSchema.ValidateDefinition(argumentSchema);

        Name = name;
        PluginId = pluginId;
        Description = description;
        ArgumentSchema = argumentSchema.Clone();
        ImplementationType = implementationType;
        ImplementationMethod = implementationMethod;
        OperationKind = operationKind;
        RequiredPolicy = requiredPolicy;
        RequiresApproval = requiresApproval;
        TimeoutSeconds = timeoutSeconds;
        Category = category;
    }

    /// <summary>Gets the globally unique stable tool name exposed to the model.</summary>
    public string Name { get; }

    /// <summary>Gets the identifier of the plugin that owns this tool.</summary>
    public string PluginId { get; }

    /// <summary>Gets the model-visible explanation of the tool's purpose.</summary>
    public string Description { get; }

    /// <summary>Gets a cloned JSON Schema generated from the method parameters.</summary>
    public JsonElement ArgumentSchema { get; }

    /// <summary>Gets the internal type resolved from the current dependency-injection scope.</summary>
    public Type ImplementationType { get; }

    /// <summary>Gets the internal method invoked after validation and authorization.</summary>
    public MethodInfo ImplementationMethod { get; }

    /// <summary>Gets whether the tool reads data or can modify a remote environment.</summary>
    public ToolOperationKind OperationKind { get; }

    /// <summary>Gets the application authorization policy required for execution.</summary>
    public string RequiredPolicy { get; }

    /// <summary>Gets whether this exact operation needs an explicit approval decision.</summary>
    public bool RequiresApproval { get; }

    /// <summary>Gets the maximum requested execution time, before the host policy is applied.</summary>
    public int TimeoutSeconds { get; }

    /// <summary>Gets the tool's routing category, or null to use its plugin's declared categories.</summary>
    public string? Category { get; }
}
