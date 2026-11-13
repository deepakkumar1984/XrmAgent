using System.Text.Json;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Tools;

/// <summary>
/// Converts selected tool metadata into callable agent functions without replacing typed schemas
/// with a generic <c>Invoke(string, string)</c> function.
/// </summary>
public sealed class AgentToolAdapter
{
    private readonly IToolExecutionPipeline _pipeline;

    /// <summary>Creates an adapter that sends every function call through the guarded pipeline.</summary>
    public AgentToolAdapter(IToolExecutionPipeline pipeline)
    {
        _pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
    }

    /// <summary>Creates a schema-preserving function for one selected tool.</summary>
    public AgentToolFunction CreateFunction(
        ToolDescriptor descriptor,
        PluginExecutionContext context,
        string conversationId)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(conversationId);

        return new AgentToolFunction(descriptor, context, conversationId, _pipeline);
    }

    /// <summary>Creates schema-preserving functions for the bounded routing selection.</summary>
    public IReadOnlyList<AgentToolFunction> CreateFunctions(
        IEnumerable<ToolDescriptor> descriptors,
        PluginExecutionContext context,
        string conversationId)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        return Array.AsReadOnly(
            descriptors.Select(descriptor => CreateFunction(descriptor, context, conversationId)).ToArray());
    }
}

/// <summary>Represents one model-visible function while retaining its original name and argument schema.</summary>
public sealed class AgentToolFunction : IAssistantTool
{
    private readonly PluginExecutionContext _context;
    private readonly string _conversationId;
    private readonly IToolExecutionPipeline _pipeline;

    internal AgentToolFunction(
        ToolDescriptor descriptor,
        PluginExecutionContext context,
        string conversationId,
        IToolExecutionPipeline pipeline)
    {
        Descriptor = descriptor;
        _context = context;
        _conversationId = conversationId;
        _pipeline = pipeline;
    }

    /// <summary>Gets the stable model-visible function name.</summary>
    public string Name => Descriptor.Name;

    /// <summary>Gets the model-visible explanation of the function.</summary>
    public string Description => Descriptor.Description;

    /// <summary>Gets the original generated JSON Schema for the typed function parameters.</summary>
    public JsonElement ArgumentSchema => Descriptor.ArgumentSchema;

    /// <summary>Gets the immutable descriptor used for guarded execution.</summary>
    public ToolDescriptor Descriptor { get; }

    /// <summary>Executes model-provided arguments only through the guarded pipeline.</summary>
    public Task<ToolExecutionRecord> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken = default) =>
        InvokeCoreAsync(arguments, null, cancellationToken);

    public Task<ToolExecutionRecord> InvokeAsync(JsonElement arguments, string providerCallId, CancellationToken cancellationToken = default)
    {
        ToolExecutionRecord.ValidateProviderCallId(providerCallId);
        return InvokeCoreAsync(arguments, providerCallId, cancellationToken);
    }

    private async Task<ToolExecutionRecord> InvokeCoreAsync(JsonElement arguments, string? providerCallId, CancellationToken cancellationToken)
    {
        var invocationId = Guid.NewGuid();
        var result = await _pipeline.ExecuteAsync(
            new ToolInvocation(invocationId, Name, arguments, _conversationId),
            _context,
            cancellationToken);
        return new ToolExecutionRecord(Name, result, invocationId, providerCallId);
    }

    /// <summary>Passes raw model arguments through bounded parsing and the same guarded pipeline.</summary>
    public Task<ToolExecutionRecord> InvokeRawAsync(ReadOnlyMemory<byte> arguments, CancellationToken cancellationToken = default) =>
        InvokeRawCoreAsync(arguments, null, cancellationToken);

    public Task<ToolExecutionRecord> InvokeRawAsync(ReadOnlyMemory<byte> arguments, string providerCallId, CancellationToken cancellationToken = default)
    {
        ToolExecutionRecord.ValidateProviderCallId(providerCallId);
        return InvokeRawCoreAsync(arguments, providerCallId, cancellationToken);
    }

    private async Task<ToolExecutionRecord> InvokeRawCoreAsync(ReadOnlyMemory<byte> arguments, string? providerCallId, CancellationToken cancellationToken)
    {
        var invocationId = Guid.NewGuid();
        var result = await _pipeline.ExecuteRawAsync(invocationId, Name, arguments, _conversationId, _context, cancellationToken);
        return new ToolExecutionRecord(Name, result, invocationId, providerCallId);
    }
}
