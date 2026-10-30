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
        cancellationToken.ThrowIfCancellationRequested();
        var plugins = _registry.GetPlugins().ToDictionary(plugin => plugin.Id, StringComparer.Ordinal);
        var eligibleTools = new Dictionary<string, ToolDescriptor>(StringComparer.Ordinal);
        foreach (var tool in _registry.GetTools().OrderBy(tool => tool.Name, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!plugins.TryGetValue(tool.PluginId, out var plugin) || !IsCategoryEnabled(tool, plugin))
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
            .ToDictionary(id => id, id => _scorer.Score(message, plugins[id], Array.Empty<string>(), pluginHints), StringComparer.Ordinal);
        var candidates = eligibleTools.Values.ToDictionary(tool => tool.Name, tool =>
        {
            var toolScore = _scorer.ScoreTool(message, tool);
            var reason = pluginHints.Contains(tool.PluginId, StringComparer.OrdinalIgnoreCase)
                ? $"Explicit preference for authorized plugin '{tool.PluginId}'."
                : $"Matched catalog metadata for plugin '{tool.PluginId}'.";
            return new ToolRoutingCandidate(tool, Math.Max(pluginScores[tool.PluginId], toolScore), reason,
                (toolScore + _scorer.ScoreActions(message, tool)) / 2);
        }, StringComparer.Ordinal);
        IncludeConversationDependencies(message, plugins, candidates, previousToolNames, pluginHints);
        cancellationToken.ThrowIfCancellationRequested();
        var confident = candidates.Values.Where(candidate => candidate.Score >= _options.MinimumConfidence).ToArray();
        var selected = _policy.ApplyLimits(confident, _options, eligibleTools);
        cancellationToken.ThrowIfCancellationRequested();
        return selected.Count > 0
            ? CreateSelection(selected, usedFallback: false)
            : BuildFallbackSelection(candidates.Values.ToArray());
    }

    private bool IsCategoryEnabled(ToolDescriptor tool, PluginDescriptor plugin) =>
        _enabledCategories.Count == 0 ||
        (tool.Category is not null
            ? _enabledCategories.Contains(tool.Category)
            : plugin.Categories.Count > 0 && plugin.Categories.All(_enabledCategories.Contains));

    private void IncludeConversationDependencies(
        string message,
        IReadOnlyDictionary<string, PluginDescriptor> plugins,
        Dictionary<string, ToolRoutingCandidate> candidates,
        IReadOnlyList<string> previousToolNames,
        IReadOnlyList<string> pluginHints)
    {
        if (previousToolNames.Count == 0 || !_scorer.IsFollowUpMessage(message))
        {
            return;
        }

        var previous = previousToolNames.ToHashSet(StringComparer.Ordinal);
        var matchedPlugins = candidates.Values.Where(candidate => candidate.Score >= _options.MinimumConfidence)
            .Select(candidate => candidate.Tool.PluginId).ToHashSet(StringComparer.Ordinal);
        foreach (var pluginCandidates in candidates.Values.ToArray().GroupBy(candidate => candidate.Tool.PluginId, StringComparer.Ordinal))
        {
            var ownedPrevious = pluginCandidates.Where(candidate => previous.Contains(candidate.Tool.Name))
                .Select(candidate => candidate.Tool.Name).ToArray();
            if (ownedPrevious.Length == 0 ||
                (matchedPlugins.Count > 0 && !matchedPlugins.Contains(pluginCandidates.Key) && !_scorer.HasConversationReference(message)))
            {
                continue;
            }

            var contextScore = _scorer.Score(message, plugins[pluginCandidates.Key], ownedPrevious, pluginHints);
            foreach (var candidate in pluginCandidates)
            {
                if (candidate.Tool.OperationKind != ToolOperationKind.Read && candidate.Score < _options.MinimumConfidence)
                {
                    continue;
                }

                if (!previous.Contains(candidate.Tool.Name) && _scorer.ScoreActions(message, candidate.Tool) == 0)
                {
                    continue;
                }

                if (contextScore > candidate.Score)
                {
                    candidates[candidate.Tool.Name] = new ToolRoutingCandidate(candidate.Tool, contextScore,
                        $"Retained authorized follow-up context for plugin '{candidate.Tool.PluginId}'.", candidate.ToolRelevance);
                }
            }
        }
    }

    private ToolSelection BuildFallbackSelection(IReadOnlyList<ToolRoutingCandidate> candidates)
    {
        var allowedNames = _options.FallbackToolNames.ToHashSet(StringComparer.Ordinal);
        var safe = _policy.ExcludeUnsafeFallbacks(candidates)
            .Where(candidate => allowedNames.Count == 0 || allowedNames.Contains(candidate.Tool.Name))
            .Select(candidate => new ToolRoutingCandidate(candidate.Tool, candidate.Score,
                "Bounded authorized read-only fallback; routing confidence was insufficient.", candidate.ToolRelevance))
            .ToArray();
        var eligibleFallbackTools = safe.ToDictionary(candidate => candidate.Tool.Name, candidate => candidate.Tool, StringComparer.Ordinal);
        return CreateSelection(_policy.ApplyLimits(safe, _options, eligibleFallbackTools, _options.MaxFallbackTools), usedFallback: true);
    }

    private static ToolSelection CreateSelection(IReadOnlyList<ToolRoutingCandidate> selected, bool usedFallback) =>
        new(selected.Select(candidate => candidate.Tool.Name),
            selected.ToDictionary(candidate => candidate.Tool.Name, candidate => candidate.Reason, StringComparer.Ordinal),
            usedFallback);
}
