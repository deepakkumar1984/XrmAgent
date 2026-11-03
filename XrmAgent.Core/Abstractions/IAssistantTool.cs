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

    /// <summary>Accepts raw provider JSON through the same bounded, budgeted pipeline.</summary>
    Task<ToolExecutionRecord> InvokeRawAsync(
        ReadOnlyMemory<byte> arguments,
        CancellationToken cancellationToken = default);
}
