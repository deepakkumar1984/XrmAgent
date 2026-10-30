using XrmAgent.Api.Contracts;
using XrmAgent.Api.Security;
using XrmAgent.Core.Abstractions;

namespace XrmAgent.Api.Endpoints;

/// <summary>Registers caller-filtered tool metadata and schema routes.</summary>
public static class ToolEndpoints
{
    /// <summary>Maps discovery routes. Direct tool execution remains intentionally disabled.</summary>
    public static IEndpointRouteBuilder MapToolEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/tools").RequireAuthorization();
        group.MapGet("/", ListAsync);
        group.MapGet("/{name}/schema", GetSchemaAsync);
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
        var visibleTools = new List<ToolResponse>();
        foreach (var tool in registry.GetTools())
        {
            if (await authorizationService.IsAuthorizedAsync(tool, context, cancellationToken))
            {
                visibleTools.Add(new ToolResponse
                {
                    Name = tool.Name,
                    PluginId = tool.PluginId,
                    Description = tool.Description
                });
            }
        }

        return Results.Ok(visibleTools);
    }

    private static async Task<IResult> GetSchemaAsync(
        string name,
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
        var tool = registry.GetTools().SingleOrDefault(candidate => candidate.Name == name);
        if (tool is null ||
            !await authorizationService.IsAuthorizedAsync(tool, contextAccessor.GetRequiredContext(), cancellationToken))
        {
            return ApiResults.NotFound(httpContext, "The tool was not found.");
        }

        return Results.Ok(new ToolSchemaResponse
        {
            Name = tool.Name,
            Description = tool.Description,
            ArgumentSchema = tool.ArgumentSchema
        });
    }
}
