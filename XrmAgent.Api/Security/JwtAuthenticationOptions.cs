namespace XrmAgent.Api.Security;

/// <summary>Contains the authority and audience used to validate bearer tokens.</summary>
public sealed class JwtAuthenticationOptions
{
    /// <summary>Gets the OpenID Connect authority that issues accepted tokens.</summary>
    public string Authority { get; init; } = string.Empty;

    /// <summary>Gets the audience expected in accepted tokens.</summary>
    public string Audience { get; init; } = string.Empty;

    /// <summary>Gets the exact trusted token issuer; defaults to the configured authority when omitted.</summary>
    public string? Issuer { get; init; }

    /// <summary>Loads and validates required authentication configuration during startup.</summary>
    public static JwtAuthenticationOptions FromConfiguration(IConfiguration configuration)
    {
        var options = configuration.GetRequiredSection("Authentication:Jwt").Get<JwtAuthenticationOptions>()
            ?? throw new InvalidOperationException("Authentication:Jwt configuration is required.");

        if (!IsTrustedHttpsUri(options.Authority))
        {
            throw new InvalidOperationException("Authentication:Jwt:Authority must be an HTTPS URI without credentials, query, or fragment.");
        }

        if (string.IsNullOrWhiteSpace(options.Audience) || options.Audience.Length > 512 || options.Audience != options.Audience.Trim())
        {
            throw new InvalidOperationException("Authentication:Jwt:Audience is required.");
        }

        if (options.Issuer is not null && !IsTrustedHttpsUri(options.Issuer))
            throw new InvalidOperationException("Authentication:Jwt:Issuer must be an HTTPS URI without credentials, query, or fragment.");

        return options;
    }

    private static bool IsTrustedHttpsUri(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment);
}
