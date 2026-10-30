using System.Text.Json;
using XrmAgent.Core.Models;
using XrmAgent.Router.Options;

namespace XrmAgent.Router;

/// <summary>Applies count, schema, plugin, and dependency limits to authorized routing candidates.</summary>
public sealed class ToolSelectionPolicy
{
    /// <summary>
    /// Selects complete companion groups. Multi-plugin routing gives each matched plugin a chance
    /// before filling remaining capacity, so a large plugin cannot monopolize the selection.
    /// </summary>
    public IReadOnlyList<ToolRoutingCandidate> ApplyLimits(
        IReadOnlyList<ToolRoutingCandidate> candidates,
        ToolRoutingOptions options,
        IReadOnlyDictionary<string, ToolDescriptor> eligibleTools,
        int? maximumTools = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(eligibleTools);
        var limit = Math.Min(options.MaxSelectedTools, maximumTools ?? options.MaxSelectedTools);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var ordered = candidates
            .OrderByDescending(candidate => candidate.Score)
            .ThenByDescending(candidate => candidate.ToolRelevance)
            .ThenBy(candidate => candidate.Tool.Name, StringComparer.Ordinal)
            .DistinctBy(candidate => candidate.Tool.Name, StringComparer.Ordinal)
            .ToArray();
        var selected = new List<ToolRoutingCandidate>();
        var selectedNames = new HashSet<string>(StringComparer.Ordinal);
        var pluginCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var schemaSizes = new Dictionary<string, int>(StringComparer.Ordinal);
        long definitionBytes = 0;

        if (options.AllowMultiplePlugins)
        {
            foreach (var pluginCandidates in ordered.GroupBy(candidate => candidate.Tool.PluginId, StringComparer.Ordinal))
            {
                if (pluginCounts.ContainsKey(pluginCandidates.Key))
                {
                    continue;
                }

                foreach (var candidate in pluginCandidates)
                {
                    if (TryInclude(candidate))
                    {
                        break;
                    }
                }
            }
        }

        foreach (var candidate in ordered)
        {
            if (!selectedNames.Contains(candidate.Tool.Name))
            {
                TryInclude(candidate);
            }
        }

        return selected.AsReadOnly();

        bool TryInclude(ToolRoutingCandidate candidate)
        {
            var group = IncludeRequiredCompanions(candidate, eligibleTools, options);
            if (group is null)
            {
                return false;
            }

            var additions = group.Where(item => !selectedNames.Contains(item.Tool.Name)).ToArray();
            var totalCount = selected.Count + additions.Length;
            if (totalCount > limit)
            {
                return false;
            }

            if (!options.AllowMultiplePlugins &&
                selected.Select(item => item.Tool.PluginId).Concat(additions.Select(item => item.Tool.PluginId))
                    .Distinct(StringComparer.Ordinal).Skip(1).Any())
            {
                return false;
            }

            foreach (var pluginGroup in additions.GroupBy(item => item.Tool.PluginId, StringComparer.Ordinal))
            {
                if (pluginCounts.GetValueOrDefault(pluginGroup.Key) + pluginGroup.Count() > PluginCap(pluginGroup.Key, options))
                {
                    return false;
                }
            }

            long addedBytes = 0;
            foreach (var addition in additions)
            {
                if (!schemaSizes.TryGetValue(addition.Tool.Name, out var size))
                {
                    size = EstimateSchemaBytes(addition.Tool);
                    schemaSizes.Add(addition.Tool.Name, size);
                }

                addedBytes += size;
            }

            // Include array brackets and commas in addition to the public function definitions.
            if (definitionBytes + addedBytes + totalCount + 1 > options.MaxSelectedSchemaBytes)
            {
                return false;
            }

            foreach (var addition in additions)
            {
                selected.Add(addition);
                selectedNames.Add(addition.Tool.Name);
                pluginCounts[addition.Tool.PluginId] = pluginCounts.GetValueOrDefault(addition.Tool.PluginId) + 1;
            }

            definitionBytes += addedBytes;
            return true;
        }
    }

    /// <summary>
    /// Resolves a transitive lookup group from already-authorized metadata, or rejects the entire
    /// parent when a required companion is unavailable, unsafe, or cyclic.
    /// </summary>
    public IReadOnlyList<ToolRoutingCandidate>? IncludeRequiredCompanions(
        ToolRoutingCandidate candidate,
        IReadOnlyDictionary<string, ToolDescriptor> eligibleTools,
        ToolRoutingOptions options)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(eligibleTools);
        ArgumentNullException.ThrowIfNull(options);
        var group = new List<ToolRoutingCandidate>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var path = new HashSet<string>(StringComparer.Ordinal);
        return Visit(candidate.Tool.Name, isCompanion: false) ? group.AsReadOnly() : null;

        bool Visit(string toolName, bool isCompanion)
        {
            if (!eligibleTools.TryGetValue(toolName, out var tool) ||
                (isCompanion && tool.OperationKind != ToolOperationKind.Read))
            {
                return false;
            }

            if (visited.Contains(toolName))
            {
                return true;
            }

            if (!path.Add(toolName))
            {
                return false;
            }

            if (options.RequiredCompanions.TryGetValue(toolName, out var companions))
            {
                foreach (var companion in companions)
                {
                    if (!Visit(companion, isCompanion: true))
                    {
                        return false;
                    }
                }
            }

            path.Remove(toolName);
            visited.Add(toolName);
            group.Add(new ToolRoutingCandidate(
                tool,
                candidate.Score,
                isCompanion ? $"Required lookup companion for '{candidate.Tool.Name}'." : candidate.Reason,
                isCompanion ? 0 : candidate.ToolRelevance));
            return true;
        }
    }

    /// <summary>Removes writes and approval-requiring reads from low-confidence fallback candidates.</summary>
    public IReadOnlyList<ToolRoutingCandidate> ExcludeUnsafeFallbacks(IEnumerable<ToolRoutingCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        return Array.AsReadOnly(candidates
            .Where(candidate => candidate.Tool.OperationKind == ToolOperationKind.Read && !candidate.Tool.RequiresApproval)
            .ToArray());
    }

    /// <summary>
    /// Estimates the UTF-8 size of a public function definition. Provider framing and token counts
    /// still require verification by the runtime; internal CLR and policy metadata are excluded.
    /// </summary>
    public static int EstimateSchemaBytes(ToolDescriptor tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "function",
            function = new { name = tool.Name, description = tool.Description, parameters = tool.ArgumentSchema }
        }).Length;
    }

    private static int PluginCap(string pluginId, ToolRoutingOptions options)
    {
        var cap = Math.Min(options.MaxSelectedTools, options.MaxToolsPerPlugin ?? options.MaxSelectedTools);
        foreach (var (configuredId, configuredCap) in options.PerPluginToolCaps)
        {
            if (string.Equals(pluginId, configuredId, StringComparison.OrdinalIgnoreCase))
            {
                cap = Math.Min(cap, configuredCap);
            }
        }

        return cap;
    }
}
