using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using XrmAgent.AgentFramework.Agents;
using XrmAgent.AgentFramework.Conversations;
using XrmAgent.AgentFramework.Options;
using XrmAgent.AgentFramework.Tools;
using XrmAgent.Core.Abstractions;

namespace XrmAgent.AgentFramework;

/// <summary>Registers AgentFramework services and validates conversation context limits at startup.</summary>
public static class DependencyInjection
{
    /// <summary>
    /// Registers AgentFramework orchestration and validates its configuration.
    /// </summary>
    /// <remarks>
    /// The composition root supplies <see cref="IAssistantRuntime"/> and
    /// <see cref="ITextTokenCounter"/> for the configured provider/model. Registry, Router, and
    /// Infrastructure provide the remaining Core contracts consumed by scoped orchestration services.
    /// </remarks>
    public static IServiceCollection AddXrmAgentFramework(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = configuration.GetRequiredSection("Agent").Get<ConversationContextOptions>()
            ?? throw new InvalidOperationException("Agent configuration is required.");
        var agentOptions = configuration.GetRequiredSection("Agent").Get<AgentOptions>()
            ?? throw new InvalidOperationException("Agent configuration is required.");
        var providerContextWindowTokens = configuration.GetValue<int?>("AI:ModelContextWindowTokens")
            ?? throw new InvalidOperationException("AI:ModelContextWindowTokens configuration is required.");

        options.Validate(providerContextWindowTokens);
        agentOptions.Validate();
        services.AddSingleton(options);
        services.AddSingleton(agentOptions);
        services.AddSingleton<ConversationContextWindowBuilder>();
        services.AddSingleton<SessionSerializer>();
        services.AddScoped<ToolExecutionBudget>();
        services.AddScoped<ToolArgumentValidator>();
        services.AddScoped<ToolResultSanitizer>();
        services.AddScoped<IToolExecutionPipeline, ToolExecutionPipeline>();
        services.AddScoped<AgentToolAdapter>();
        services.AddScoped<AgentFactory>();
        services.AddScoped<ConversationService>();
        services.AddScoped<XrmAssistantService>();
        services.AddScoped<IAssistantService>(provider => provider.GetRequiredService<XrmAssistantService>());

        return services;
    }
}
