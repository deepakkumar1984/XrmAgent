using XrmAgent.Api.Contracts;
using XrmAgent.Api.Security;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;

namespace XrmAgent.Api.Endpoints;

/// <summary>Registers structured approval routes; chat text never records approval decisions.</summary>
public static class ApprovalEndpoints
{
    /// <summary>Maps approval discovery and decision routes.</summary>
    public static IEndpointRouteBuilder MapApprovalEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/approvals").RequireAuthorization();
        group.MapGet("/", GetPendingAsync);
        group.MapPost("/{approvalId:guid}/decision", DecideAsync);
        return endpoints;
    }

    private static async Task<IResult> GetPendingAsync(
        string environmentId,
        HttpExecutionContextAccessor contextAccessor,
        IApprovalService approvalService,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(environmentId))
        {
            return ApiResults.Validation(httpContext, "An environment ID is required.");
        }

        contextAccessor.SetAuthorizedEnvironment(environmentId);
        var pendingApprovals = await approvalService.GetPendingAsync(
            contextAccessor.GetRequiredContext(),
            cancellationToken);

        return Results.Ok(pendingApprovals.Select(ToResponse));
    }

    private static async Task<IResult> DecideAsync(
        Guid approvalId,
        string environmentId,
        ApprovalDecisionRequest request,
        HttpExecutionContextAccessor contextAccessor,
        IApprovalService approvalService,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(environmentId))
        {
            return ApiResults.Validation(httpContext, "An environment ID is required.");
        }

        if (request.Decision is not (ApprovalDecision.Approved or ApprovalDecision.Rejected))
        {
            return ApiResults.Validation(httpContext, "Approval decisions must be Approved or Rejected.");
        }

        contextAccessor.SetAuthorizedEnvironment(environmentId);
        var approval = await approvalService.DecideAsync(
            approvalId,
            request.Decision,
            contextAccessor.GetRequiredContext(),
            cancellationToken);

        return Results.Ok(ToResponse(approval));
    }

    private static ApprovalResponse ToResponse(ApprovalRequest approval) =>
        new()
        {
            ApprovalId = approval.ApprovalId,
            Decision = approval.Decision,
            ExpiresAt = approval.ExpiresAt,
            IsConsumed = approval.IsConsumed
        };
}
