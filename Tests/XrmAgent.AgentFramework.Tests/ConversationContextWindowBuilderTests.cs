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
