using System.Text.Json;
using XrmAgent.Core.Models;

namespace XrmAgent.Core.Abstractions;

/// <summary>Represents one schema-preserving, caller-bound tool callable by an assistant runtime.</summary>
/// <remarks>
/// Implementations must bind trusted context and route execution through
/// <see cref="IToolExecutionPipeline"/>. The runtime receives this Core contract instead of raw
/// descriptors so no provider adapter can bypass guarded tool execution.
/// </remarks>
public interface IAssistantTool
{
    /// <summary>Gets the immutable model-visible descriptor for the callable tool.</summary>
    ToolDescriptor Descriptor { get; }

    /// <summary>Executes model-provided arguments through the guarded pipeline.</summary>
    Task<ToolExecutionRecord> InvokeAsync(
        JsonElement arguments,
        CancellationToken cancellationToken = default);

    /// <summary>Executes with the provider's stable call ID, which is journaled before returning.</summary>
    Task<ToolExecutionRecord> InvokeAsync(JsonElement arguments, string providerCallId, CancellationToken cancellationToken = default);

    /// <summary>Accepts raw provider JSON through the same bounded, budgeted pipeline.</summary>
    Task<ToolExecutionRecord> InvokeRawAsync(
        ReadOnlyMemory<byte> arguments,
        CancellationToken cancellationToken = default);

    /// <summary>Passes raw provider arguments with their stable call ID through the same boundary.</summary>
    Task<ToolExecutionRecord> InvokeRawAsync(ReadOnlyMemory<byte> arguments, string providerCallId, CancellationToken cancellationToken = default);
}
