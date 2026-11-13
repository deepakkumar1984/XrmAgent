using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Exceptions;
using XrmAgent.Core.Models;

namespace XrmAgent.Registry;

/// <summary>An immutable, validated snapshot of the explicitly approved catalog.</summary>
public sealed class ToolRegistry : IToolRegistry
{
    private readonly IReadOnlyList<PluginDescriptor> _plugins;
    private readonly IReadOnlyList<ToolDescriptor> _tools;
    private readonly Dictionary<string, ToolDescriptor> _byName;

    internal ToolRegistry(IEnumerable<PluginDescriptor> plugins, IEnumerable<ToolDescriptor> tools)
    {
        _plugins = Array.AsReadOnly(plugins.ToArray());
        _tools = Array.AsReadOnly(tools.ToArray());
        _byName = _tools.ToDictionary(tool => tool.Name, StringComparer.Ordinal);
    }

    public IReadOnlyList<PluginDescriptor> GetPlugins() => _plugins;
    public IReadOnlyList<ToolDescriptor> GetTools() => _tools;
    public ToolDescriptor GetRequiredTool(string toolName) =>
        toolName is not null && _byName.TryGetValue(toolName, out var tool)
            ? tool : throw new ToolValidationException("Unknown tool.");
}
