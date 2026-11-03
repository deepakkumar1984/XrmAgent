using System.Text.Json;
using XrmAgent.Core.Models;
using XrmAgent.Router.Options;

namespace XrmAgent.Router.Tests;

public sealed class ToolCompanionTests
{
    private static readonly PluginExecutionContext Context = new("tenant", "caller", "environment", "correlation");

    [Fact]
    public async Task SelectAsync_IncludesTransitiveLookupCompanionsOnce()
    {
        var catalog = CompanionCatalog();
        var options = new ToolRoutingOptions
        {
            MaxSelectedTools = 3,
            RequiredCompanions = new()
            {
                ["metadata_compare_columns"] = ["metadata_get_columns", "metadata_get_tables"],
                ["metadata_get_columns"] = ["metadata_get_tables"]
            }
        };
        var selection = await Router(catalog, options).SelectAsync("Compare columns", Context, [], CancellationToken.None);

        Assert.Equal(new[] { "metadata_get_tables", "metadata_get_columns", "metadata_compare_columns" }, selection.SelectedToolNames);
        Assert.Contains("Required lookup", selection.Reasons["metadata_get_tables"]);
        Assert.False(selection.UsedFallback);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SelectAsync_ExcludesAParentWhoseCompanionIsDeniedOrMissing(bool missing)
    {
        var original = CompanionCatalog();
        var catalog = missing
            ? new RoutingTestCatalog(original.GetTools().Where(tool => tool.Name != "metadata_get_tables").ToArray())
            : original;
        var authorization = new RoutingTestAuthorization();
        authorization.DeniedTools.Add("metadata_get_tables");
        var selection = await Router(catalog, CompanionOptions(), authorization)
            .SelectAsync("Compare columns", Context, [], CancellationToken.None);

        Assert.DoesNotContain("metadata_compare_columns", selection.SelectedToolNames);
        Assert.DoesNotContain("metadata_get_tables", selection.SelectedToolNames);
        Assert.Contains("metadata_get_columns", selection.SelectedToolNames);
    }

    [Theory]
    [InlineData(2, null)]
    [InlineData(15, 2)]
    public async Task SelectAsync_CompanionsMustFitBothGlobalAndPluginToolCaps(int globalCap, int? pluginCap)
    {
        var options = new ToolRoutingOptions
        {
            MaxSelectedTools = globalCap,
            PerPluginToolCaps = pluginCap is int cap ? new() { ["metadata"] = cap } : new(),
            RequiredCompanions = new() { ["metadata_compare_columns"] = ["metadata_get_columns", "metadata_get_tables"] }
        };
        var selection = await Router(CompanionCatalog(), options).SelectAsync("Compare columns", Context, [], CancellationToken.None);

        Assert.DoesNotContain("metadata_compare_columns", selection.SelectedToolNames);
        Assert.Equal(["metadata_get_columns"], selection.SelectedToolNames);
    }

    [Fact]
    public async Task SelectAsync_RejectsTheEntireParentGroupWhenALookupSchemaExceedsTheBudget()
    {
        var catalog = CompanionCatalog(JsonSerializer.Serialize(new { type = "object", additionalProperties = false, description = new string('x', 4_096) }));
        var options = new ToolRoutingOptions
        {
            MaxSelectedSchemaBytes = 512,
            RequiredCompanions = new() { ["metadata_compare_columns"] = ["metadata_get_tables"] }
        };
        var selection = await Router(catalog, options).SelectAsync("Compare columns", Context, [], CancellationToken.None);

        Assert.Equal(["metadata_get_columns"], selection.SelectedToolNames);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SelectAsync_CrossPluginCompanionsRespectTheMultiPluginPolicy(bool allowMultiple)
    {
        var catalog = new RoutingTestCatalog(
        [
            RoutingTestCatalog.Tool("security_compare_roles", "security", "Compare security roles"),
            RoutingTestCatalog.Tool("metadata_get_tables", "metadata", "List entities")
        ]);
        var options = new ToolRoutingOptions
        {
            AllowMultiplePlugins = allowMultiple,
            RequiredCompanions = new() { ["security_compare_roles"] = ["metadata_get_tables"] }
        };
        var selection = await Router(catalog, options).SelectAsync("Compare roles", Context, [], CancellationToken.None);

        Assert.Equal(allowMultiple, selection.SelectedToolNames.Contains("security_compare_roles"));
        Assert.Contains("metadata_get_tables", selection.SelectedToolNames);
        Assert.Equal(allowMultiple ? 2 : 1, selection.SelectedToolNames.Count);
    }

    [Fact]
    public async Task SelectAsync_FallbackCannotIntroduceAWriteThroughACompanionMapping()
    {
        var catalog = new RoutingTestCatalog(
        [
            RoutingTestCatalog.Tool("metadata_compare_columns", "metadata", "Compare attributes"),
            RoutingTestCatalog.Tool("metadata_update_column", "metadata", "Update an attribute", ToolOperationKind.Write),
            RoutingTestCatalog.Tool("metadata_get_tables", "metadata", "List entities")
        ]);
        var options = new ToolRoutingOptions
        {
            RequiredCompanions = new() { ["metadata_compare_columns"] = ["metadata_update_column"] }
        };
        var selection = await Router(catalog, options).SelectAsync("Hello", Context, [], CancellationToken.None);

        Assert.True(selection.UsedFallback);
        Assert.Equal(["metadata_get_tables"], selection.SelectedToolNames);
    }

    [Fact]
    public async Task SelectAsync_FallbackCapIncludesItsRequiredCompanions()
    {
        var options = new ToolRoutingOptions
        {
            MaxFallbackTools = 2,
            FallbackToolNames = ["metadata_compare_columns", "metadata_get_columns", "metadata_get_tables"],
            RequiredCompanions = new() { ["metadata_compare_columns"] = ["metadata_get_columns", "metadata_get_tables"] }
        };
        var selection = await Router(CompanionCatalog(), options).SelectAsync("Compare", Context, [], CancellationToken.None);

        Assert.True(selection.UsedFallback);
        Assert.DoesNotContain("metadata_compare_columns", selection.SelectedToolNames);
        Assert.Equal(2, selection.SelectedToolNames.Count);
    }

    [Fact]
    public async Task SelectAsync_DoesNotLetAnUnusableHintHideOtherSafeFallbacks()
    {
        var catalog = new RoutingTestCatalog(
        [
            RoutingTestCatalog.Tool("security_compare_roles", "security", "Compare security roles"),
            RoutingTestCatalog.Tool("metadata_get_tables", "metadata", "List entities")
        ]);
        var options = new ToolRoutingOptions
        {
            RequiredCompanions = new() { ["security_compare_roles"] = ["security_missing_lookup"] }
        };

        var selection = await Router(catalog, options).SelectAsync("Hello", Context, [], ["security"], CancellationToken.None);

        Assert.True(selection.UsedFallback);
        Assert.Equal(["metadata_get_tables"], selection.SelectedToolNames);
    }

    private static RoutingTestCatalog CompanionCatalog(string? tableSchema = null) => new(
    [
        RoutingTestCatalog.Tool("metadata_compare_columns", "metadata", "Compare attributes"),
        RoutingTestCatalog.Tool("metadata_get_columns", "metadata", "List attributes"),
        RoutingTestCatalog.Tool("metadata_get_tables", "metadata", "List entities", schema: tableSchema)
    ]);

    private static ToolRoutingOptions CompanionOptions() => new()
    {
        RequiredCompanions = new() { ["metadata_compare_columns"] = ["metadata_get_columns", "metadata_get_tables"] }
    };

    private static ToolRouter Router(RoutingTestCatalog catalog, ToolRoutingOptions options, RoutingTestAuthorization? authorization = null) =>
        new(catalog, authorization ?? new RoutingTestAuthorization(), new PluginScorer(), new ToolSelectionPolicy(), options);
}
