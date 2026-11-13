using System.Text.Json;
using XrmAgent.Core.Abstractions;

namespace XrmAgent.Core.Models;

/// <summary>Contains the application-neutral, caller-bound inputs for one provider-backed turn.</summary>
public sealed class AssistantRuntimeRequest
{
    /// <summary>Creates an immutable request for an assistant runtime.</summary>
    public AssistantRuntimeRequest(
        string instructions,
        IReadOnlyList<IAssistantTool> tools,
        string conversationId,
        JsonElement sessionState,
        string? rollingSummary,
        IReadOnlyList<ConversationMessage> history,
        string userMessage,
        PluginExecutionContext context,
        TimeSpan maximumTurnDuration,
        int maxPromptTokens = 128000,
        int reservedOutputTokens = 16000)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instructions);
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentException.ThrowIfNullOrWhiteSpace(conversationId);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentException.ThrowIfNullOrWhiteSpace(userMessage);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumTurnDuration.Ticks);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPromptTokens);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(reservedOutputTokens);

        Instructions = instructions;
        Tools = Array.AsReadOnly(tools.ToArray());
        ConversationId = conversationId;
        SessionState = sessionState.Clone();
        RollingSummary = rollingSummary;
        History = Array.AsReadOnly(history.ToArray());
        UserMessage = userMessage;
        Context = context;
        MaximumTurnDuration = maximumTurnDuration;
        MaxPromptTokens = maxPromptTokens;
        ReservedOutputTokens = reservedOutputTokens;
    }

    /// <summary>Gets the minimal trusted instructions for this run.</summary>
    public string Instructions { get; }

    /// <summary>Gets the bounded, schema-preserving guarded tool functions selected for this run.</summary>
    public IReadOnlyList<IAssistantTool> Tools { get; }

    /// <summary>Gets the owner-bound conversation identifier.</summary>
    public string ConversationId { get; }

    /// <summary>Gets the provider session state restored from the authorized conversation.</summary>
    public JsonElement SessionState { get; }

    /// <summary>Gets a bounded summary of history omitted from the active model context.</summary>
    public string? RollingSummary { get; }

    /// <summary>Gets the contiguous history suffix that fits within the active context window.</summary>
    public IReadOnlyList<ConversationMessage> History { get; }

    /// <summary>Gets the current caller message.</summary>
    public string UserMessage { get; }

    /// <summary>Gets the trusted caller and environment context.</summary>
    public PluginExecutionContext Context { get; }

    /// <summary>Gets the maximum runtime duration enforced by the host.</summary>
    public TimeSpan MaximumTurnDuration { get; }

    /// <summary>The configured prompt token budget, applied when full-request input counting is enabled.</summary>
    public int MaxPromptTokens { get; }
    /// <summary>The adapter must enforce this output cap using the selected provider.</summary>
    public int ReservedOutputTokens { get; }
    /// <summary>The transcript is authoritative; session state must not add a second implicit history.</summary>
    public bool TranscriptIsAuthoritative => true;
}
