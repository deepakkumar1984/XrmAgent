using XrmAgent.Core.Models;

namespace XrmAgent.Core.Abstractions;

/// <summary>
/// Executes one provider-backed assistant turn from application-neutral input and output contracts.
/// </summary>
/// <remarks>
/// Core deliberately does not reference an AI SDK. AgentFramework implements this contract with
/// its selected framework and injected <c>IChatClient</c>; Infrastructure constructs that client.
/// </remarks>
public interface IAssistantRuntime
{
    /// <summary>Runs a complete assistant turn.</summary>
    Task<AssistantRuntimeResult> RunAsync(
        AssistantRuntimeRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Streams only safe application events and finishes with a completed result event.</summary>
    IAsyncEnumerable<AssistantRuntimeEvent> RunStreamingAsync(
        AssistantRuntimeRequest request,
        CancellationToken cancellationToken = default);
}
