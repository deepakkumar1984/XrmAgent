namespace XrmAgent.Core.Abstractions;

/// <summary>Resolves trusted host-configured secret references without persisting their values.</summary>
public interface ISecretResolver
{
    string GetRequiredSecret(string reference);
}
