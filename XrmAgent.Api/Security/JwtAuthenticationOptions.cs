namespace XrmAgent.Api.Security;

/// <summary>Contains the authority and audience used to validate bearer tokens.</summary>
public sealed class JwtAuthenticationOptions
{
    /// <summary>Gets the OpenID Connect authority that issues accepted tokens.</summary>
    public string Authority { get; init; } = string.Empty;

    /// <summary>Gets the audience expected in accepted tokens.</summary>
    public string Audience { get; init; } = string.Empty;

    /// <summary>Loads and validates required authentication configuration during startup.</summary>
    public static JwtAuthenticationOptions FromConfiguration(IConfiguration configuration)
    {
        var options = configuration.GetRequiredSection("Authentication:Jwt").Get<JwtAuthenticationOptions>()
            ?? throw new InvalidOperationException("Authentication:Jwt configuration is required.");

        if (!Uri.TryCreate(options.Authority, UriKind.Absolute, out _))
        {
            throw new InvalidOperationException("Authentication:Jwt:Authority must be an absolute URI.");
        }

        if (string.IsNullOrWhiteSpace(options.Audience))
        {
            throw new InvalidOperationException("Authentication:Jwt:Audience is required.");
        }

        return options;
    }
}
