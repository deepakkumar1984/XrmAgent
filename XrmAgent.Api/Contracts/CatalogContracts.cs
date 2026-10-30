using System.Text.Json;

namespace XrmAgent.Api.Contracts;

/// <summary>Returns only caller-visible plugin metadata.</summary>
public sealed class PluginResponse
{
    /// <summary>Gets or sets the stable plugin identifier.</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>Gets or sets the plugin version.</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>Gets or sets the safe capability description.</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>Gets or sets tool names the caller is permitted to discover.</summary>
    public IReadOnlyList<string> ToolNames { get; init; } = Array.Empty<string>();
}

/// <summary>Returns safe tool metadata without disclosing CLR bindings or internal policies.</summary>
public sealed class ToolResponse
{
    /// <summary>Gets or sets the stable tool name.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Gets or sets the owning plugin identifier.</summary>
    public string PluginId { get; init; } = string.Empty;

    /// <summary>Gets or sets the safe model-visible description.</summary>
    public string Description { get; init; } = string.Empty;
}

/// <summary>Returns the public schema for an authorized tool.</summary>
public sealed class ToolSchemaResponse
{
    /// <summary>Gets or sets the stable tool name.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Gets or sets the safe tool description.</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>Gets or sets the generated typed-argument JSON Schema.</summary>
    public JsonElement ArgumentSchema { get; init; }
}
