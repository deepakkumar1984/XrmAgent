namespace XrmAgent.Core.Models;

/// <summary>Immutable identity and routing metadata for one approved plugin assembly.</summary>
public sealed class PluginDescriptor
{
    /// <summary>Creates plugin metadata and snapshots the supplied category and tag collections.</summary>
    public PluginDescriptor(
        string id,
        string version,
        string description,
        IEnumerable<string>? categories = null,
        IEnumerable<string>? tags = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);

        Id = id;
        Version = version;
        Description = description;
        Categories = Array.AsReadOnly((categories ?? Array.Empty<string>()).ToArray());
        Tags = Array.AsReadOnly((tags ?? Array.Empty<string>()).ToArray());
    }

    /// <summary>Gets the globally unique plugin identifier.</summary>
    public string Id { get; }

    /// <summary>Gets the plugin contract or assembly version advertised by the manifest.</summary>
    public string Version { get; }

    /// <summary>Gets the human-readable capability description used during routing.</summary>
    public string Description { get; }

    /// <summary>Gets routing categories contributed by the plugin.</summary>
    public IReadOnlyList<string> Categories { get; }

    /// <summary>Gets additional routing terms associated with the plugin.</summary>
    public IReadOnlyList<string> Tags { get; }
}
