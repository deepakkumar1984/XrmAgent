using XrmAgent.Core.Models;

namespace XrmAgent.Core.Abstractions;

/// <summary>
/// Provides the immutable catalog of tools that passed startup validation.
/// </summary>
public interface IToolRegistry
{
    /// <summary>Gets approved plugin metadata without creating plugin instances.</summary>
    IReadOnlyList<PluginDescriptor> GetPlugins();

    /// <summary>Gets all approved tool definitions before caller-specific routing.</summary>
    IReadOnlyList<ToolDescriptor> GetTools();

    /// <summary>
    /// Gets the exact, globally unique tool definition.
    /// </summary>
    /// <exception cref="Exceptions.ToolValidationException">
    /// Thrown when <paramref name="toolName"/> is not in the approved catalog.
    /// </exception>
    ToolDescriptor GetRequiredTool(string toolName);
}
