using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;

namespace XrmAgent.Infrastructure.Security;

/// <summary>Resolves trusted <c>env:XRM_AGENT_SECRET_*</c> references from process environment variables.</summary>
public sealed class EnvironmentSecretResolver : ISecretResolver
{
    public string GetRequiredSecret(string reference)
    {
        if (!SecretReference.IsValid(reference))
            throw new ArgumentException("The secret reference must use the approved environment-variable format.", nameof(reference));

        var value = Environment.GetEnvironmentVariable(reference[4..]);
        return !string.IsNullOrEmpty(value) ? value : throw new InvalidOperationException("The configured secret is unavailable.");
    }
}
