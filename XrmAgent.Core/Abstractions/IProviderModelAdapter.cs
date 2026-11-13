using XrmAgent.Core.Models;

namespace XrmAgent.Core.Abstractions;

/// <summary>A provider-specific compiler, optional exact token counter, and transport for a single request.</summary>
/// <remarks>
/// Implementations must encode only the supplied snapshot, bind the requested output cap in the
/// actual payload, count the provider's complete framed input when counting is enabled, and send the supplied prepared bytes
/// unchanged. Preparation must be local and bounded; asynchronous counting and transport must honor
/// cancellation. These trusted adapter responsibilities require provider integration tests.
/// </remarks>
public interface IProviderModelAdapter
{
    string TokenizerId { get; }
    int ContextWindowTokens { get; }
    int MaximumInputTokens { get; }
    int MaximumOutputTokens { get; }
    bool SupportsOutputLimit { get; }
    PreparedModelRequest Prepare(ModelPromptSnapshot prompt, int maximumOutputTokens, bool streaming);
    Task<int> CountInputTokensAsync(PreparedModelRequest request, CancellationToken cancellationToken = default);
    Task<ReadOnlyMemory<byte>> SendAsync(PreparedModelRequest request, CancellationToken cancellationToken = default);
    IAsyncEnumerable<ReadOnlyMemory<byte>> SendStreamingAsync(PreparedModelRequest request, CancellationToken cancellationToken = default);
}
