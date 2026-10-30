namespace XrmAgent.Core.Models;

/// <summary>
/// Holds the server-derived identity and environment boundary for a plugin execution.
/// </summary>
/// <remarks>
/// The explicit name avoids a collision with <see cref="System.Threading.ExecutionContext"/>.
/// None of these values may be taken from model-generated tool arguments.
/// </remarks>
public sealed class PluginExecutionContext
{
    /// <summary>Creates a trusted execution boundary and snapshots the effective policies.</summary>
    public PluginExecutionContext(
        string tenantId,
        string callerId,
        string environmentId,
        string correlationId,
        IEnumerable<string>? effectivePolicies = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentException.ThrowIfNullOrWhiteSpace(callerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(environmentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);

        TenantId = tenantId;
        CallerId = callerId;
        EnvironmentId = environmentId;
        CorrelationId = correlationId;
        EffectivePolicies = Array.AsReadOnly((effectivePolicies ?? Array.Empty<string>()).ToArray());
    }

    /// <summary>Gets the authenticated tenant boundary.</summary>
    public string TenantId { get; }

    /// <summary>Gets the authenticated caller identifier.</summary>
    public string CallerId { get; }

    /// <summary>Gets the server-authorized Dataverse environment identifier.</summary>
    public string EnvironmentId { get; }

    /// <summary>Gets the request correlation identifier used for safe diagnostics and auditing.</summary>
    public string CorrelationId { get; }

    /// <summary>Gets the policies effective for the caller in this environment.</summary>
    public IReadOnlyList<string> EffectivePolicies { get; }
}
