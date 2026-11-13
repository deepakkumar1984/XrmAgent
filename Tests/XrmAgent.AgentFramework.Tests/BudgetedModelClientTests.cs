using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using XrmAgent.AgentFramework.Agents;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Tests;

public sealed class BudgetedModelClientTests
{
    [Fact]
    public async Task EachRequestRechecksTheExactPreparedInputIncludingToolResults()
    {
        var adapter = new FakeAdapter();
        var initial = Prompt();
        var boundary = await adapter.CountInputTokensAsync(adapter.Prepare(initial, 10, false));
        var client = new BudgetedModelClient(adapter, new Counter(), boundary, 10, enforceInputTokenBudget: true);
        await client.SendAsync(initial);
        Assert.Equal(1, adapter.SendCount);
        Assert.Equal(boundary, adapter.LastSent!.Length);

        var continuation = new[]
        {
            new AssistantOutputMessage(ConversationMessageRole.Assistant, [new ConversationContentPart(ConversationContentKind.ToolCall, "request", "call", "tool")]),
            new AssistantOutputMessage(ConversationMessageRole.Tool, [new ConversationContentPart(ConversationContentKind.ToolResult, new string('x', 100), "call", "tool")])
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendAsync(Prompt(continuation)));
        Assert.Equal(1, adapter.SendCount);
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in client.SendStreamingAsync(Prompt(continuation))) { }
        });
        Assert.Equal(0, adapter.StreamCount);
    }

    [Fact]
    public async Task StreamingUsesTheCheckedImmutableBytesAndEnforcesOutputReservation()
    {
        var adapter = new FakeAdapter();
        var client = new BudgetedModelClient(adapter, new Counter(), 2048, 20, enforceInputTokenBudget: true);
        var chunks = new List<string>();
        await foreach (var chunk in client.SendStreamingAsync(Prompt())) chunks.Add(Encoding.UTF8.GetString(chunk.Span));
        Assert.Equal(new[] { "ok" }, chunks);
        Assert.Equal(1, adapter.StreamCount);
        using var sent = JsonDocument.Parse(adapter.LastSent!);
        Assert.Equal(20, sent.RootElement.GetProperty("outputLimit").GetInt32());
        Assert.True(sent.RootElement.GetProperty("stream").GetBoolean());
        Assert.Contains("instructions", sent.RootElement.GetProperty("instructions").GetString());

        var original = Encoding.UTF8.GetBytes("hello");
        var frame = new PreparedModelRequest(original, 20);
        original[0] = (byte)'X';
        var copy = frame.GetPayload();
        copy[1] = (byte)'X';
        Assert.Equal("hello", Encoding.UTF8.GetString(frame.GetPayload()));
    }

    [Theory]
    [InlineData("no-output-limit")]
    [InlineData("wrong-tokenizer")]
    [InlineData("capacity")]
    [InlineData("max-output")]
    [InlineData("max-input")]
    public void InvalidProviderCapabilitiesAreRejected(string kind)
    {
        var adapter = new FakeAdapter
        {
            SupportsOutputLimit = kind != "no-output-limit",
            TokenizerId = kind == "wrong-tokenizer" ? "other" : "fake-v1",
            ContextWindowTokens = kind == "capacity" ? 100 : 4096,
            MaximumOutputTokens = kind == "max-output" ? 19 : 4096,
            MaximumInputTokens = kind == "max-input" ? 99 : 4096
        };
        Assert.Throws<InvalidOperationException>(() => new BudgetedModelClient(adapter, new Counter(), 100, 20, enforceInputTokenBudget: true));
    }

    [Fact]
    public async Task OpaqueHistoryAndChangedOutputLimitsAreRejectedBeforeSending()
    {
        var adapter = new FakeAdapter { Opaque = true };
        var client = new BudgetedModelClient(adapter, new Counter(), 2048, 20, enforceInputTokenBudget: true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendAsync(Prompt()));
        adapter.Opaque = false;
        adapter.WrongOutput = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendAsync(Prompt()));
        Assert.Equal(0, adapter.SendCount);
    }

    [Fact]
    public async Task ResponsesAreBoundedForNormalAndStreamingCalls()
    {
        var adapter = new FakeAdapter { Response = "too long" };
        var client = new BudgetedModelClient(adapter, new Counter(), 2048, 20, maxResponseBytes: 2, enforceInputTokenBudget: true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendAsync(Prompt()));
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        { await foreach (var _ in client.SendStreamingAsync(Prompt())) { } });
    }

    [Fact]
    public async Task CancellationDuringRemoteTokenCountingStopsTheRequest()
    {
        var adapter = new FakeAdapter { WaitDuringCount = true };
        var client = new BudgetedModelClient(adapter, new Counter(), 2048, 20, enforceInputTokenBudget: true);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SendAsync(Prompt(), timeout.Token));
        Assert.Equal(0, adapter.SendCount);
    }

    [Fact]
    public async Task DefaultModeSkipsTokenCountingForNormalAndStreamingRequests()
    {
        var adapter = new FakeAdapter { FailOnCount = true };
        var client = new BudgetedModelClient(adapter, null, 2048, 20);
        await client.SendAsync(Prompt());
        await foreach (var _ in client.SendStreamingAsync(Prompt())) { }
        Assert.Equal(1, adapter.SendCount);
        Assert.Equal(1, adapter.StreamCount);
        using var sent = JsonDocument.Parse(adapter.LastSent!);
        Assert.Equal(20, sent.RootElement.GetProperty("outputLimit").GetInt32());
    }

    [Fact]
    public async Task DefaultModeStillRejectsWrongOutputCapsAndOversizedRequests()
    {
        var adapter = new FakeAdapter { WrongOutput = true };
        var client = new BudgetedModelClient(adapter, null, 2048, 20);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendAsync(Prompt()));
        adapter.WrongOutput = false;
        client = new BudgetedModelClient(adapter, null, 2048, 20, maxRequestBytes: 1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendAsync(Prompt()));
        Assert.Equal(0, adapter.SendCount);
    }

    [Fact]
    public void EnablingTheBudgetRequiresATokenCounter()
    {
        Assert.Throws<ArgumentNullException>(() => new BudgetedModelClient(new FakeAdapter(), null, 2048, 20,
            enforceInputTokenBudget: true));
    }

    [Fact]
    public void ContinuationsRequireMatchedCallsAndResults()
    {
        var call = new AssistantOutputMessage(ConversationMessageRole.Assistant,
            [new ConversationContentPart(ConversationContentKind.ToolCall, "request", "call", "tool")]);
        Assert.Throws<ArgumentException>(() => Prompt([call]));
    }

    [Fact]
    public void ModelPromptCannotIncludeOrphanHistoryOrUnselectedToolCalls()
    {
        var now = DateTimeOffset.UtcNow;
        var orphan = new ConversationMessage(0, "old", ConversationMessageRole.Assistant,
            [new ConversationContentPart(ConversationContentKind.Text, "orphan")], now, 1, "fake-v1");
        Assert.Throws<ArgumentException>(() => new ModelPromptSnapshot("instructions", [], null, [orphan], "question"));
        var unexpected = new[]
        {
            new AssistantOutputMessage(ConversationMessageRole.Assistant, [new ConversationContentPart(ConversationContentKind.ToolCall, "request", "call", "other")]),
            new AssistantOutputMessage(ConversationMessageRole.Tool, [new ConversationContentPart(ConversationContentKind.ToolResult, "ok", "call", "other")])
        };
        Assert.Throws<ArgumentException>(() => Prompt(unexpected));
    }

    private static ModelPromptSnapshot Prompt(IReadOnlyList<AssistantOutputMessage>? continuation = null)
    {
        using var schema = JsonDocument.Parse("""{"type":"object","properties":{},"additionalProperties":false}""");
        return new ModelPromptSnapshot("instructions", [new ModelToolDefinition("tool", "test description", schema.RootElement)],
            "untrusted summary", [], "question", continuation);
    }

    private sealed class Counter : ITextTokenCounter
    {
        public string TokenizerId => "fake-v1";
        public int CountTokens(string text) => Encoding.UTF8.GetByteCount(text);
    }

    // Fake byte-per-token protocol proves the gate; it is not a real provider tokenizer.
    private sealed class FakeAdapter : IProviderModelAdapter
    {
        public string TokenizerId { get; set; } = "fake-v1";
        public int ContextWindowTokens { get; set; } = 4096;
        public int MaximumInputTokens { get; set; } = 4096;
        public int MaximumOutputTokens { get; set; } = 4096;
        public bool SupportsOutputLimit { get; set; } = true;
        public bool Opaque { get; set; }
        public bool WrongOutput { get; set; }
        public int SendCount { get; private set; }
        public int StreamCount { get; private set; }
        public byte[]? LastSent { get; private set; }
        public string Response { get; set; } = "ok";
        public bool WaitDuringCount { get; set; }
        public bool FailOnCount { get; set; }
        public PreparedModelRequest Prepare(ModelPromptSnapshot prompt, int maximumOutputTokens, bool streaming)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new
            {
                instructions = prompt.Instructions,
                tools = prompt.Tools.Select(tool => new { tool.Name, tool.Description, tool.ArgumentSchema }),
                summary = prompt.RollingSummary,
                history = prompt.History.Select(message => message.Parts),
                user = prompt.UserMessage,
                continuation = prompt.Continuation.Select(message => message.Parts),
                outputLimit = maximumOutputTokens,
                stream = streaming
            });
            return new PreparedModelRequest(bytes, WrongOutput ? maximumOutputTokens + 1 : maximumOutputTokens, Opaque, streaming);
        }
        public async Task<int> CountInputTokensAsync(PreparedModelRequest request, CancellationToken cancellationToken = default)
        {
            if (FailOnCount) throw new InvalidOperationException("Token counting should have been skipped.");
            if (WaitDuringCount) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return request.ByteLength;
        }
        public Task<ReadOnlyMemory<byte>> SendAsync(PreparedModelRequest request, CancellationToken cancellationToken = default)
        { SendCount++; LastSent = request.GetPayload(); return Task.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(Response)); }
        public async IAsyncEnumerable<ReadOnlyMemory<byte>> SendStreamingAsync(PreparedModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        { StreamCount++; LastSent = request.GetPayload(); await Task.Yield(); yield return Encoding.UTF8.GetBytes(Response); }
    }
}
