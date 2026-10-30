using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using XrmAgent.AgentFramework.Conversations;
using XrmAgent.AgentFramework.Options;

namespace XrmAgent.AgentFramework;

/// <summary>Registers AgentFramework services and validates conversation context limits at startup.</summary>
public static class DependencyInjection
{
    /// <summary>
    /// Registers the token-bounded conversation context builder.
    /// </summary>
    /// <remarks>
    /// Concrete assistant, provider, and persistence registrations are added by their respective
    /// projects. This extension validates the cross-cutting token budget before requests are served.
    /// </remarks>
    public static IServiceCollection AddXrmAgentFramework(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = configuration.GetRequiredSection("Agent").Get<ConversationContextOptions>()
            ?? throw new InvalidOperationException("Agent configuration is required.");
        var providerContextWindowTokens = configuration.GetValue<int?>("AI:ModelContextWindowTokens")
            ?? throw new InvalidOperationException("AI:ModelContextWindowTokens configuration is required.");

        options.Validate(providerContextWindowTokens);
        services.AddSingleton(options);
        services.AddSingleton<ConversationContextWindowBuilder>();

        return services;
    }
}
