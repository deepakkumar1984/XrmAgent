using System.Text.Json;
using XrmAgent.Core.Models;
using XrmAgent.Router.Options;

namespace XrmAgent.Router.Tests;

public sealed class ToolRouterTests
{
    private static readonly PluginExecutionContext Context = new("tenant", "caller", "environment", "correlation");

    [Theory]
    [InlineData("List roles")]
    [InlineData("Compare those roles")]
    [InlineData("Assign a security role")]
    public async Task SelectAsync_NeverExposesWritesWhileWriteControlsAreIncomplete(string message)
    {
        var selection = await Router().SelectAsync(message, Context, ["security_get_roles"], CancellationToken.None);

        Assert.DoesNotContain("security_assign_role", selection.SelectedToolNames);
    }

    [Theory]
    [InlineData("Assign a role", true)]
    [InlineData("Assign those roles", true)]
    [InlineData("List roles", false)]
    [InlineData("Assign", false)]
    [InlineData("Assign security", false)]
    [InlineData("Delete a role", false)]
    [InlineData("Do not assign the role", false)]
    [InlineData("Don't assign roles", false)]
    [InlineData("Assign roles without changing anything", false)]
    public void WriteIntentRequiresAnExplicitMatchingActionAndSubject(string message, bool expected)
    {
        var tool = new RoutingTestCatalog().GetRequiredTool("security_assign_role");
        Assert.Equal(expected, new PluginScorer().HasExplicitWriteIntent(message, tool));
    }

    [Fact]
    public async Task SelectAsync_RejectsOversizedAndInvalidUntrustedInputsBeforeAuthorization()
    {
        var authorization = new RoutingTestAuthorization();
        var router = Router(authorization: authorization, options: new ToolRoutingOptions
        {
            MaxMessageLength = 10,
            MaxPluginHints = 2,
            MaxPluginHintLength = 8
        });

        await Assert.ThrowsAsync<ArgumentException>(() => router.SelectAsync("12345678901", Context, [], [], CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => router.SelectAsync("roles", Context, [], ["one", "two", "three"], CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => router.SelectAsync("roles", Context, [], ["123456789"], CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => router.SelectAsync("roles", Context, [], [" "], CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => router.SelectAsync("roles", Context, [], [null!], CancellationToken.None));
        Assert.Empty(authorization.Checks);

        var bounded = await router.SelectAsync("1234567890", Context, [], ["12345678", "two"], CancellationToken.None);
        Assert.True(bounded.UsedFallback);
    }

    [Theory]
    [InlineData("List tables", "metadata")]
    [InlineData("Show entities and attributes", "metadata")]
    [InlineData("Inspect columns", "metadata")]
    [InlineData("Compare permissions", "security")]
    [InlineData("List security roles", "security")]
    [InlineData("Show solution components", "solutions")]
    [InlineData("Run a FetchXML query", "fetchxml")]
    public async Task SelectAsync_RoutesRepresentativeDataverseRequests(string message, string expectedPlugin)
    {
        var catalog = new RoutingTestCatalog();
        var selection = await Router(catalog).SelectAsync(message, Context, [], CancellationToken.None);

        Assert.False(selection.UsedFallback);
        Assert.NotEmpty(selection.SelectedToolNames);
        Assert.All(selection.SelectedToolNames, name => Assert.Equal(expectedPlugin, catalog.GetRequiredTool(name).PluginId));
        Assert.Equal(selection.SelectedToolNames.Count, selection.Reasons.Count);
    }

    [Fact]
    public async Task SelectAsync_PrefersTheRequestedActionWithinAMatchedPlugin()
    {
        var router = Router(options: new ToolRoutingOptions { MaxSelectedTools = 1 });

        var read = await router.SelectAsync("List roles", Context, [], CancellationToken.None);
        var compare = await router.SelectAsync("Compare roles", Context, [], CancellationToken.None);

        Assert.Equal(["security_get_roles"], read.SelectedToolNames);
        Assert.Equal(["security_compare_roles"], compare.SelectedToolNames);
    }

    [Fact]
    public async Task SelectAsync_PreservesMultipleRequestedPluginsUnderATightGlobalCap()
    {
        var catalog = new RoutingTestCatalog();
        var selection = await Router(catalog, options: new ToolRoutingOptions { MaxSelectedTools = 2 })
            .SelectAsync("Compare security roles and inspect table columns", Context, [], CancellationToken.None);

        Assert.Equal(2, selection.SelectedToolNames.Count);
        Assert.Equal(new[] { "metadata", "security" },
            selection.SelectedToolNames.Select(name => catalog.GetRequiredTool(name).PluginId).Order());
    }

    [Fact]
    public async Task SelectAsync_EnforcesSinglePluginAndPerPluginCaps()
    {
        var catalog = new RoutingTestCatalog();
        var single = await Router(catalog, options: new ToolRoutingOptions { AllowMultiplePlugins = false })
            .SelectAsync("Compare security roles and inspect table columns", Context, [], CancellationToken.None);
        Assert.Single(single.SelectedToolNames.Select(name => catalog.GetRequiredTool(name).PluginId).Distinct());

        var capped = await Router(catalog, options: new ToolRoutingOptions
        {
            MaxSelectedTools = 7,
            MaxToolsPerPlugin = 2,
            PerPluginToolCaps = new() { ["SECURITY"] = 1 }
        }).SelectAsync("Compare security roles and inspect table columns", Context, [], CancellationToken.None);

        Assert.Single(capped.SelectedToolNames, name => catalog.GetRequiredTool(name).PluginId == "security");
        Assert.InRange(capped.SelectedToolNames.Count(name => catalog.GetRequiredTool(name).PluginId == "metadata"), 1, 2);
    }

    [Fact]
    public async Task SelectAsync_DoesNotLetHintsOrHistoryRestoreRevokedPermissions()
    {
        var catalog = new RoutingTestCatalog();
        var authorization = new RoutingTestAuthorization();
        var router = Router(catalog, authorization);
        var first = await router.SelectAsync("List roles", Context, [], ["security"], CancellationToken.None);
        Assert.Contains("security_get_roles", first.SelectedToolNames);

        foreach (var tool in catalog.GetTools().Where(tool => tool.PluginId == "security"))
        {
            authorization.DeniedTools.Add(tool.Name);
        }

        var secondContext = new PluginExecutionContext("tenant", "other-caller", "other-environment", "next-correlation");
        var second = await router.SelectAsync("Compare those roles", secondContext, first.SelectedToolNames,
            ["SECURITY"], CancellationToken.None);

        Assert.DoesNotContain(second.SelectedToolNames, name => catalog.GetRequiredTool(name).PluginId == "security");
        Assert.DoesNotContain(second.Reasons.Values, reason => reason.Contains("security", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(catalog.GetTools().Count(tool => tool.OperationKind == ToolOperationKind.Read),
            authorization.Checks.Count(check => ReferenceEquals(check.Context, secondContext)));
    }

    [Fact]
    public async Task SelectAsync_UsesHintsWithoutBypassingEnabledToolCategories()
    {
        var tools = new[]
        {
            RoutingTestCatalog.Tool("read_columns", "mixed", "Read attribute definitions", category: "Metadata"),
            RoutingTestCatalog.Tool("read_roles", "mixed", "Read role definitions", category: "Security"),
            RoutingTestCatalog.Tool("uncategorized", "mixed", "Read definitions")
        };
        var catalog = new RoutingTestCatalog(tools,
            [new PluginDescriptor("mixed", "1.0", "Entity and role definitions", ["Metadata", "Security"])]);
        var authorization = new RoutingTestAuthorization();
        var selection = await Router(catalog, authorization, new ToolRoutingOptions { EnabledCategories = ["metadata"] })
            .SelectAsync("Help with this environment", Context, ["read_roles"], ["MIXED"], CancellationToken.None);

        Assert.True(selection.UsedFallback);
        Assert.Equal(["read_columns"], selection.SelectedToolNames);
        Assert.Equal(["read_columns"], authorization.Checks.Select(check => check.ToolName));
    }

    [Fact]
    public async Task SelectAsync_UsesAnExplicitPluginPreferenceForAnOtherwiseAmbiguousRequest()
    {
        var catalog = new RoutingTestCatalog();
        var selection = await Router(catalog).SelectAsync("Help me with this", Context, [], ["METADATA"], CancellationToken.None);

        Assert.True(selection.UsedFallback);
        Assert.All(selection.SelectedToolNames, name => Assert.Equal("metadata", catalog.GetRequiredTool(name).PluginId));
    }

    [Fact]
    public async Task SelectAsync_FollowUpsUseApprovedMetadataInsteadOfToolNamePrefixes()
    {
        var catalog = new RoutingTestCatalog(
        [
            RoutingTestCatalog.Tool("read_roles", "security", "Read role privileges"),
            RoutingTestCatalog.Tool("compare_roles", "security", "Compare role privileges"),
            RoutingTestCatalog.Tool("assign_role", "security", "Assign a role", ToolOperationKind.Write),
            RoutingTestCatalog.Tool("read_entities", "metadata", "Read entities")
        ]);
        var selection = await Router(catalog).SelectAsync("Compare them", Context, ["read_roles", "removed_tool"], CancellationToken.None);

        Assert.False(selection.UsedFallback);
        Assert.Contains("read_roles", selection.SelectedToolNames);
        Assert.Contains("compare_roles", selection.SelectedToolNames);
        Assert.DoesNotContain("assign_role", selection.SelectedToolNames);
        Assert.DoesNotContain("read_entities", selection.SelectedToolNames);
    }

    [Fact]
    public async Task SelectAsync_DoesNotCarryPreviousToolsIntoANewTopic()
    {
        var catalog = new RoutingTestCatalog();
        var selection = await Router(catalog).SelectAsync("List solution components", Context,
            ["security_get_roles"], CancellationToken.None);

        Assert.False(selection.UsedFallback);
        Assert.All(selection.SelectedToolNames, name => Assert.Equal("solutions", catalog.GetRequiredTool(name).PluginId));
    }

    [Theory]
    [InlineData("Hello")]
    [InlineData("Create or delete something")]
    [InlineData("Compare")]
    public async Task SelectAsync_AmbiguousFallbackIsSmallAndNeverEnablesWrites(string message)
    {
        var catalog = new RoutingTestCatalog();
        var selection = await Router(catalog, options: new ToolRoutingOptions { MaxFallbackTools = 2 })
            .SelectAsync(message, Context, [], CancellationToken.None);

        Assert.True(selection.UsedFallback);
        Assert.InRange(selection.SelectedToolNames.Count, 1, 2);
        Assert.All(selection.SelectedToolNames, name =>
        {
            var tool = catalog.GetRequiredTool(name);
            Assert.Equal(ToolOperationKind.Read, tool.OperationKind);
            Assert.False(tool.RequiresApproval);
        });
    }

    [Fact]
    public async Task SelectAsync_ReturnsAnEmptyFallbackWhenNoSafeFunctionIsAvailable()
    {
        var catalog = new RoutingTestCatalog(
        [
            RoutingTestCatalog.Tool("assign_role", "security", "Assign a role", ToolOperationKind.Write),
            RoutingTestCatalog.Tool("read_sensitive_roles", "security", "Read sensitive roles", requiresApproval: true)
        ]);
        var selection = await Router(catalog).SelectAsync("Do it again", Context, ["assign_role"], CancellationToken.None);

        Assert.True(selection.UsedFallback);
        Assert.Empty(selection.SelectedToolNames);
        Assert.Empty(selection.Reasons);
    }

    [Theory]
    [InlineData("Read")]
    [InlineData("Write")]
    [InlineData("Edit")]
    public async Task SelectAsync_GenericVerbsDoNotBecomeSubjectsBecauseTheyAppearInToolNames(string message)
    {
        var catalog = new RoutingTestCatalog(
        [
            RoutingTestCatalog.Tool("read_records", "metadata", "Read entity records"),
            RoutingTestCatalog.Tool("write_records", "metadata", "Write entity records", ToolOperationKind.Write),
            RoutingTestCatalog.Tool("edit_records", "metadata", "Edit entity records", ToolOperationKind.Write)
        ]);
        var selection = await Router(catalog).SelectAsync(message, Context, [], CancellationToken.None);

        Assert.True(selection.UsedFallback);
        Assert.Equal(["read_records"], selection.SelectedToolNames);
    }

    [Fact]
    public async Task SelectAsync_FallbackAllowlistCannotExposeDeniedOrWriteTools()
    {
        var authorization = new RoutingTestAuthorization();
        authorization.DeniedTools.Add("security_get_roles");
        var selection = await Router(authorization: authorization, options: new ToolRoutingOptions
        {
            FallbackToolNames = ["security_get_roles", "security_assign_role", "metadata_get_tables"]
        }).SelectAsync("Hello", Context, [], CancellationToken.None);

        Assert.True(selection.UsedFallback);
        Assert.Equal(["metadata_get_tables"], selection.SelectedToolNames);
    }

    [Fact]
    public async Task SelectAsync_RejectsOversizedSchemasAndMeasuresThePublicDefinitionEnvelope()
    {
        var largeSchema = JsonSerializer.Serialize(new
        {
            type = "object",
            additionalProperties = false,
            properties = new { value = new { type = "string", description = new string('x', 4_096) } }
        });
        var small = RoutingTestCatalog.Tool("metadata_get_tables", "metadata", "List entities");
        var large = RoutingTestCatalog.Tool("metadata_get_large_table", "metadata", "List entity definitions", schema: largeSchema);
        var catalog = new RoutingTestCatalog([large, small]);
        var selection = await Router(catalog, options: new ToolRoutingOptions { MaxSelectedSchemaBytes = 512 })
            .SelectAsync("List tables", Context, [], CancellationToken.None);

        Assert.Equal([small.Name], selection.SelectedToolNames);
        var actualDefinitions = JsonSerializer.SerializeToUtf8Bytes(selection.SelectedToolNames.Select(name =>
        {
            var tool = catalog.GetRequiredTool(name);
            return new { type = "function", function = new { name = tool.Name, description = tool.Description, parameters = tool.ArgumentSchema } };
        }).ToArray());
        Assert.InRange(actualDefinitions.Length, 1, 512);
    }

    [Fact]
    public async Task SelectAsync_IsDeterministicAcrossCatalogOrdering()
    {
        var catalog = new RoutingTestCatalog();
        var reversed = new RoutingTestCatalog(catalog.GetTools().Reverse().ToArray(), catalog.GetPlugins().Reverse().ToArray());
        var first = await Router(catalog).SelectAsync("Compare security roles and table columns", Context, [], CancellationToken.None);
        var second = await Router(reversed).SelectAsync("Compare security roles and table columns", Context, [], CancellationToken.None);

        Assert.Equal(first.SelectedToolNames, second.SelectedToolNames);
        Assert.Equal(first.Reasons.OrderBy(pair => pair.Key), second.Reasons.OrderBy(pair => pair.Key));
    }

    [Fact]
    public async Task SelectAsync_CancellationAndAuthorizationFailureNeverProduceAFallback()
    {
        using var cancellation = new CancellationTokenSource();
        var authorization = new RoutingTestAuthorization { OnCheck = cancellation.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Router(authorization: authorization).SelectAsync("List roles", Context, [], cancellation.Token));
        Assert.Single(authorization.Checks);

        var unavailable = new RoutingTestAuthorization { OnCheck = () => throw new InvalidOperationException("Authorization unavailable") };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Router(authorization: unavailable).SelectAsync("Hello", Context, [], CancellationToken.None));
    }

    private static ToolRouter Router(
        RoutingTestCatalog? catalog = null,
        RoutingTestAuthorization? authorization = null,
        ToolRoutingOptions? options = null) =>
        new(catalog ?? new RoutingTestCatalog(), authorization ?? new RoutingTestAuthorization(),
            new PluginScorer(), new ToolSelectionPolicy(), options ?? new ToolRoutingOptions());
}
