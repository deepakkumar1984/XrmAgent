using System.Security.Claims;
using XrmAgent.Api.Middleware;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;

namespace XrmAgent.Api.Security;

/// <summary>
/// Converts authenticated HTTP claims and an authorized environment choice into Core context.
/// </summary>
public sealed class HttpExecutionContextAccessor : IExecutionContextAccessor
{
    private const string AuthorizedEnvironmentKey = "XrmAgent.Api.AuthorizedEnvironment";
    private readonly IHttpContextAccessor _httpContextAccessor;

    /// <summary>Creates an accessor for the current HTTP request.</summary>
    public HttpExecutionContextAccessor(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    /// <summary>
    /// Validates a requested environment against the authenticated caller's environment claims.
    /// </summary>
    public void SetAuthorizedEnvironment(string environmentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(environmentId);

        var httpContext = GetRequiredHttpContext();
        var allowedEnvironments = httpContext.User.FindAll("xrm_environment")
            .Select(claim => claim.Value);

        if (!allowedEnvironments.Contains(environmentId, StringComparer.Ordinal))
        {
            throw new UnauthorizedAccessException("The caller is not authorized for the requested environment.");
        }

        httpContext.Items[AuthorizedEnvironmentKey] = environmentId;
    }

    /// <summary>Builds Core context only after identity claims and environment access are validated.</summary>
    public PluginExecutionContext GetRequiredContext()
    {
        var httpContext = GetRequiredHttpContext();
        var tenantId = GetRequiredClaim(httpContext.User, "tid");
        var callerId = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? httpContext.User.FindFirstValue("sub")
            ?? throw new UnauthorizedAccessException("The token does not contain a caller identifier.");
        var environmentId = httpContext.Items[AuthorizedEnvironmentKey] as string
            ?? throw new InvalidOperationException("An authorized environment must be selected before creating context.");
        var correlationId = CorrelationMiddleware.GetCorrelationId(httpContext);
        var policies = httpContext.User.FindAll("xrm_policy").Select(claim => claim.Value);

        return new PluginExecutionContext(tenantId, callerId, environmentId, correlationId, policies);
    }

    private HttpContext GetRequiredHttpContext() =>
        _httpContextAccessor.HttpContext
        ?? throw new InvalidOperationException("No HTTP request is active.");

    private static string GetRequiredClaim(ClaimsPrincipal principal, string claimType) =>
        principal.FindFirstValue(claimType)
        ?? throw new UnauthorizedAccessException($"The token does not contain the required '{claimType}' claim.");
}
