namespace XrmAgent.AgentFramework.Agents;

/// <summary>Contains API-neutral input for one assistant turn.</summary>
public sealed class AssistantTurnRequest
{
    /// <summary>Creates a request after the API has validated message size and environment access.</summary>
    public AssistantTurnRequest(
        string message,
        string? conversationId,
        string environmentId,
        IReadOnlyList<string>? pluginHints = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(environmentId);

        Message = message;
        ConversationId = conversationId;
        EnvironmentId = environmentId;
        PluginHints = Array.AsReadOnly((pluginHints ?? Array.Empty<string>()).ToArray());
    }

    /// <summary>Gets the caller's message.</summary>
    public string Message { get; }

    /// <summary>Gets the optional owner-bound conversation identifier.</summary>
    public string? ConversationId { get; }

    /// <summary>Gets the already-authorized environment identifier.</summary>
    public string EnvironmentId { get; }

    /// <summary>Gets untrusted routing preferences, never authorization grants.</summary>
    public IReadOnlyList<string> PluginHints { get; }
}
