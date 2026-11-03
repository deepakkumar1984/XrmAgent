using XrmAgent.AgentFramework.Agents;
using XrmAgent.AgentFramework.Options;
using XrmAgent.AgentFramework.Tools;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Tests;

public sealed class AgentFactoryRoutingTests
{
    [Fact]
    public async Task CreateAsync_AsksForClarificationWhenRoutingHasNoSafeFallbackTools()
    {
        var factory = new AgentFactory(new EmptyRegistry(), new AgentToolAdapter(new UnusedPipeline()), new AgentOptions());
        var configuration = await factory.CreateAsync(
            new ToolSelection([], usedFallback: true),
            new PluginExecutionContext("tenant", "caller", "environment", "correlation"),
            "conversation");

        Assert.Empty(configuration.Tools);
        Assert.Contains("clarify the requested capability", configuration.Instructions, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class EmptyRegistry : IToolRegistry
    {
        public IReadOnlyList<PluginDescriptor> GetPlugins() => [];
        public IReadOnlyList<ToolDescriptor> GetTools() => [];
        public ToolDescriptor GetRequiredTool(string toolName) => throw new InvalidOperationException("No tool should be resolved.");
    }

    private sealed class UnusedPipeline : IToolExecutionPipeline
    {
        public Task<ToolResult> ExecuteAsync(ToolInvocation invocation, PluginExecutionContext context, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("No tool should be invoked.");
        public Task<ToolResult> ExecuteRawAsync(Guid id, string name, ReadOnlyMemory<byte> arguments, string conversationId,
            PluginExecutionContext context, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("No tool should be invoked.");
    }
}
