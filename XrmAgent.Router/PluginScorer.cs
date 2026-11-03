using System.Text.RegularExpressions;
using XrmAgent.Core.Models;

namespace XrmAgent.Router;

/// <summary>Scores catalog metadata using normalized terms, explicit preferences, and follow-up context.</summary>
public sealed partial class PluginScorer
{
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "a", "an", "and", "are", "as", "at", "be", "by", "can", "could", "dataverse", "do", "does",
        "for", "from", "give", "how", "i", "in", "information", "is", "it", "me", "my", "of", "on",
        "operation", "please", "some", "something", "tell", "that", "the", "their", "them", "these",
        "this", "those", "to", "tool", "us", "we", "what", "which", "with", "would", "you", "your",
        "about", "also", "same", "previous", "earlier", "no", "not", "never", "without", "avoid"
    };

    private static readonly HashSet<string> Actions = new(StringComparer.Ordinal)
    {
        "get", "compare", "create", "add", "delete", "remove", "assign", "update", "export", "import",
        "publish", "unpublish", "count", "search", "query", "validate", "execute", "explain", "continue",
        "retry", "again", "more", "next"
    };

    private static readonly HashSet<string> FollowUpActions = new(StringComparer.Ordinal)
    {
        "compare", "explain", "continue", "retry", "again", "more", "next"
    };

    private static readonly HashSet<string> WriteActions = new(StringComparer.Ordinal)
    {
        "create", "add", "delete", "remove", "assign", "update", "import", "publish", "unpublish"
    };

    private static readonly HashSet<string> ConversationReferences = new(StringComparer.Ordinal)
    {
        "it", "them", "those", "that", "these", "same", "previous", "earlier"
    };

    private static readonly Dictionary<string, string> Synonyms = new(StringComparer.Ordinal)
    {
        ["table"] = "entity", ["tables"] = "entity", ["entities"] = "entity",
        ["column"] = "attribute", ["columns"] = "attribute", ["attributes"] = "attribute",
        ["field"] = "attribute", ["fields"] = "attribute", ["roles"] = "role",
        ["permissions"] = "privilege", ["permission"] = "privilege", ["privileges"] = "privilege",
        ["solutions"] = "solution", ["components"] = "component", ["relationships"] = "relationship",
        ["records"] = "record", ["users"] = "user", ["teams"] = "team", ["members"] = "member",
        ["plugins"] = "plugin", ["tools"] = "tool", ["operations"] = "operation",
        ["list"] = "get", ["show"] = "get", ["find"] = "get", ["inspect"] = "get", ["read"] = "get",
        ["write"] = "update", ["edit"] = "update", ["set"] = "update", ["modify"] = "update", ["change"] = "update",
        ["retrieve"] = "get", ["lookup"] = "get", ["comparison"] = "compare",
        ["difference"] = "compare", ["differences"] = "compare", ["comparing"] = "compare",
        ["queries"] = "query", ["running"] = "execute", ["run"] = "execute"
    };

    /// <summary>
    /// Scores one plugin. Previous tool names must already be authorized and filtered to this plugin
    /// by the router; hints are exact plugin IDs and only affect preference.
    /// </summary>
    public double Score(
        string message,
        PluginDescriptor plugin,
        IReadOnlyList<string> previousToolNames,
        IReadOnlyList<string>? pluginHints = null)
        => Score(Prepare(message), plugin, previousToolNames, pluginHints);

    internal double Score(
        RoutingQuery query,
        PluginDescriptor plugin,
        IReadOnlyList<string> previousToolNames,
        IReadOnlyList<string>? pluginHints = null)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        ArgumentNullException.ThrowIfNull(previousToolNames);
        var id = NormalizeTerms(plugin.Id).ToHashSet(StringComparer.Ordinal);
        var tags = NormalizeTerms(string.Join(" ", plugin.Tags)).ToHashSet(StringComparer.Ordinal);
        var categories = NormalizeTerms(string.Join(" ", plugin.Categories)).ToHashSet(StringComparer.Ordinal);
        var description = NormalizeTerms(plugin.Description).ToHashSet(StringComparer.Ordinal);
        var evidence = query.Topics.Sum(term => id.Contains(term) ? 3 :
            tags.Contains(term) || categories.Contains(term) ? 2 : description.Contains(term) ? 1 : 0);
        var score = Confidence(evidence);
        if (pluginHints?.Contains(plugin.Id, StringComparer.OrdinalIgnoreCase) == true)
        {
            score = Math.Max(score, 0.9);
        }

        if (previousToolNames.Count > 0 && query.IsFollowUp)
        {
            score = Math.Max(score, 0.6);
        }

        return score;
    }

    /// <summary>Scores a tool's public name and description against the request's subject terms.</summary>
    public double ScoreTool(string message, ToolDescriptor tool) => ScoreTool(Prepare(message), tool);

    internal double ScoreTool(RoutingQuery query, ToolDescriptor tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        var name = NormalizeTerms(tool.Name).ToHashSet(StringComparer.Ordinal);
        var description = NormalizeTerms(tool.Description).ToHashSet(StringComparer.Ordinal);
        var evidence = query.Topics.Sum(term => name.Contains(term) ? 3 : description.Contains(term) ? 1 : 0);
        return Confidence(evidence);
    }

    /// <summary>Measures requested actions separately so a verb alone cannot enable write tools.</summary>
    public double ScoreActions(string message, ToolDescriptor tool) => ScoreActions(Prepare(message), tool);

    internal double ScoreActions(RoutingQuery query, ToolDescriptor tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        var actions = query.Actions;
        if (actions.Length == 0)
        {
            return 0;
        }

        var toolTerms = NormalizeTerms($"{tool.Name} {tool.Description}").ToHashSet(StringComparer.Ordinal);
        return (double)actions.Count(toolTerms.Contains) / actions.Length;
    }

    /// <summary>
    /// Conservatively identifies a matching action and subject for a future write-capable rollout.
    /// This is a relevance heuristic, never authorization or approval.
    /// </summary>
    public bool HasExplicitWriteIntent(string message, ToolDescriptor tool) =>
        HasExplicitWriteIntent(Prepare(message), tool);

    internal bool HasExplicitWriteIntent(RoutingQuery query, ToolDescriptor tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        if (tool.OperationKind != ToolOperationKind.Write || query.HasNegation)
        {
            return false;
        }

        var toolTerms = NormalizeTerms($"{tool.Name} {tool.Description}").ToHashSet(StringComparer.Ordinal);
        var pluginTerms = NormalizeTerms(tool.PluginId).ToHashSet(StringComparer.Ordinal);
        return query.Actions.Any(action => WriteActions.Contains(action) && toolTerms.Contains(action)) &&
            query.Topics.Any(topic => !pluginTerms.Contains(topic) && toolTerms.Contains(topic));
    }

    /// <summary>Recognizes references to an earlier turn or subject-free continuation commands.</summary>
    public bool IsFollowUpMessage(string message) => Prepare(message).IsFollowUp;

    /// <summary>Checks for explicit references without relying on tool-name prefixes.</summary>
    public bool HasConversationReference(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return TermPattern().Matches(message.ToLowerInvariant()).Any(match => ConversationReferences.Contains(match.Value));
    }

    /// <summary>Normalizes casing, compound names, plurals, and Dataverse terminology into unique terms.</summary>
    public IReadOnlyList<string> NormalizeTerms(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var separated = CompoundNamePattern().Replace(message, " ").ToLowerInvariant();
        return Array.AsReadOnly(TermPattern().Matches(separated)
            .Select(match => Synonyms.GetValueOrDefault(match.Value, match.Value))
            .Where(term => !StopWords.Contains(term))
            .Distinct(StringComparer.Ordinal)
            .ToArray());
    }

    internal RoutingQuery Prepare(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var terms = NormalizeTerms(message);
        var topics = terms.Where(term => !Actions.Contains(term)).ToArray();
        var actions = terms.Where(Actions.Contains).ToArray();
        var hasReference = HasConversationReference(message);
        return new RoutingQuery(topics, actions, hasReference,
            hasReference || (topics.Length == 0 && actions.Any(FollowUpActions.Contains)),
            NegationPattern().IsMatch(message));
    }

    internal sealed record RoutingQuery(
        IReadOnlyList<string> Topics,
        string[] Actions,
        bool HasConversationReference,
        bool IsFollowUp,
        bool HasNegation);

    private static double Confidence(int evidence) => (double)evidence / (evidence + 2.0);

    [GeneratedRegex(@"[\p{L}\p{Nd}]+", RegexOptions.CultureInvariant)]
    private static partial Regex TermPattern();

    [GeneratedRegex(@"(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", RegexOptions.CultureInvariant)]
    private static partial Regex CompoundNamePattern();

    [GeneratedRegex(@"\b(?:no|not|never|without|avoid|dont|cannot)\b|\b(?:don|can)['’]t\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NegationPattern();
}
