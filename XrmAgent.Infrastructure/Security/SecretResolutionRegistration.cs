using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XrmAgent.Core.Abstractions;

namespace XrmAgent.Infrastructure.Security;

public static class SecretResolutionRegistration
{
    public static IServiceCollection AddXrmSecretResolution(this IServiceCollection services)
    {
        services.TryAddSingleton<ISecretResolver, EnvironmentSecretResolver>();
        return services;
    }
}
