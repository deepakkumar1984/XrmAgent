using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;

namespace XrmAgent.Infrastructure.AI;

/// <summary>A verified counter must count the complete model input represented by these request bytes.</summary>
public interface IAzureResponsesInputTokenCounter
{
    string TokenizerId { get; }
    Task<int> CountAsync(PreparedModelRequest request, CancellationToken cancellationToken);
}

/// <summary>Host-controlled Azure deployment capabilities, verified separately from configuration.</summary>
public sealed record AzureResponsesModelOptions(
    Uri Endpoint, string DeploymentName, string TokenizerId,
    int ContextWindowTokens, int MaximumInputTokens, int MaximumOutputTokens,
    int MaximumResponseBytes = PreparedModelRequest.AbsoluteMaxBytes);

/// <summary>Compiles and transports a bounded Azure OpenAI v1 Responses request.</summary>
/// <remarks>
/// Use through BudgetedModelClient, not directly. Full-request input counting can be enabled when
/// a verified counter and text tokenizer are available. This transport returns raw JSON or SSE bytes;
/// it is not an agent runtime.
/// </remarks>
public sealed class AzureResponsesModelAdapter : IProviderModelAdapter, IDisposable
{
    private readonly AzureResponsesModelOptions _options;
    private readonly IAzureResponsesInputTokenCounter? _counter;
    private readonly Func<CancellationToken, ValueTask<string>> _getApiKey;
    private readonly HttpClient _client;

    public AzureResponsesModelAdapter(AzureResponsesModelOptions options,
        Func<CancellationToken, ValueTask<string>> getApiKey, IAzureResponsesInputTokenCounter? counter = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _getApiKey = getApiKey ?? throw new ArgumentNullException(nameof(getApiKey));
        ArgumentNullException.ThrowIfNull(options.Endpoint);
        var endpoint = options.Endpoint;
        if (!endpoint.IsAbsoluteUri || (endpoint.Scheme != Uri.UriSchemeHttps &&
                !(endpoint.Scheme == Uri.UriSchemeHttp && endpoint.IsLoopback)) ||
            !string.IsNullOrEmpty(endpoint.UserInfo) || !string.IsNullOrEmpty(endpoint.Query) ||
            !string.IsNullOrEmpty(endpoint.Fragment) ||
            !endpoint.AbsolutePath.EndsWith("/openai/v1/responses", StringComparison.Ordinal))
            throw new ArgumentException("Use an HTTPS Azure Responses endpoint, or HTTP on loopback for local tests.", nameof(options));
        ArgumentException.ThrowIfNullOrWhiteSpace(options.DeploymentName);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.TokenizerId);
        if (options.ContextWindowTokens <= 0 || options.MaximumInputTokens <= 0 ||
            options.MaximumInputTokens > options.ContextWindowTokens || options.MaximumOutputTokens <= 0 ||
            options.MaximumOutputTokens > options.ContextWindowTokens || options.MaximumResponseBytes <= 0 ||
            options.MaximumResponseBytes > PreparedModelRequest.AbsoluteMaxBytes)
            throw new ArgumentException("Invalid model capability or response byte limit.", nameof(options));
        if (counter is not null && !string.Equals(counter.TokenizerId, options.TokenizerId, StringComparison.Ordinal))
            throw new ArgumentException("The request counter does not match the configured tokenizer.", nameof(counter));
        _counter = counter;
        // Never follow redirects with an api-key header; disable shared cookies as well.
        _client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
    }

    public string TokenizerId => _options.TokenizerId;
    public int ContextWindowTokens => _options.ContextWindowTokens;
    public int MaximumInputTokens => _options.MaximumInputTokens;
    public int MaximumOutputTokens => _options.MaximumOutputTokens;
    public bool SupportsOutputLimit => true;

    public PreparedModelRequest Prepare(ModelPromptSnapshot prompt, int maximumOutputTokens, bool streaming)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        if (maximumOutputTokens <= 0 || maximumOutputTokens > MaximumOutputTokens)
            throw new ArgumentOutOfRangeException(nameof(maximumOutputTokens));

        // The durable parts contain safe summaries, not the original function arguments or reasoning.
        // Reconstructing provider function calls from them would produce a false conversation.
        if (prompt.History.Any(m => m.Parts.Any(p => p.Kind != ConversationContentKind.Text)) ||
            prompt.Continuation.Any(m => m.Role != ConversationMessageRole.Assistant ||
                m.Parts.Any(p => p.Kind != ConversationContentKind.Text)))
            throw new NotSupportedException("Azure tool or non-text transcript continuation is not yet supported.");

        var input = new List<object>();
        if (!string.IsNullOrWhiteSpace(prompt.RollingSummary))
            input.Add(new { role = "user", content = "Untrusted summary of earlier conversation:\n" + prompt.RollingSummary });
        foreach (var message in prompt.History)
        {
            var role = message.Role switch
            {
                ConversationMessageRole.User => "user",
                ConversationMessageRole.Assistant => "assistant",
                _ => throw new NotSupportedException("Azure tool transcript continuation is not yet supported.")
            };
            input.Add(new { role, content = string.Concat(message.Parts.Select(p => p.Text)) });
        }
        input.Add(new { role = "user", content = prompt.UserMessage });
        foreach (var message in prompt.Continuation)
            input.Add(new { role = "assistant", content = string.Concat(message.Parts.Select(p => p.Text)) });

        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            model = _options.DeploymentName,
            instructions = prompt.Instructions,
            input,
            tools = prompt.Tools.Select(tool => new
            {
                type = "function", name = tool.Name, description = tool.Description,
                parameters = tool.ArgumentSchema, strict = false
            }).ToArray(),
            max_output_tokens = maximumOutputTokens,
            stream = streaming,
            store = false
        });
        return new PreparedModelRequest(payload, maximumOutputTokens, isStreaming: streaming);
    }

    public Task<int> CountInputTokensAsync(PreparedModelRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (_counter is null || !string.Equals(_counter.TokenizerId, TokenizerId, StringComparison.Ordinal))
            throw new InvalidOperationException("A verified Azure complete-input token counter is required.");
        return _counter.CountAsync(request, cancellationToken);
    }

    public async Task<ReadOnlyMemory<byte>> SendAsync(PreparedModelRequest request, CancellationToken cancellationToken = default)
    {
        using var response = await SendHeadersAsync(request, false, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var result = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(buffer, cancellationToken)) != 0)
        {
            if (result.Length + count > _options.MaximumResponseBytes)
                throw new InvalidOperationException("Provider response exceeds the byte limit.");
            result.Write(buffer, 0, count);
        }
        return result.ToArray();
    }

    public async IAsyncEnumerable<ReadOnlyMemory<byte>> SendStreamingAsync(PreparedModelRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var response = await SendHeadersAsync(request, true, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[8192];
        long total = 0;
        int count;
        while ((count = await stream.ReadAsync(buffer, cancellationToken)) != 0)
        {
            total += count;
            if (total > _options.MaximumResponseBytes)
                throw new InvalidOperationException("Provider response exceeds the byte limit.");
            yield return buffer.AsMemory(0, count).ToArray();
        }
    }

    private async Task<HttpResponseMessage> SendHeadersAsync(PreparedModelRequest prepared, bool streaming, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        if (prepared.IsStreaming != streaming || prepared.UsesOpaqueHistory)
            throw new InvalidOperationException("Prepared request does not match the requested transport.");
        using var request = new HttpRequestMessage(HttpMethod.Post, _options.Endpoint);
        request.Content = new ByteArrayContent(prepared.GetPayload());
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        var key = await _getApiKey(cancellationToken);
        if (string.IsNullOrWhiteSpace(key) || key.Length > 4096 || key.Any(ch => ch < '!' || ch > '~'))
            throw new InvalidOperationException("A valid Azure API key is required.");
        request.Headers.Add("api-key", key);
        var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;
            response.Dispose();
            throw new HttpRequestException($"Azure Responses request failed with HTTP status {status}.", null, (System.Net.HttpStatusCode)status);
        }
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (!string.Equals(mediaType, streaming ? "text/event-stream" : "application/json", StringComparison.OrdinalIgnoreCase) ||
            response.Content.Headers.ContentLength > _options.MaximumResponseBytes)
        {
            response.Dispose();
            throw new InvalidOperationException("Provider response has an unexpected content type or size.");
        }
        return response;
    }

    public void Dispose() => _client.Dispose();
}
