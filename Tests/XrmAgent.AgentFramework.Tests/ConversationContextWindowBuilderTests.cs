using XrmAgent.AgentFramework.Conversations;
using XrmAgent.AgentFramework.Options;
using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Tests;

public sealed class ConversationContextWindowBuilderTests
{
    [Fact]
    public void Build_SelectsAContiguousRecentSuffixWithinThe128KPromptBudget()
    {
        var builder = new ConversationContextWindowBuilder(new ConversationContextOptions
        {
            MaxPromptTokens = 128_000
        });
        var history = new[]
        {
            Message(1, 50_000),
            Message(2, 100_000),
            Message(3, 10_000),
            Message(4, 10_000)
        };

        var window = builder.Build(
            history,
            rollingSummary: "Older conversation summary",
            rollingSummaryTokenCount: 8_000,
            currentMessageTokenCount: 20_000);

        Assert.Equal(new long[] { 3, 4 }, window.Messages.Select(message => message.Sequence));
        Assert.Equal(48_000, window.PromptTokenCount);
        Assert.Equal(2, window.OmittedMessageCount);
        Assert.Equal("Older conversation summary", window.RollingSummary);
    }

    [Fact]
    public void Build_RejectsCurrentMessagesThatExceedThePromptBudget()
    {
        var builder = new ConversationContextWindowBuilder(new ConversationContextOptions
        {
            MaxPromptTokens = 128_000
        });

        var exception = Assert.Throws<InvalidOperationException>(() =>
            builder.Build(Array.Empty<ConversationMessage>(), null, 0, 128_001));

        Assert.Contains("exceeds", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildNeverSelectsPartOfATurnOrAnOrphanToolResult()
    {
        var builder = new ConversationContextWindowBuilder(new ConversationContextOptions { MaxPromptTokens = 10 });
        var time = DateTimeOffset.UtcNow;
        ConversationMessage Typed(long sequence, string turn, ConversationMessageRole role, int tokens) =>
            new(sequence, turn, role, role == ConversationMessageRole.Tool
                ? [new ConversationContentPart(ConversationContentKind.ToolResult, "ok", "call", "tool")]
                : [new ConversationContentPart(ConversationContentKind.Text, "text")], time, tokens, "tok");
        var history = new[]
        {
            Typed(0, "orphan", ConversationMessageRole.Tool, 1),
            Typed(1, "first", ConversationMessageRole.User, 2),
            Typed(2, "first", ConversationMessageRole.Assistant, 4),
            Typed(3, "second", ConversationMessageRole.User, 2),
            Typed(4, "second", ConversationMessageRole.Assistant, 2)
        };
        var window = builder.Build(history, null, 0, 2);
        Assert.Equal(new long[] { 3, 4 }, window.Messages.Select(message => message.Sequence));
        Assert.Equal(6, window.PromptTokenCount);
    }

    [Fact]
    public void BuildExcludesACompletedTurnWithAnUnresolvedToolCall()
    {
        var builder = new ConversationContextWindowBuilder(new ConversationContextOptions { MaxPromptTokens = 100 });
        var now = DateTimeOffset.UtcNow;
        var history = new[]
        {
            new ConversationMessage(0, "turn", ConversationMessageRole.User, [new ConversationContentPart(ConversationContentKind.Text, "question")], now, 1, "tok"),
            new ConversationMessage(1, "turn", ConversationMessageRole.Assistant, [new ConversationContentPart(ConversationContentKind.ToolCall, "request", "call", "tool")], now, 1, "tok")
        };
        var window = builder.Build(history, null, 0, 1);
        Assert.Empty(window.Messages);
        Assert.Equal(2, window.OmittedMessageCount);
    }

    [Fact]
    public void BuildExcludesApprovalOnlyTurnsUntilTheyCanBeReconciled()
    {
        var builder = new ConversationContextWindowBuilder(new ConversationContextOptions { MaxPromptTokens = 100 });
        var now = DateTimeOffset.UtcNow;
        var history = new[]
        {
            new ConversationMessage(0, "turn", ConversationMessageRole.User, [new ConversationContentPart(ConversationContentKind.Text, "question")],
                now, 1, "tok", approvalIds: [Guid.NewGuid()])
        };
        Assert.Empty(builder.Build(history, null, 0, 1).Messages);
    }

    [Fact]
    public void Validate_RequiresEnoughProviderCapacityForPromptAndReservedOutput()
    {
        var options = new ConversationContextOptions
        {
            MaxPromptTokens = 128_000,
            ReservedOutputTokens = 16_000,
            MaxPersistedConversationTokens = 1_000_000
        };

        options.Validate(providerContextWindowTokens: 1_000_000);

        Assert.Throws<InvalidOperationException>(() => options.Validate(providerContextWindowTokens: 143_999));
    }

    private static ConversationMessage Message(long sequence, int tokenCount) =>
        new(
            sequence,
            ConversationMessageRole.User,
            $"message-{sequence}",
            DateTimeOffset.UtcNow,
            tokenCount);
}
