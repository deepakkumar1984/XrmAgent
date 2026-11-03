using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Agents;

/// <summary>Application-facing entry point for normal and streaming assistant turns.</summary>
public interface IAssistantService
{
    Task<AssistantTurnResponse> RunAsync(AssistantTurnRequest request, PluginExecutionContext context, CancellationToken cancellationToken);
    IAsyncEnumerable<AssistantStreamEvent> RunStreamingAsync(AssistantTurnRequest request, PluginExecutionContext context, CancellationToken cancellationToken);
}
