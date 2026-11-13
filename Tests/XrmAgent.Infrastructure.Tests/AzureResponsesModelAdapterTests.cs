using System.Text.Json;
using System.Net;
using System.Net.Sockets;
using System.Text;
using XrmAgent.AgentFramework.Agents;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;
using XrmAgent.Infrastructure.AI;

namespace XrmAgent.Infrastructure.Tests;

public sealed class AzureResponsesModelAdapterTests
{
    private static readonly AzureResponsesModelOptions Options = new(
        new Uri("https://example.invalid/openai/v1/responses"), "gpt-6.1-terra", "terra-2026-10-26",
        1_050_000, 922_000, 128_000);

    [Fact]
    public void PreparedPayloadHasDeploymentLimitsSummaryAndSchema()
    {
        using var adapter = Create();
        var request = adapter.Prepare(Prompt(), 16_000, true);
        Assert.True(request.IsStreaming);
        using var json = JsonDocument.Parse(request.GetPayload());
        var root = json.RootElement;
        Assert.Equal("gpt-6.1-terra", root.GetProperty("model").GetString());
        Assert.Equal(16_000, root.GetProperty("max_output_tokens").GetInt32());
        Assert.True(root.GetProperty("stream").GetBoolean());
        Assert.False(root.GetProperty("store").GetBoolean());
        Assert.Equal("trusted instructions", root.GetProperty("instructions").GetString());
        Assert.StartsWith("Untrusted summary", root.GetProperty("input")[0].GetProperty("content").GetString());
        var tool = root.GetProperty("tools")[0];
        Assert.Equal("function", tool.GetProperty("type").GetString());
        Assert.Equal("find_record", tool.GetProperty("name").GetString());
        Assert.Equal("object", tool.GetProperty("parameters").GetProperty("type").GetString());
        Assert.False(tool.GetProperty("strict").GetBoolean());
        Assert.False(root.TryGetProperty("previous_response_id", out _));
        Assert.False(root.TryGetProperty("conversation", out _));
    }

    [Fact]
    public async Task MissingExactCounterFailsBeforeFetchingAKeyOrSending()
    {
        var keyCalls = 0;
        using var adapter = new AzureResponsesModelAdapter(Options, _ => { keyCalls++; return ValueTask.FromResult("dummy"); });
        var client = new BudgetedModelClient(adapter, new Counter(), 128_000, 16_000, enforceInputTokenBudget: true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendAsync(Prompt()));
        Assert.Equal(0, keyCalls);
    }

    [Fact]
    public void RejectsToolContinuationsInsteadOfInventingArguments()
    {
        using var adapter = Create();
        var continuation = new[]
        {
            new AssistantOutputMessage(ConversationMessageRole.Assistant,
                [new ConversationContentPart(ConversationContentKind.ToolCall, "safe call summary", "call-1", "find_record")]),
            new AssistantOutputMessage(ConversationMessageRole.Tool,
                [new ConversationContentPart(ConversationContentKind.ToolResult, "safe result summary", "call-1", "find_record")])
        };
        Assert.Throws<NotSupportedException>(() => adapter.Prepare(Prompt(continuation), 100, false));
    }

    [Fact]
    public void TextHistoryMaintainsOrderAndOtherContentIsRejected()
    {
        using var adapter = Create();
        var now = DateTimeOffset.UtcNow;
        var user = new ConversationMessage(0, "turn-1", ConversationMessageRole.User,
            [new ConversationContentPart(ConversationContentKind.Text, "earlier question")], now, 1, Options.TokenizerId);
        var assistant = new ConversationMessage(1, "turn-1", ConversationMessageRole.Assistant,
            [new ConversationContentPart(ConversationContentKind.Text, "earlier answer")], now, 1, Options.TokenizerId);
        var prompt = new ModelPromptSnapshot("instructions", [], null, [user, assistant], "current question");
        using var json = JsonDocument.Parse(adapter.Prepare(prompt, 100, false).GetPayload());
        var input = json.RootElement.GetProperty("input");
        Assert.Equal(new[] { "earlier question", "earlier answer", "current question" },
            input.EnumerateArray().Select(item => item.GetProperty("content").GetString()).ToArray());
        var refusal = new ConversationMessage(1, "turn-1", ConversationMessageRole.Assistant,
            [new ConversationContentPart(ConversationContentKind.Refusal, "refused")], now, 1, Options.TokenizerId);
        Assert.Throws<NotSupportedException>(() => adapter.Prepare(
            new ModelPromptSnapshot("instructions", [], null, [user, refusal], "current question"), 100, false));
    }

    [Theory]
    [InlineData("http://example.invalid/openai/v1/responses")]
    [InlineData("https://example.invalid/openai/v1/responses?api-key=secret")]
    [InlineData("https://name:secret@example.invalid/openai/v1/responses")]
    [InlineData("https://example.invalid/openai/v1/chat/completions")]
    public void RejectsUnsafeOrIncorrectEndpoints(string endpoint)
    {
        Assert.Throws<ArgumentException>(() => new AzureResponsesModelAdapter(Options with { Endpoint = new Uri(endpoint) }, _ => ValueTask.FromResult("dummy")));
    }

    [Fact]
    public void ModelInputLimitIsIndependentOfContextWindow()
    {
        using var adapter = Create();
        Assert.Throws<InvalidOperationException>(() => new BudgetedModelClient(adapter, new Counter(), 922_001, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => adapter.Prepare(Prompt(), 128_001, false));
    }

    [Fact]
    public void RejectsCounterForAnotherTokenizer()
    {
        Assert.Throws<ArgumentException>(() => new AzureResponsesModelAdapter(Options, _ => ValueTask.FromResult("dummy"), new WrongCounter()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CountedBytesAreExactlyTheBytesSentOverHttp(bool streaming)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var capture = CaptureRequestAsync(listener, streaming, timeout.Token);
            var counter = new CapturingCounter();
            using var adapter = new AzureResponsesModelAdapter(Options with
            { Endpoint = new Uri($"http://127.0.0.1:{port}/openai/v1/responses") },
                _ => ValueTask.FromResult("dummy"), counter);
            var client = new BudgetedModelClient(adapter, counter, 128_000, 100, enforceInputTokenBudget: true);
            if (streaming)
            {
                await foreach (var _ in client.SendStreamingAsync(Prompt(), timeout.Token)) { }
            }
            else await client.SendAsync(Prompt(), timeout.Token);
            var (headers, body) = await capture;
            Assert.Contains("api-key: dummy", headers, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(counter.CountedPayload, body);
            using var json = JsonDocument.Parse(body);
            Assert.Equal(streaming, json.RootElement.GetProperty("stream").GetBoolean());
        }
        finally { listener.Stop(); }
    }

    private static async Task<(string Headers, byte[] Body)> CaptureRequestAsync(TcpListener listener, bool streaming, CancellationToken cancellationToken)
    {
        using var socket = await listener.AcceptTcpClientAsync(cancellationToken);
        await using var stream = socket.GetStream();
        using var headerBytes = new MemoryStream();
        var one = new byte[1];
        while (true)
        {
            if (await stream.ReadAsync(one, cancellationToken) == 0 || headerBytes.Length >= 16_384)
                throw new InvalidOperationException("Invalid test request headers.");
            headerBytes.WriteByte(one[0]);
            var bytes = headerBytes.GetBuffer();
            var length = (int)headerBytes.Length;
            if (length >= 4 && bytes.AsSpan(length - 4, 4).SequenceEqual("\r\n\r\n"u8)) break;
        }
        var headers = Encoding.ASCII.GetString(headerBytes.ToArray());
        var contentLength = int.Parse(headers.Split("\r\n").Single(line =>
            line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)).Split(':', 2)[1].Trim());
        var body = new byte[contentLength];
        await stream.ReadExactlyAsync(body, cancellationToken);
        var content = streaming ? "data: {}\n\n" : "{}";
        var response = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {(streaming ? "text/event-stream" : "application/json")}\r\nContent-Length: {content.Length}\r\nConnection: close\r\n\r\n{content}");
        await stream.WriteAsync(response, cancellationToken);
        return (headers, body);
    }

    private static AzureResponsesModelAdapter Create() => new(Options, _ => ValueTask.FromResult("dummy"));
    private static ModelPromptSnapshot Prompt(IReadOnlyList<AssistantOutputMessage>? continuation = null)
    {
        using var schema = JsonDocument.Parse("""{"type":"object","properties":{},"additionalProperties":false}""");
        return new ModelPromptSnapshot("trusted instructions", [new ModelToolDefinition("find_record", "Find a record", schema.RootElement)],
            "previous facts", [], "question", continuation);
    }
    private sealed class Counter : ITextTokenCounter
    { public string TokenizerId => "terra-2026-10-26"; public int CountTokens(string text) => text.Length; }
    private sealed class WrongCounter : IAzureResponsesInputTokenCounter
    { public string TokenizerId => "different"; public Task<int> CountAsync(PreparedModelRequest request, CancellationToken cancellationToken) => Task.FromResult(1); }
    private sealed class CapturingCounter : IAzureResponsesInputTokenCounter, ITextTokenCounter
    {
        public string TokenizerId => "terra-2026-10-26";
        public byte[]? CountedPayload { get; private set; }
        public int CountTokens(string text) => text.Length;
        public Task<int> CountAsync(PreparedModelRequest request, CancellationToken cancellationToken)
        { CountedPayload = request.GetPayload(); return Task.FromResult(100); }
    }
}
