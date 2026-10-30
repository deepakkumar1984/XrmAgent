using Microsoft.Extensions.DependencyInjection;
using XrmAgent.Core.Models;

namespace XrmAgent.Core.Abstractions;

/// <summary>
/// Defines a trusted plugin that contributes metadata and services at application startup.
/// </summary>
/// <remarks>
/// Plugin implementations must not connect to Dataverse or execute business operations from
/// <see cref="RegisterServices"/>; the host calls it before building the service provider.
/// </remarks>
public interface IPlugin
{
    /// <summary>Returns the plugin identity and routing metadata declared by this plugin.</summary>
    PluginDescriptor Describe();

    /// <summary>Registers the plugin's services and tool classes with the host.</summary>
    void RegisterServices(IServiceCollection services);
}
