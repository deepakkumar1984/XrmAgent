namespace XrmAgent.Api.Contracts;

/// <summary>Provides a stable, safe error payload without exposing implementation details.</summary>
public sealed class ApiError
{
    /// <summary>Gets or sets the application-defined error code.</summary>
    public string Code { get; init; } = string.Empty;

    /// <summary>Gets or sets the message safe to display to an API caller.</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>Gets or sets the correlation ID for support diagnostics.</summary>
    public string CorrelationId { get; init; } = string.Empty;
}
