namespace XrmAgent.Api.Contracts;

/// <summary>Represents untrusted input for a chat turn.</summary>
public sealed class ChatRequest
{
    /// <summary>Gets or sets the user message to send to the assistant.</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>Gets or sets the optional owner-bound conversation to continue.</summary>
    public string? ConversationId { get; init; }

    /// <summary>Gets or sets the environment the caller wants to use.</summary>
    public string EnvironmentId { get; init; } = string.Empty;

    /// <summary>Gets or sets untrusted plugin preferences; they never grant permissions.</summary>
    public IReadOnlyList<string> PluginHints { get; init; } = Array.Empty<string>();
}
