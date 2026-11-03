using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;
using XrmAgent.Router.Options;

namespace XrmAgent.Router.Tests;

public sealed class RoutingRegistrationTests
{
    [Theory]
    [InlineData("ToolRouting:MaxSelectedTools", "0")]
    [InlineData("ToolRouting:MaxMessageLength", "0")]
    [InlineData("ToolRouting:MaxPluginHints", "0")]
    [InlineData("ToolRouting:MaxPluginHintLength", "0")]
    [InlineData("ToolRouting:MaxSelectedSchemaBytes", "0")]
    [InlineData("ToolRouting:MaxFallbackTools", "-1")]
    [InlineData("ToolRouting:MinimumConfidence", "NaN")]
    [InlineData("ToolRouting:MinimumConfidence", "1.1")]
    [InlineData("ToolRouting:PerPluginToolCaps:security", "0")]
    public void AddXrmToolRouting_RejectsInvalidHostConfiguration(string key, string value)
    {
        var configuration = Configuration(new() { [key] = value });
        Assert.ThrowsAny<ArgumentException>(() => new ServiceCollection().AddXrmToolRouting(configuration));
    }

    [Fact]
    public void AddXrmToolRouting_RejectsCyclicCompanionConfiguration()
    {
        var configuration = Configuration(new()
        {
            ["ToolRouting:RequiredCompanions:first:0"] = "second",
            ["ToolRouting:RequiredCompanions:second:0"] = "first"
        });

        var exception = Assert.Throws<ArgumentException>(() => new ServiceCollection().AddXrmToolRouting(configuration));
        Assert.Contains("cycles", exception.Message);
    }

    [Fact]
    public async Task AddXrmToolRouting_BindsOptionsAndKeepsAuthorizationWithinItsScope()
    {
        var configuration = Configuration(new()
        {
            ["ToolRouting:MaxSelectedTools"] = "2",
            ["ToolRouting:MaxSelectedSchemaBytes"] = "4096",
            ["ToolRouting:MinimumConfidence"] = "0.7",
            ["ToolRouting:EnabledCategories:0"] = "Security",
            ["ToolRouting:PerPluginToolCaps:security"] = "1"
        });
        var services = new ServiceCollection();
        services.AddSingleton<IToolRegistry>(new RoutingTestCatalog());
        services.AddScoped<IToolAuthorizationService>(_ => new RoutingTestAuthorization());
        services.AddXrmToolRouting(configuration);
        services.AddXrmToolRouting(configuration);
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var deniedScope = provider.CreateScope();
        using var allowedScope = provider.CreateScope();
        var deniedAuthorization = (RoutingTestAuthorization)deniedScope.ServiceProvider.GetRequiredService<IToolAuthorizationService>();
        foreach (var tool in provider.GetRequiredService<IToolRegistry>().GetTools().Where(tool => tool.PluginId == "security"))
        {
            deniedAuthorization.DeniedTools.Add(tool.Name);
        }

        var denied = await deniedScope.ServiceProvider.GetRequiredService<IToolRouter>()
            .SelectAsync("List roles", new PluginExecutionContext("tenant", "denied-caller", "environment", "denied-correlation"),
                [], ["security"], CancellationToken.None);
        var allowed = await allowedScope.ServiceProvider.GetRequiredService<IToolRouter>()
            .SelectAsync("List roles", new PluginExecutionContext("tenant", "allowed-caller", "environment", "allowed-correlation"),
                [], ["security"], CancellationToken.None);

        Assert.True(denied.UsedFallback);
        Assert.Empty(denied.SelectedToolNames);
        Assert.Equal(["security_get_roles"], allowed.SelectedToolNames);
        Assert.All(deniedAuthorization.Checks, check => Assert.Equal("denied-caller", check.Context.CallerId));
        var options = provider.GetRequiredService<ToolRoutingOptions>();
        Assert.Equal(4096, options.MaxSelectedSchemaBytes);
        Assert.Equal(0.7, options.MinimumConfidence);
        Assert.Single(allowedScope.ServiceProvider.GetServices<IToolRouter>());
    }

    [Fact]
    public void AddXrmToolRouting_UsesDefaultsWhenTheSectionIsAbsent()
    {
        var services = new ServiceCollection().AddXrmToolRouting(Configuration(new()));
        var options = Assert.IsType<ToolRoutingOptions>(Assert.Single(services, item => item.ServiceType == typeof(ToolRoutingOptions)).ImplementationInstance);

        Assert.Equal(15, options.MaxSelectedTools);
        Assert.Equal(3, options.MaxFallbackTools);
        Assert.True(options.AllowMultiplePlugins);
    }

    [Fact]
    public async Task ConfigurationCannotEnableWritesBeforeControlledWriteSupportExists()
    {
        var configuration = Configuration(new()
        {
            ["Agent:EnableWriteTools"] = "true",
            ["ToolRouting:EnableWriteTools"] = "true"
        });
        var services = new ServiceCollection();
        services.AddSingleton<IToolRegistry>(new RoutingTestCatalog());
        services.AddScoped<IToolAuthorizationService>(_ => new RoutingTestAuthorization());
        services.AddXrmToolRouting(configuration);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var selection = await scope.ServiceProvider.GetRequiredService<IToolRouter>()
            .SelectAsync("Assign a security role", new PluginExecutionContext("tenant", "caller", "environment", "correlation"),
                [], ["security"], CancellationToken.None);

        Assert.DoesNotContain("security_assign_role", selection.SelectedToolNames);
    }

    private static IConfiguration Configuration(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();
}
