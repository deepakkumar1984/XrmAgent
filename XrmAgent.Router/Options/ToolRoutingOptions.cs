namespace XrmAgent.Router.Options;

/// <summary>Defines host limits and metadata-based routing preferences.</summary>
public sealed class ToolRoutingOptions
{
    /// <summary>Gets the maximum number of characters accepted in a routing message.</summary>
    public int MaxMessageLength { get; init; } = 256_000;

    /// <summary>Gets the maximum number of untrusted plugin preferences per request.</summary>
    public int MaxPluginHints { get; init; } = 20;

    /// <summary>Gets the maximum length of one untrusted plugin preference.</summary>
    public int MaxPluginHintLength { get; init; } = 100;

    /// <summary>Gets the maximum number of functions, including required companions, selected per turn.</summary>
    public int MaxSelectedTools { get; init; } = 15;

    /// <summary>Gets the maximum estimated UTF-8 bytes of the selected public function definitions.</summary>
    public int MaxSelectedSchemaBytes { get; init; } = 65_536;

    /// <summary>Gets the minimum metadata confidence needed for normal routing.</summary>
    public double MinimumConfidence { get; init; } = 0.5;

    /// <summary>Gets whether one selection may contain functions from multiple plugins.</summary>
    public bool AllowMultiplePlugins { get; init; } = true;

    /// <summary>Gets an optional cap applied to each plugin in addition to the global tool cap.</summary>
    public int? MaxToolsPerPlugin { get; init; }

    /// <summary>Gets additional plugin-specific caps. Plugin IDs are compared without case.</summary>
    public Dictionary<string, int> PerPluginToolCaps { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets enabled categories; an empty list enables all catalog categories.</summary>
    public string[] EnabledCategories { get; init; } = [];

    /// <summary>Gets the maximum number of read-only functions exposed for low-confidence requests.</summary>
    public int MaxFallbackTools { get; init; } = 3;

    /// <summary>Gets an optional exact-name allowlist for fallback functions; empty permits eligible reads.</summary>
    public string[] FallbackToolNames { get; init; } = [];

    /// <summary>Gets exact tool-name mappings to required read-only lookup functions.</summary>
    public Dictionary<string, string[]> RequiredCompanions { get; init; } = new(StringComparer.Ordinal);

    /// <summary>Rejects invalid limits, ambiguous configuration, and cyclic companion mappings at startup.</summary>
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxMessageLength);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxPluginHints);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxPluginHintLength);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxSelectedTools);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxSelectedSchemaBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxFallbackTools);
        if (!double.IsFinite(MinimumConfidence) || MinimumConfidence <= 0 || MinimumConfidence > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MinimumConfidence), "Confidence must be greater than zero and at most one.");
        }

        if (MaxToolsPerPlugin is int cap)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cap, nameof(MaxToolsPerPlugin));
        }

        ArgumentNullException.ThrowIfNull(PerPluginToolCaps);
        var pluginIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (pluginId, pluginCap) in PerPluginToolCaps)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pluginCap);
            if (!pluginIds.Add(pluginId))
            {
                throw new ArgumentException("Plugin caps must have unique IDs ignoring case.", nameof(PerPluginToolCaps));
            }
        }

        ValidateNames(EnabledCategories, StringComparer.OrdinalIgnoreCase);
        ValidateNames(FallbackToolNames, StringComparer.Ordinal);
        ArgumentNullException.ThrowIfNull(RequiredCompanions);
        foreach (var (toolName, companions) in RequiredCompanions)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
            ValidateNames(companions, StringComparer.Ordinal);
        }

        var visited = new HashSet<string>(StringComparer.Ordinal);
        foreach (var toolName in RequiredCompanions.Keys)
        {
            ValidateCompanionGraph(toolName, visited, new HashSet<string>(StringComparer.Ordinal));
        }
    }

    private static void ValidateNames(string[] names, StringComparer comparer)
    {
        ArgumentNullException.ThrowIfNull(names);
        var uniqueNames = new HashSet<string>(comparer);
        foreach (var name in names)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            if (!uniqueNames.Add(name))
            {
                throw new ArgumentException("Routing names must be unique.", nameof(names));
            }
        }
    }

    private void ValidateCompanionGraph(string toolName, HashSet<string> visited, HashSet<string> path)
    {
        if (visited.Contains(toolName))
        {
            return;
        }

        if (!path.Add(toolName))
        {
            throw new ArgumentException("Required companion mappings must not contain cycles.", nameof(RequiredCompanions));
        }

        if (RequiredCompanions.TryGetValue(toolName, out var companions))
        {
            foreach (var companion in companions)
            {
                ValidateCompanionGraph(companion, visited, path);
            }
        }

        path.Remove(toolName);
        visited.Add(toolName);
    }
}
