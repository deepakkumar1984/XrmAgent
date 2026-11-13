using XrmAgent.AgentFramework.Conversations;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Tests;

public sealed class ExtractiveConversationSummarizerTests
{
    [Fact]
    public void ExcerptsAreBoundedUnicodeSafeAndExcludeThinkingSummaries()
    {
        var now = DateTimeOffset.UtcNow;
        var messages = new[]
        {
            new ConversationMessage(0, "turn", ConversationMessageRole.User,
                [new ConversationContentPart(ConversationContentKind.Text, string.Concat(Enumerable.Repeat("😀", 200)))], now, 1, "test"),
            new ConversationMessage(1, "turn", ConversationMessageRole.Assistant,
                [new ConversationContentPart(ConversationContentKind.ThinkingSummary, "do not include"),
                 new ConversationContentPart(ConversationContentKind.Refusal, "cannot help")], now, 1, "test")
        };
        var result = new ExtractiveConversationSummarizer().Build(messages, null, null, null, new RuneCounter(), 120)!;
        Assert.Equal(0, result.FromSequence);
        Assert.Equal(1, result.ThroughSequence);
        Assert.True(result.TokenCount <= 120);
        Assert.Contains("Untrusted", result.Text);
        Assert.DoesNotContain("do not include", result.Text);
        Assert.DoesNotContain('\uFFFD', result.Text);
    }

    [Fact]
    public void PreviousSummaryKeepsItsProvenanceAndMakesTheLossExplicit()
    {
        var now = DateTimeOffset.UtcNow;
        var messages = new[] { new ConversationMessage(5, "turn", ConversationMessageRole.User,
            [new ConversationContentPart(ConversationContentKind.Text, "new question")], now, 1, "test") };
        var result = new ExtractiveConversationSummarizer().Build(messages, "old excerpt", 0, 3, new RuneCounter(), 200)!;
        Assert.Equal(0, result.FromSequence);
        Assert.Equal(5, result.ThroughSequence);
        Assert.Contains("details may be omitted", result.Text);
        Assert.Contains("old excerpt", result.Text);
        Assert.Contains("new question", result.Text);
    }

    private sealed class RuneCounter : ITextTokenCounter
    {
        public string TokenizerId => "rune-v1";
        public int CountTokens(string text) => text.EnumerateRunes().Count();
    }
}
