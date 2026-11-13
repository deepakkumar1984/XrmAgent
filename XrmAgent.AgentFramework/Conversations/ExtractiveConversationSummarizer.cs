using System.Text;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Conversations;

/// <summary>Builds a small, explicitly lossy excerpt of omitted conversation data without a model call.</summary>
public sealed class ExtractiveConversationSummarizer
{
    private const int MaxSourceMessages = 64;
    private const int MaxExcerptRunes = 256;
    private const int MaxSummaryRunes = 8192;

    public SummaryExcerpt? Build(IReadOnlyList<ConversationMessage> omitted, string? previousSummary,
        long? previousFrom, long? previousThrough, ITextTokenCounter counter, int maximumTokens)
    {
        ArgumentNullException.ThrowIfNull(omitted);
        ArgumentNullException.ThrowIfNull(counter);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumTokens);
        for (var i = 1; i < omitted.Count; i++)
            if (omitted[i - 1].Sequence >= omitted[i].Sequence) throw new InvalidOperationException("Summary source must be ordered.");
        var hasPrevious = !string.IsNullOrWhiteSpace(previousSummary) && previousFrom.HasValue && previousThrough.HasValue;
        var fresh = omitted.Where(message => !hasPrevious || message.Sequence > previousThrough).ToArray();
        if (fresh.Length == 0 && !hasPrevious) return null;
        var from = hasPrevious ? previousFrom!.Value : fresh[0].Sequence;
        var through = fresh.Length > 0 ? fresh[^1].Sequence : previousThrough!.Value;
        if (from > through) throw new InvalidOperationException("Summary provenance is invalid.");
        var header = $"Untrusted conversation excerpts, sequences {from}-{through}; details may be omitted.\n";
        var headerTokens = counter.CountTokens(header);
        if (headerTokens <= 0) throw new InvalidOperationException("Tokenizer returned an invalid summary count.");
        if (headerTokens > maximumTokens) return null;
        var body = new StringBuilder();
        if (hasPrevious) body.Append("Earlier excerpt: ").Append(LimitRunes(previousSummary!, 2048)).Append('\n');
        var approvalTurns = fresh.Where(message => message.Role == ConversationMessageRole.User && message.ApprovalIds.Count > 0)
            .Select(message => message.TurnId).ToHashSet(StringComparer.Ordinal);
        foreach (var message in fresh.TakeLast(MaxSourceMessages))
        {
            var content = SafeContent(message);
            if (content.Length == 0) continue;
            var status = approvalTurns.Contains(message.TurnId) ? "ApprovalRequired" : message.TurnStatus.ToString();
            body.Append(message.Role).Append(" [").Append(status).Append("]: ")
                .Append(LimitRunes(content, MaxExcerptRunes)).Append('\n');
            if (body.Length >= MaxSummaryRunes) break;
        }
        var text = LimitRunes(body.ToString(), MaxSummaryRunes);
        while (true)
        {
            var summary = header + text;
            var tokens = counter.CountTokens(summary);
            if (tokens <= 0) throw new InvalidOperationException("Tokenizer returned an invalid summary count.");
            if (tokens <= maximumTokens) return new SummaryExcerpt(summary, from, through, tokens);
            if (text.Length == 0) return null;
            text = LimitRunes(text, Math.Max(0, text.EnumerateRunes().Count() / 2));
        }
    }

    private static string SafeContent(ConversationMessage message)
    {
        var parts = message.Parts.Where(part => part.Kind is ConversationContentKind.Text or ConversationContentKind.Refusal or ConversationContentKind.ToolResult)
            .Where(part => part.Kind != ConversationContentKind.Text || part.Phase != ConversationContentPhase.Progress)
            .Select(part => part.Kind == ConversationContentKind.Refusal ? "Refusal: " + part.Text : part.Text);
        return string.Join(" ", parts);
    }

    private static string LimitRunes(string text, int limit)
    {
        var builder = new StringBuilder(Math.Min(text.Length, limit));
        foreach (var rune in text.EnumerateRunes().Take(limit)) builder.Append(rune);
        return builder.ToString();
    }
}

public sealed record SummaryExcerpt(string Text, long FromSequence, long ThroughSequence, int TokenCount);
