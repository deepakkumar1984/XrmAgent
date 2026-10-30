using System.Reflection;
using System.Text.Json;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;

namespace XrmAgent.Router.Tests;

internal sealed class RoutingTestCatalog : IToolRegistry
{
    private readonly IReadOnlyList<PluginDescriptor> _plugins;
    private readonly IReadOnlyList<ToolDescriptor> _tools;

    internal RoutingTestCatalog(IReadOnlyList<ToolDescriptor>? tools = null, IReadOnlyList<PluginDescriptor>? plugins = null)
    {
        _plugins = plugins ??
        [
            new("security", "1.0", "Read and compare security roles and privileges", ["Security"], ["role", "privilege"]),
            new("metadata", "1.0", "Inspect entity definitions, attributes, and relationships", ["Metadata"], ["table", "column"]),
            new("solutions", "1.0", "Inspect and import solution components", ["Solutions"], ["solution", "component"]),
            new("fetchxml", "1.0", "Execute FetchXML record queries", ["FetchXml"], ["fetchxml"])
        ];
        _tools = tools ??
        [
            Tool("security_get_roles", "security", "List security roles and their privileges"),
            Tool("security_compare_roles", "security", "Compare role privileges"),
            Tool("security_assign_role", "security", "Assign a security role to a user", ToolOperationKind.Write, requiresApproval: true),
            Tool("security_sensitive_roles", "security", "Read sensitive roles", requiresApproval: true),
            Tool("metadata_get_tables", "metadata", "List entity definitions"),
            Tool("metadata_get_columns", "metadata", "List attributes for an entity"),
            Tool("metadata_update_column", "metadata", "Update an attribute definition", ToolOperationKind.Write),
            Tool("solutions_get_components", "solutions", "List solution components"),
            Tool("solutions_import", "solutions", "Import a solution", ToolOperationKind.Write, requiresApproval: true),
            Tool("fetchxml_query", "fetchxml", "Execute a FetchXML record query")
        ];
    }

    public IReadOnlyList<PluginDescriptor> GetPlugins() => _plugins;

    public IReadOnlyList<ToolDescriptor> GetTools() => _tools;

    public ToolDescriptor GetRequiredTool(string toolName) => _tools.Single(tool => tool.Name == toolName);

    internal static ToolDescriptor Tool(
        string name,
        string pluginId,
        string description,
        ToolOperationKind operationKind = ToolOperationKind.Read,
        bool requiresApproval = false,
        string? category = null,
        string? schema = null)
    {
        using var document = JsonDocument.Parse(schema ?? """{"type":"object","properties":{},"additionalProperties":false}""");
        var method = typeof(RoutingTestCatalog).GetMethod(nameof(NeverExecute), BindingFlags.NonPublic | BindingFlags.Static)!;
        return new ToolDescriptor(name, pluginId, description, document.RootElement,
            typeof(RoutingTestCatalog), method, operationKind, "Test.Policy", requiresApproval, 30, category);
    }

    private static Task<ToolResult> NeverExecute(CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Routing must never execute a plugin function.");
}

internal sealed class RoutingTestAuthorization : IToolAuthorizationService
{
    internal HashSet<string> DeniedTools { get; } = new(StringComparer.Ordinal);
    internal List<(string ToolName, PluginExecutionContext Context)> Checks { get; } = [];
    internal Action? OnCheck { get; init; }

    public Task<bool> IsAuthorizedAsync(ToolDescriptor tool, PluginExecutionContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Checks.Add((tool.Name, context));
        OnCheck?.Invoke();
        return Task.FromResult(!DeniedTools.Contains(tool.Name));
    }

    public Task AuthorizeAsync(ToolDescriptor tool, PluginExecutionContext context, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Execution authorization belongs to the guarded pipeline, not routing.");
}
