using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Agents;

/// <summary>
/// Coordinates a single assistant turn without exposing provider SDK details to the API layer.
/// </summary>
/// <remarks>
/// A concrete implementation is registered by the AgentFramework composition root. It must route
/// tools and invoke them through the guarded execution pipeline rather than calling plugins directly.
/// </remarks>
public abstract class XrmAssistantService
{
    /// <summary>Runs a complete non-streaming assistant turn.</summary>
    public abstract Task<AssistantTurnResponse> RunAsync(
        AssistantTurnRequest request,
        PluginExecutionContext context,
        CancellationToken cancellationToken);

    /// <summary>Streams only application-defined safe events for an assistant turn.</summary>
    public abstract IAsyncEnumerable<AssistantStreamEvent> RunStreamingAsync(
        AssistantTurnRequest request,
        PluginExecutionContext context,
        CancellationToken cancellationToken);
}
