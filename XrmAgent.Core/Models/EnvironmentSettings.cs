namespace XrmAgent.Core.Models;

/// <summary>Persistable, non-secret environment settings. Credentials are references, never values.</summary>
public sealed class EnvironmentSettings
{
    private string? _modelEndpoint;
    private string? _dataverseEndpoint;
    private string? _modelCredentialReference;
    private string? _dataverseCredentialReference;

    public string EnvironmentId { get; init; } = string.Empty;
    public string? Model { get; init; }
    public string? ModelEndpoint { get => _modelEndpoint; init => _modelEndpoint = ValidateEndpoint(value); }
    public string? ModelCredentialReference { get => _modelCredentialReference; init => _modelCredentialReference = ValidateReference(value); }
    public string? DataverseEndpoint { get => _dataverseEndpoint; init => _dataverseEndpoint = ValidateEndpoint(value); }
    public string? DataverseCredentialReference { get => _dataverseCredentialReference; init => _dataverseCredentialReference = ValidateReference(value); }

    private static string? ValidateReference(string? value) => value is null || SecretReference.IsValid(value)
        ? value : throw new ArgumentException("The credential must be a supported external secret reference.");

    private static string? ValidateEndpoint(string? value)
    {
        if (value is null) return null;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new ArgumentException("Endpoints must be HTTPS URLs without credentials, query, or fragment.");
        return value;
    }
}
