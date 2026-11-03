using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;
using XrmAgent.Router.Options;

namespace XrmAgent.Router;

/// <summary>Selects authorized catalog tools without executing plugins or calling a model.</summary>
public sealed class ToolRouter : IToolRouter
{
    private readonly IToolRegistry _registry;
    private readonly IToolAuthorizationService _authorization;
    private readonly PluginScorer _scorer;
    private readonly ToolSelectionPolicy _policy;
    private readonly ToolRoutingOptions _options;
    private readonly HashSet<string> _enabledCategories;

    /// <summary>Creates a scoped router with shared stateless scoring and selection policy.</summary>
    public ToolRouter(
        IToolRegistry registry,
        IToolAuthorizationService authorization,
        PluginScorer scorer,
        ToolSelectionPolicy policy,
        ToolRoutingOptions options)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _authorization = authorization ?? throw new ArgumentNullException(nameof(authorization));
        _scorer = scorer ?? throw new ArgumentNullException(nameof(scorer));
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.Validate();
        _enabledCategories = options.EnabledCategories.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Selects tools without explicit plugin preferences.</summary>
    public Task<ToolSelection> SelectAsync(
        string message,
        PluginExecutionContext context,
        IReadOnlyList<string> previousToolNames,
        CancellationToken cancellationToken) =>
        SelectAsync(message, context, previousToolNames, Array.Empty<string>(), cancellationToken);

    /// <summary>Filters authorization before scoring, then bounds the complete selected tool groups.</summary>
    public async Task<ToolSelection> SelectAsync(
        string message,
        PluginExecutionContext context,
        IReadOnlyList<string> previousToolNames,
        IReadOnlyList<string> pluginHints,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(previousToolNames);
        ArgumentNullException.ThrowIfNull(pluginHints);
        if (message.Length > _options.MaxMessageLength)
        {
            throw new ArgumentException("The routing message exceeds the configured length limit.", nameof(message));
        }

        if (pluginHints.Count > _options.MaxPluginHints ||
            pluginHints.Any(hint => string.IsNullOrWhiteSpace(hint) || hint.Length > _options.MaxPluginHintLength))
        {
            throw new ArgumentException("Plugin preferences exceed the configured count or length limits.", nameof(pluginHints));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var query = _scorer.Prepare(message);
        var plugins = _registry.GetPlugins().ToDictionary(plugin => plugin.Id, StringComparer.Ordinal);
        var eligibleTools = new Dictionary<string, ToolDescriptor>(StringComparer.Ordinal);
        foreach (var tool in _registry.GetTools().OrderBy(tool => tool.Name, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ToolOperationPolicy.IsAllowed(tool.OperationKind) ||
                !plugins.TryGetValue(tool.PluginId, out var plugin) || !IsCategoryEnabled(tool, plugin))
            {
                continue;
            }

            // This relevance check is deliberately separate from the read-only policy and from
            // authorization. It becomes relevant only after controlled writes are implemented.
            if (tool.OperationKind == ToolOperationKind.Write && !_scorer.HasExplicitWriteIntent(query, tool))
            {
                continue;
            }

            // Recheck every turn, including previous tools, hints, and lookup companions. Errors
            // propagate rather than turning an unavailable authorization service into a fallback.
            var authorized = await _authorization.IsAuthorizedAsync(tool, context, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (authorized)
            {
                eligibleTools.Add(tool.Name, tool);
            }
        }

        var pluginScores = eligibleTools.Values.Select(tool => tool.PluginId).Distinct(StringComparer.Ordinal)
            .ToDictionary(id => id, id => _scorer.Score(query, plugins[id], Array.Empty<string>(), pluginHints), StringComparer.Ordinal);
        var toolsWithEvidence = new HashSet<string>(StringComparer.Ordinal);
        var candidates = eligibleTools.Values.ToDictionary(tool => tool.Name, tool =>
        {
            var toolScore = _scorer.ScoreTool(query, tool);
            if (toolScore > 0)
            {
                toolsWithEvidence.Add(tool.Name);
            }

            var reason = pluginHints.Contains(tool.PluginId, StringComparer.OrdinalIgnoreCase)
                ? $"Explicit preference for authorized plugin '{tool.PluginId}'."
                : $"Matched catalog metadata for plugin '{tool.PluginId}'.";
            return new ToolRoutingCandidate(tool, Math.Max(pluginScores[tool.PluginId], toolScore), reason,
                (toolScore + _scorer.ScoreActions(query, tool)) / 2);
        }, StringComparer.Ordinal);
        IncludeConversationDependencies(query, plugins, candidates, toolsWithEvidence, previousToolNames, pluginHints);
        cancellationToken.ThrowIfCancellationRequested();
        var confident = candidates.Values.Where(candidate => toolsWithEvidence.Contains(candidate.Tool.Name) &&
            candidate.Score >= _options.MinimumConfidence).ToArray();
        var selected = _policy.ApplyLimits(confident, _options, eligibleTools);
        cancellationToken.ThrowIfCancellationRequested();
        return selected.Count > 0
            ? CreateSelection(selected, usedFallback: false)
            : BuildFallbackSelection(candidates.Values.ToArray(), pluginHints);
    }

    private bool IsCategoryEnabled(ToolDescriptor tool, PluginDescriptor plugin) =>
        _enabledCategories.Count == 0 ||
        (tool.Category is not null
            ? _enabledCategories.Contains(tool.Category)
            : plugin.Categories.Count > 0 && plugin.Categories.All(_enabledCategories.Contains));

    private void IncludeConversationDependencies(
        PluginScorer.RoutingQuery query,
        IReadOnlyDictionary<string, PluginDescriptor> plugins,
        Dictionary<string, ToolRoutingCandidate> candidates,
        HashSet<string> toolsWithEvidence,
        IReadOnlyList<string> previousToolNames,
        IReadOnlyList<string> pluginHints)
    {
        if (previousToolNames.Count == 0 || !query.IsFollowUp)
        {
            return;
        }

        var previous = previousToolNames.ToHashSet(StringComparer.Ordinal);
        var matchedPlugins = candidates.Values.Where(candidate => toolsWithEvidence.Contains(candidate.Tool.Name) &&
            candidate.Score >= _options.MinimumConfidence)
            .Select(candidate => candidate.Tool.PluginId).ToHashSet(StringComparer.Ordinal);
        foreach (var pluginCandidates in candidates.Values.ToArray().GroupBy(candidate => candidate.Tool.PluginId, StringComparer.Ordinal))
        {
            var ownedPrevious = pluginCandidates.Where(candidate => previous.Contains(candidate.Tool.Name))
                .Select(candidate => candidate.Tool.Name).ToArray();
            if (ownedPrevious.Length == 0 ||
                (matchedPlugins.Count > 0 && !matchedPlugins.Contains(pluginCandidates.Key) && !query.HasConversationReference))
            {
                continue;
            }

            var contextScore = _scorer.Score(query, plugins[pluginCandidates.Key], ownedPrevious, pluginHints);
            foreach (var candidate in pluginCandidates)
            {
                if (candidate.Tool.OperationKind != ToolOperationKind.Read && candidate.Score < _options.MinimumConfidence)
                {
                    continue;
                }

                if (!previous.Contains(candidate.Tool.Name) && _scorer.ScoreActions(query, candidate.Tool) == 0)
                {
                    continue;
                }

                toolsWithEvidence.Add(candidate.Tool.Name);
                if (contextScore > candidate.Score)
                {
                    candidates[candidate.Tool.Name] = new ToolRoutingCandidate(candidate.Tool, contextScore,
                        $"Retained authorized follow-up context for plugin '{candidate.Tool.PluginId}'.", candidate.ToolRelevance);
                }
            }
        }
    }

    private ToolSelection BuildFallbackSelection(IReadOnlyList<ToolRoutingCandidate> candidates, IReadOnlyList<string> pluginHints)
    {
        var allowedNames = _options.FallbackToolNames.ToHashSet(StringComparer.Ordinal);
        var safe = _policy.ExcludeUnsafeFallbacks(candidates)
            .Where(candidate => allowedNames.Count == 0 || allowedNames.Contains(candidate.Tool.Name))
            .Select(candidate => new ToolRoutingCandidate(candidate.Tool, candidate.Score,
                "Bounded authorized read-only fallback; routing confidence was insufficient.", candidate.ToolRelevance))
            .ToArray();
        var eligibleFallbackTools = safe.ToDictionary(candidate => candidate.Tool.Name, candidate => candidate.Tool, StringComparer.Ordinal);
        var preferred = safe.Where(candidate => pluginHints.Contains(candidate.Tool.PluginId, StringComparer.OrdinalIgnoreCase)).ToArray();
        // Hints may prioritize a safe fallback, but cannot turn an ambiguous request into a confident match.
        if (preferred.Length > 0)
        {
            var preferredSelection = _policy.ApplyLimits(preferred, _options, eligibleFallbackTools, _options.MaxFallbackTools);
            if (preferredSelection.Count > 0)
            {
                return CreateSelection(preferredSelection, usedFallback: true);
            }
        }

        return CreateSelection(_policy.ApplyLimits(safe, _options, eligibleFallbackTools, _options.MaxFallbackTools), usedFallback: true);
    }

    private static ToolSelection CreateSelection(IReadOnlyList<ToolRoutingCandidate> selected, bool usedFallback) =>
        new(selected.Select(candidate => candidate.Tool.Name),
            selected.ToDictionary(candidate => candidate.Tool.Name, candidate => candidate.Reason, StringComparer.Ordinal),
            usedFallback);
}
