using Microsoft.Extensions.DependencyInjection;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;

namespace XrmAgent.Registry;

/// <summary>A versioned, code-owned approval for a statically referenced plugin.</summary>
public sealed record ApprovedPluginManifest(
    int ManifestVersion, int HostContractVersion, string Id, string Version, string Description,
    string AssemblyName, string EntryPoint, IReadOnlyList<string> Categories, IReadOnlyList<string> Tags);

/// <summary>Builds a catalog from explicitly supplied trusted instances and manifests.</summary>
public sealed class PluginCatalogBuilder
{
    public const int SupportedManifestVersion = 1;
    public const int SupportedHostContractVersion = 1;
    private readonly List<(ApprovedPluginManifest Manifest, IPlugin Plugin, Type[] ToolTypes)> _entries = [];

    public PluginCatalogBuilder Add(ApprovedPluginManifest manifest, IPlugin plugin, params Type[] toolTypes)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(plugin);
        ArgumentNullException.ThrowIfNull(toolTypes);
        manifest = manifest with { Categories = manifest.Categories?.ToArray()!, Tags = manifest.Tags?.ToArray()! };
        _entries.Add((manifest, plugin, toolTypes.ToArray()));
        return this;
    }

    public ToolRegistry BuildAndRegister(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(service => service.ServiceType == typeof(IToolRegistry) || service.ServiceType == typeof(IToolInvoker)))
            throw new InvalidOperationException("A tool catalog or invoker is already registered.");
        var plugins = new List<PluginDescriptor>();
        var tools = new List<ToolDescriptor>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenTypes = new HashSet<Type>();
        foreach (var (manifest, plugin, types) in _entries)
        {
            ValidateManifest(manifest, plugin);
            if (!ids.Add(manifest.Id)) throw new InvalidOperationException("Duplicate plugin ID (case-insensitive).");
            var descriptor = plugin.Describe() ?? throw new InvalidOperationException("Plugin description is required.");
            if (descriptor.Id != manifest.Id || descriptor.Version != manifest.Version || descriptor.Description != manifest.Description ||
                !descriptor.Categories.SequenceEqual(manifest.Categories, StringComparer.Ordinal) ||
                !descriptor.Tags.SequenceEqual(manifest.Tags, StringComparer.Ordinal))
                throw new InvalidOperationException("Plugin description does not match its approved manifest.");
            plugins.Add(descriptor);
            foreach (var type in types)
            {
                if (type is null || !seenTypes.Add(type)) throw new InvalidOperationException("Duplicate or missing tool type.");
                if (type.Assembly != plugin.GetType().Assembly) throw new InvalidOperationException("Tool type must belong to its approved plugin assembly.");
                foreach (var tool in ToolDiscoveryService.Discover(descriptor, type))
                {
                    if (!names.Add(tool.Name)) throw new InvalidOperationException("Duplicate tool name (case-insensitive).");
                    tools.Add(tool);
                }
            }
        }

        // Validate all metadata before allowing trusted plugin registration to mutate the collection.
        foreach (var (_, plugin, _) in _entries) plugin.RegisterServices(services);
        foreach (var type in seenTypes)
        {
            var registrations = services.Where(s => s.ServiceType == type).ToArray();
            if (registrations.Length != 1 || registrations[0].Lifetime != ServiceLifetime.Scoped)
                throw new InvalidOperationException($"Tool type {type.Name} must have exactly one scoped registration.");
        }
        var registry = new ToolRegistry(plugins, tools);
        services.AddSingleton<IToolRegistry>(registry);
        services.AddScoped<IToolInvoker, ReflectionToolInvoker>();
        return registry;
    }

    private static void ValidateManifest(ApprovedPluginManifest m, IPlugin plugin)
    {
        if (m.ManifestVersion != SupportedManifestVersion || m.HostContractVersion != SupportedHostContractVersion ||
            string.IsNullOrWhiteSpace(m.Id) || string.IsNullOrWhiteSpace(m.Version) ||
            !Version.TryParse(m.Version, out _) || string.IsNullOrWhiteSpace(m.Description) ||
            m.AssemblyName != plugin.GetType().Assembly.GetName().Name || m.EntryPoint != plugin.GetType().FullName ||
            m.Categories is null || m.Tags is null || m.Categories.Count == 0 ||
            m.Categories.Any(string.IsNullOrWhiteSpace) || m.Tags.Any(string.IsNullOrWhiteSpace) ||
            m.Categories.Distinct(StringComparer.OrdinalIgnoreCase).Count() != m.Categories.Count ||
            m.Tags.Distinct(StringComparer.OrdinalIgnoreCase).Count() != m.Tags.Count ||
            !plugin.GetType().IsPublic || plugin.GetType().IsAbstract || plugin.GetType().ContainsGenericParameters)
            throw new InvalidOperationException("Invalid or incompatible approved plugin manifest.");
    }
}
