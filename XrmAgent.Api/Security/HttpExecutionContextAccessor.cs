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
        if (environmentId.Length > 256 || environmentId.Contains('|'))
            throw new UnauthorizedAccessException("The requested environment is invalid.");

        var httpContext = GetRequiredHttpContext();
        EnsureAuthenticatedIdentity(httpContext.User);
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
        EnsureAuthenticatedIdentity(httpContext.User);
        var tenantId = GetRequiredClaim(httpContext.User, "tid");
        var callerId = GetRequiredClaim(httpContext.User, "sub");
        var environmentId = httpContext.Items[AuthorizedEnvironmentKey] as string
            ?? throw new InvalidOperationException("An authorized environment must be selected before creating context.");
        var correlationId = CorrelationMiddleware.GetCorrelationId(httpContext);
        // Policy claims are scoped to one environment: "<environment-id>|<policy>".
        // Unscoped or malformed claims grant nothing.
        var policyPrefix = environmentId + "|";
        var policies = httpContext.User.FindAll("xrm_policy").Select(claim => claim.Value)
            .Where(value => value.StartsWith(policyPrefix, StringComparison.Ordinal))
            .Select(value => value[policyPrefix.Length..])
            .Where(IsValidPolicy)
            .Distinct(StringComparer.Ordinal);

        return new PluginExecutionContext(tenantId, callerId, environmentId, correlationId, policies);
    }

    private HttpContext GetRequiredHttpContext() =>
        _httpContextAccessor.HttpContext
        ?? throw new InvalidOperationException("No HTTP request is active.");

    private static void EnsureAuthenticatedIdentity(ClaimsPrincipal principal)
    {
        if (principal.Identity?.IsAuthenticated != true) throw new UnauthorizedAccessException("The caller is not authenticated.");
        _ = GetRequiredClaim(principal, "tid");
        _ = GetRequiredClaim(principal, "sub");
    }

    private static string GetRequiredClaim(ClaimsPrincipal principal, string claimType)
    {
        var values = principal.FindAll(claimType).Select(claim => claim.Value).ToArray();
        if (values.Length != 1 || string.IsNullOrWhiteSpace(values[0]) || values[0].Length > 256 || values[0] != values[0].Trim())
            throw new UnauthorizedAccessException($"The token does not contain a valid '{claimType}' claim.");
        return values[0];
    }

    private static bool IsValidPolicy(string value) => value.Length is > 0 and <= 128 &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-' or ':');
}
