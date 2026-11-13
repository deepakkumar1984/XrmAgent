using System.Text.Json;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Conversations;

/// <summary>Contains the owner-bound state loaded for exactly one assistant turn.</summary>
public sealed class ConversationTurnState : IAsyncDisposable
{
    /// <summary>Creates the loaded state used by an assistant runtime.</summary>
    public ConversationTurnState(
        ConversationRecord record,
        JsonElement sessionState,
        ConversationContextWindow contextWindow,
        IConversationTurnLease lease,
        PluginExecutionContext context)
        : this(record, sessionState, contextWindow, lease, context, contextWindow.Messages) { }

    public ConversationTurnState(ConversationRecord record, JsonElement sessionState, ConversationContextWindow contextWindow,
        IConversationTurnLease lease, PluginExecutionContext context, IReadOnlyList<ConversationMessage> loadedHistory)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(contextWindow);
        ArgumentNullException.ThrowIfNull(lease);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(loadedHistory);

        Record = record;
        SessionState = sessionState.Clone();
        ContextWindow = contextWindow;
        Lease = lease;
        Context = context;
        TurnId = Guid.NewGuid().ToString("N");
        LoadedHistory = Array.AsReadOnly(loadedHistory.ToArray());
        RollingSummary = record.RollingSummary;
        SummaryFromSequence = record.SummaryFromSequence;
        SummaryThroughSequence = record.SummaryThroughSequence;
    }

    /// <summary>Gets the authorized conversation record.</summary>
    public ConversationRecord Record { get; }

    /// <summary>Gets provider-specific session state owned by the conversation.</summary>
    public JsonElement SessionState { get; }

    /// <summary>Gets the bounded transcript context for the next model request.</summary>
    public ConversationContextWindow ContextWindow { get; }

    /// <summary>Gets the exclusive lease held until the completed turn is saved or fails.</summary>
    public IConversationTurnLease Lease { get; }

    /// <summary>Gets the trusted caller and environment boundary used for the loaded turn.</summary>
    public PluginExecutionContext Context { get; }

    public string TurnId { get; }
    public IReadOnlyList<ConversationMessage> LoadedHistory { get; }
    public string? RollingSummary { get; private set; }
    public long? SummaryFromSequence { get; private set; }
    public long? SummaryThroughSequence { get; private set; }

    internal void SetSummary(string summary, long from, long through)
    {
        RollingSummary = summary;
        SummaryFromSequence = from;
        SummaryThroughSequence = through;
    }
    internal void ClearSummary()
    {
        RollingSummary = null;
        SummaryFromSequence = null;
        SummaryThroughSequence = null;
    }

    /// <summary>Releases the conversation lease.</summary>
    public ValueTask DisposeAsync() => Lease.DisposeAsync();
}
