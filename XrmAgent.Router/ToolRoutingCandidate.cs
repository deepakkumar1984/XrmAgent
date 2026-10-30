using XrmAgent.Core.Models;

namespace XrmAgent.Router;

/// <summary>Associates authorized tool metadata with deterministic routing evidence.</summary>
public sealed class ToolRoutingCandidate
{
    /// <summary>Creates a candidate with normalized confidence and within-plugin relevance.</summary>
    public ToolRoutingCandidate(ToolDescriptor tool, double score, string reason, double toolRelevance = 0)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        ValidateScore(score);
        ValidateScore(toolRelevance);
        Tool = tool;
        Score = score;
        Reason = reason;
        ToolRelevance = toolRelevance;
    }

    /// <summary>Gets metadata that has already passed category and caller authorization checks.</summary>
    public ToolDescriptor Tool { get; }

    /// <summary>Gets confidence derived from current metadata, hints, or relevant conversation context.</summary>
    public double Score { get; }

    /// <summary>Gets tool-specific relevance used to break ties within a matched plugin.</summary>
    public double ToolRelevance { get; }

    /// <summary>Gets a safe internal explanation without retaining caller message content.</summary>
    public string Reason { get; }

    private static void ValidateScore(double score)
    {
        if (!double.IsFinite(score) || score < 0 || score > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(score));
        }
    }
}
