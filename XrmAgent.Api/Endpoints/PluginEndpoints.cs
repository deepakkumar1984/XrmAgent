using XrmAgent.Api.Contracts;
using XrmAgent.Api.Security;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;

namespace XrmAgent.Api.Endpoints;

/// <summary>Registers caller-filtered plugin discovery routes.</summary>
public static class PluginEndpoints
{
    /// <summary>Maps routes that expose only plugins containing visible tools.</summary>
    public static IEndpointRouteBuilder MapPluginEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/plugins").RequireAuthorization();
        group.MapGet("/", ListAsync);
        group.MapGet("/{pluginId}", GetAsync);
        return endpoints;
    }

    private static async Task<IResult> ListAsync(
        string environmentId,
        HttpExecutionContextAccessor contextAccessor,
        IToolRegistry registry,
        IToolAuthorizationService authorizationService,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(environmentId))
        {
            return ApiResults.Validation(httpContext, "An environment ID is required.");
        }

        contextAccessor.SetAuthorizedEnvironment(environmentId);
        var context = contextAccessor.GetRequiredContext();
        var tools = await GetVisibleToolsAsync(registry, authorizationService, context, cancellationToken);
        var visibleToolNames = tools.GroupBy(tool => tool.PluginId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<string>)group.Select(tool => tool.Name).ToArray());

        return Results.Ok(registry.GetPlugins()
            .Where(plugin => visibleToolNames.ContainsKey(plugin.Id))
            .Select(plugin => ToResponse(plugin, visibleToolNames[plugin.Id])));
    }

    private static async Task<IResult> GetAsync(
        string pluginId,
        string environmentId,
        HttpExecutionContextAccessor contextAccessor,
        IToolRegistry registry,
        IToolAuthorizationService authorizationService,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(environmentId))
        {
            return ApiResults.Validation(httpContext, "An environment ID is required.");
        }

        contextAccessor.SetAuthorizedEnvironment(environmentId);
        var plugin = registry.GetPlugins().SingleOrDefault(candidate => candidate.Id == pluginId);
        if (plugin is null)
        {
            return ApiResults.NotFound(httpContext, "The plugin was not found.");
        }

        var context = contextAccessor.GetRequiredContext();
        var toolNames = new List<string>();
        foreach (var tool in registry.GetTools().Where(tool => tool.PluginId == plugin.Id))
        {
            if (await authorizationService.IsAuthorizedAsync(tool, context, cancellationToken))
            {
                toolNames.Add(tool.Name);
            }
        }

        return toolNames.Count == 0
            ? ApiResults.NotFound(httpContext, "The plugin was not found.")
            : Results.Ok(ToResponse(plugin, toolNames));
    }

    private static async Task<IReadOnlyList<ToolDescriptor>> GetVisibleToolsAsync(
        IToolRegistry registry,
        IToolAuthorizationService authorizationService,
        PluginExecutionContext context,
        CancellationToken cancellationToken)
    {
        var visibleTools = new List<ToolDescriptor>();
        foreach (var tool in registry.GetTools())
        {
            if (await authorizationService.IsAuthorizedAsync(tool, context, cancellationToken))
            {
                visibleTools.Add(tool);
            }
        }

        return visibleTools;
    }

    private static PluginResponse ToResponse(PluginDescriptor plugin, IReadOnlyList<string> toolNames) =>
        new()
        {
            Id = plugin.Id,
            Version = plugin.Version,
            Description = plugin.Description,
            ToolNames = toolNames
        };
}
