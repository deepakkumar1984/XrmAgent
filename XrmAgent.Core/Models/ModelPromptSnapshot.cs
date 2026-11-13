using System.Text.Json;

namespace XrmAgent.Core.Models;

/// <summary>Only the public function information a provider needs to construct its request.</summary>
public sealed class ModelToolDefinition
{
    public ModelToolDefinition(string name, string description, JsonElement argumentSchema)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ToolSchema.ValidateDefinition(argumentSchema);
        Name = name;
        Description = description;
        ArgumentSchema = argumentSchema.Clone();
    }
    public string Name { get; }
    public string Description { get; }
    public JsonElement ArgumentSchema { get; }
}

/// <summary>Transcript-authoritative input for one provider request, including the current tool loop.</summary>
/// <remarks>Contains no execution context, credential, internal policy, or opaque session state.</remarks>
public sealed class ModelPromptSnapshot
{
    public ModelPromptSnapshot(string instructions, IReadOnlyList<ModelToolDefinition> tools,
        string? rollingSummary, IReadOnlyList<ConversationMessage> history, string userMessage,
        IReadOnlyList<AssistantOutputMessage>? continuation = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instructions);
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentException.ThrowIfNullOrWhiteSpace(userMessage);
        var toolsCopy = tools.ToArray();
        var historyCopy = history.ToArray();
        var continuationCopy = (continuation ?? Array.Empty<AssistantOutputMessage>()).ToArray();
        if (toolsCopy.Any(t => t is null) || historyCopy.Any(m => m is null) || continuationCopy.Any(m => m is null) ||
            toolsCopy.Select(t => t.Name).Distinct(StringComparer.Ordinal).Count() != toolsCopy.Length ||
            continuationCopy.Select(m => m.MessageId).Distinct(StringComparer.Ordinal).Count() != continuationCopy.Length)
            throw new ArgumentException("Model prompt contains duplicate or missing entries.");
        ValidateHistory(historyCopy);
        ValidateContinuation(continuationCopy, toolsCopy.Select(tool => tool.Name).ToHashSet(StringComparer.Ordinal));
        Instructions = instructions;
        Tools = Array.AsReadOnly(toolsCopy);
        RollingSummary = rollingSummary;
        History = Array.AsReadOnly(historyCopy);
        UserMessage = userMessage;
        Continuation = Array.AsReadOnly(continuationCopy);
    }

    public string Instructions { get; }
    public IReadOnlyList<ModelToolDefinition> Tools { get; }
    public string? RollingSummary { get; }
    public IReadOnlyList<ConversationMessage> History { get; }
    public string UserMessage { get; }
    public IReadOnlyList<AssistantOutputMessage> Continuation { get; }

    public static ModelPromptSnapshot FromRuntimeRequest(AssistantRuntimeRequest request,
        IReadOnlyList<AssistantOutputMessage>? continuation = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new ModelPromptSnapshot(request.Instructions,
            request.Tools.Select(tool => new ModelToolDefinition(tool.Descriptor.Name, tool.Descriptor.Description,
                tool.Descriptor.ArgumentSchema)).ToArray(), request.RollingSummary, request.History, request.UserMessage, continuation);
    }

    private static void ValidateHistory(IReadOnlyList<ConversationMessage> history)
    {
        string? turn = null;
        var seenTurns = new HashSet<string>(StringComparer.Ordinal);
        var calls = new Dictionary<string, string>(StringComparer.Ordinal);
        var results = new HashSet<string>(StringComparer.Ordinal);
        long previous = -1;
        foreach (var message in history)
        {
            if (message.Sequence <= previous || message.TurnStatus != ConversationTurnStatus.Completed || string.IsNullOrWhiteSpace(message.TurnId))
                throw new ArgumentException("Model history must contain ordered, completed typed turns.");
            if (message.Role == ConversationMessageRole.Tool && message.Parts.Any(part => part.Kind != ConversationContentKind.ToolResult))
                throw new ArgumentException("Model history contains an untyped tool result.");
            previous = message.Sequence;
            if (message.Role == ConversationMessageRole.User)
            {
                if (message.ApprovalIds.Count > 0) throw new ArgumentException("Model history contains an unresolved approval.");
                if (calls.Count != results.Count || !seenTurns.Add(message.TurnId))
                    throw new ArgumentException("Model history contains an incomplete or repeated turn.");
                turn = message.TurnId;
                calls.Clear();
                results.Clear();
            }
            else if (turn != message.TurnId) throw new ArgumentException("Model history starts inside a turn.");
            foreach (var part in message.Parts)
            {
                if (part.Kind == ConversationContentKind.ToolCall && !calls.TryAdd(part.CallId!, part.ToolName!))
                    throw new ArgumentException("Repeated tool call in model history.");
                if (part.Kind == ConversationContentKind.ToolResult &&
                    (!calls.TryGetValue(part.CallId!, out var name) || name != part.ToolName || !results.Add(part.CallId!)))
                    throw new ArgumentException("Unmatched tool result in model history.");
            }
        }
        if (calls.Count != results.Count) throw new ArgumentException("Model history contains an unresolved tool call.");
    }

    private static void ValidateContinuation(IReadOnlyList<AssistantOutputMessage> messages, HashSet<string> selectedTools)
    {
        var calls = new Dictionary<string, string>(StringComparer.Ordinal);
        var results = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in messages.SelectMany(message => message.Parts))
        {
            if (part.Kind == ConversationContentKind.ToolCall &&
                (!selectedTools.Contains(part.ToolName!) || !calls.TryAdd(part.CallId!, part.ToolName!)))
                throw new ArgumentException("Unknown or repeated tool call in model continuation.");
            if (part.Kind == ConversationContentKind.ToolResult &&
                (!calls.TryGetValue(part.CallId!, out var name) || name != part.ToolName || !results.Add(part.CallId!)))
                throw new ArgumentException("Unmatched tool result in model continuation.");
        }
        if (calls.Count != results.Count) throw new ArgumentException("A model request cannot contain an unresolved tool call.");
    }
}
