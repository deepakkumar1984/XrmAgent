namespace XrmAgent.Api.Services;

/// <summary>Indicates that a required concrete service has not yet been registered by composition.</summary>
internal sealed class ApiServiceUnavailableException : Exception
{
    private ApiServiceUnavailableException(string serviceName)
        : base($"The required {serviceName} service is not configured.")
    {
    }

    /// <summary>Creates a clear failure for an API dependency that has no concrete implementation.</summary>
    internal static ApiServiceUnavailableException For<TService>() =>
        new(typeof(TService).Name);
}
