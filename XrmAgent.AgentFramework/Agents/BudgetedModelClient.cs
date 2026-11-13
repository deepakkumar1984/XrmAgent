using System.Runtime.CompilerServices;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Agents;

/// <summary>Prepares a bounded provider request, optionally checking its complete input token count.</summary>
public sealed class BudgetedModelClient
{
    private readonly IProviderModelAdapter _adapter;
    private readonly string _tokenizerId;
    private readonly int _maxPromptTokens;
    private readonly int _outputTokens;
    private readonly int _maxRequestBytes;
    private readonly int _maxResponseBytes;
    private readonly bool _enforceInputTokenBudget;

    public BudgetedModelClient(IProviderModelAdapter adapter, ITextTokenCounter? tokenCounter,
        int maxPromptTokens, int reservedOutputTokens, int maxRequestBytes = PreparedModelRequest.AbsoluteMaxBytes,
        int maxResponseBytes = PreparedModelRequest.AbsoluteMaxBytes, bool enforceInputTokenBudget = false)
    {
        _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));
        if (enforceInputTokenBudget) ArgumentNullException.ThrowIfNull(tokenCounter);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPromptTokens);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(reservedOutputTokens);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxRequestBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxResponseBytes);
        if (maxRequestBytes > PreparedModelRequest.AbsoluteMaxBytes) throw new ArgumentOutOfRangeException(nameof(maxRequestBytes));
        if (string.IsNullOrWhiteSpace(adapter.TokenizerId) ||
            (enforceInputTokenBudget && !string.Equals(adapter.TokenizerId, tokenCounter!.TokenizerId, StringComparison.Ordinal)) ||
            adapter.ContextWindowTokens <= 0 || adapter.MaximumInputTokens < maxPromptTokens || !adapter.SupportsOutputLimit || adapter.MaximumOutputTokens < reservedOutputTokens ||
            (long)maxPromptTokens + reservedOutputTokens > adapter.ContextWindowTokens)
            throw new InvalidOperationException("The provider does not support the configured tokenizer and token budgets.");
        _tokenizerId = adapter.TokenizerId;
        _enforceInputTokenBudget = enforceInputTokenBudget;
        _maxPromptTokens = maxPromptTokens;
        _outputTokens = reservedOutputTokens;
        _maxRequestBytes = maxRequestBytes;
        _maxResponseBytes = maxResponseBytes;
    }

    public async Task<ReadOnlyMemory<byte>> SendAsync(ModelPromptSnapshot prompt, CancellationToken cancellationToken = default)
    {
        var request = await PrepareAndCheckAsync(prompt, false, cancellationToken);
        var response = await _adapter.SendAsync(request, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (response.Length > _maxResponseBytes) throw new InvalidOperationException("Provider response exceeds the byte limit.");
        return response;
    }

    public async IAsyncEnumerable<ReadOnlyMemory<byte>> SendStreamingAsync(ModelPromptSnapshot prompt,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var request = await PrepareAndCheckAsync(prompt, true, cancellationToken);
        long total = 0;
        await foreach (var chunk in _adapter.SendStreamingAsync(request, cancellationToken).WithCancellation(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            total += chunk.Length;
            if (total > _maxResponseBytes) throw new InvalidOperationException("Provider response exceeds the byte limit.");
            yield return chunk;
        }
    }

    private async Task<PreparedModelRequest> PrepareAndCheckAsync(ModelPromptSnapshot prompt, bool streaming, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.Equals(_adapter.TokenizerId, _tokenizerId, StringComparison.Ordinal) ||
            !_adapter.SupportsOutputLimit || _adapter.MaximumOutputTokens < _outputTokens || _adapter.MaximumInputTokens < _maxPromptTokens ||
            (long)_maxPromptTokens + _outputTokens > _adapter.ContextWindowTokens)
            throw new InvalidOperationException("Provider capabilities changed during the turn.");
        var request = _adapter.Prepare(prompt, _outputTokens, streaming) ?? throw new InvalidOperationException("The provider returned no prepared request.");
        if (request.UsesOpaqueHistory || request.IsStreaming != streaming || request.MaximumOutputTokens != _outputTokens || request.ByteLength > _maxRequestBytes)
            throw new InvalidOperationException("The provider request violates the conversation or output limits.");
        if (!_enforceInputTokenBudget) return request;
        var inputTokens = await _adapter.CountInputTokensAsync(request, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.Equals(_adapter.TokenizerId, _tokenizerId, StringComparison.Ordinal) ||
            !_adapter.SupportsOutputLimit || _adapter.MaximumOutputTokens < _outputTokens || _adapter.MaximumInputTokens < _maxPromptTokens ||
            (long)_maxPromptTokens + _outputTokens > _adapter.ContextWindowTokens)
            throw new InvalidOperationException("Provider capabilities changed during token counting.");
        if (inputTokens <= 0 || inputTokens > _maxPromptTokens || inputTokens > _adapter.MaximumInputTokens ||
            (long)inputTokens + request.MaximumOutputTokens > _adapter.ContextWindowTokens)
            throw new InvalidOperationException("The complete provider request exceeds its prompt budget.");
        return request;
    }
}
