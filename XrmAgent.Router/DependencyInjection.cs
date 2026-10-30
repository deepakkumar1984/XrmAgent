using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XrmAgent.Core.Abstractions;
using XrmAgent.Router.Options;

namespace XrmAgent.Router;

/// <summary>Registers scoped routing and shared stateless metadata-selection components.</summary>
public static class DependencyInjection
{
    /// <summary>Registers routing with validated host options, using defaults when the section is absent.</summary>
    public static IServiceCollection AddXrmToolRouting(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var options = configuration.GetSection("ToolRouting").Get<ToolRoutingOptions>() ?? new ToolRoutingOptions();
        options.Validate();
        services.TryAddSingleton(options);
        services.TryAddSingleton<PluginScorer>();
        services.TryAddSingleton<ToolSelectionPolicy>();
        services.TryAddScoped<IToolRouter, ToolRouter>();
        return services;
    }
}
