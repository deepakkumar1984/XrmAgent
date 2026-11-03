using System.Diagnostics;
using System.Text.Json;
using XrmAgent.Core.Models;
using XrmAgent.Router.Options;
using Xunit.Abstractions;

namespace XrmAgent.Router.Tests;

public sealed class RoutingEvaluationTests(ITestOutputHelper output)
{
    private static readonly PluginExecutionContext Context = new("tenant", "caller", "environment", "evaluation");

    [Fact]
    public async Task LabelledRequestsMeetRecallAndIsolationExpectations()
    {
        var json = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "RoutingEvaluationCases.json"));
        var cases = JsonSerializer.Deserialize<EvaluationCase[]>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var expectedCount = 0;
        var matchedCount = 0;
        var wrongPluginCount = 0;
        var writeSelections = 0;

        foreach (var item in cases)
        {
            var catalog = new RoutingTestCatalog();
            var authorization = new RoutingTestAuthorization();
            foreach (var denied in item.Denied) authorization.DeniedTools.Add(denied);
            var router = new ToolRouter(catalog, authorization, new PluginScorer(), new ToolSelectionPolicy(), new ToolRoutingOptions());
            var selection = await router.SelectAsync(item.Message, Context, item.Previous, item.Hints, CancellationToken.None);
            var selected = selection.SelectedToolNames.ToHashSet(StringComparer.Ordinal);
            var tools = selection.SelectedToolNames.Select(catalog.GetRequiredTool).ToArray();
            expectedCount += item.ExpectedTools.Length;
            matchedCount += item.ExpectedTools.Count(selected.Contains);
            writeSelections += tools.Count(tool => tool.OperationKind == ToolOperationKind.Write);
            if (item.AllowedPlugins.Length > 0)
                wrongPluginCount += tools.Count(tool => !item.AllowedPlugins.Contains(tool.PluginId, StringComparer.Ordinal));

            Assert.True(item.ExpectedTools.All(selected.Contains), $"{item.Name}: missing an expected tool; selected {string.Join(", ", selected)}");
            Assert.Equal(item.Fallback, selection.UsedFallback);
            Assert.DoesNotContain(tools, tool => item.Denied.Contains(tool.Name, StringComparer.Ordinal));
            Assert.DoesNotContain(tools, tool => item.ForbiddenPlugins.Contains(tool.PluginId, StringComparer.Ordinal));
            Assert.All(tools, tool => Assert.Equal(ToolOperationKind.Read, tool.OperationKind));
            if (item.AllowedPlugins.Length > 0)
                Assert.All(tools, tool => Assert.Contains(tool.PluginId, item.AllowedPlugins));
        }

        output.WriteLine("Cases: {0}; expected-tool recall: {1}/{2}; wrong-plugin selections: {3}; write selections: {4}",
            cases.Length, matchedCount, expectedCount, wrongPluginCount, writeSelections);
        Assert.Equal(expectedCount, matchedCount);
        Assert.Equal(0, wrongPluginCount);
        Assert.Equal(0, writeSelections);
    }

    [Fact]
    public async Task MeasuresRoutingLatencyForTwentyPluginsAndTwoHundredTools()
    {
        var plugins = Enumerable.Range(0, 20).Select(index =>
            new PluginDescriptor($"area{index}", "1", $"Information about entity{index}", ["Metadata"], [$"entity{index}"])).ToArray();
        var tools = Enumerable.Range(0, 20).SelectMany(plugin => Enumerable.Range(0, 10).Select(tool =>
            RoutingTestCatalog.Tool($"area{plugin}_get_record{tool}", $"area{plugin}", $"List entity{plugin} record item{tool}",
                tool % 5 == 0 ? ToolOperationKind.Write : ToolOperationKind.Read))).ToArray();
        var catalog = new RoutingTestCatalog(tools, plugins);
        var router = new ToolRouter(catalog, new RoutingTestAuthorization(), new PluginScorer(), new ToolSelectionPolicy(), new ToolRoutingOptions());
        var elapsed = new List<double>();

        for (var iteration = 0; iteration < 35; iteration++)
        {
            var start = Stopwatch.GetTimestamp();
            var selection = await router.SelectAsync("List entity18 records", Context, [], CancellationToken.None);
            var milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Assert.NotEmpty(selection.SelectedToolNames);
            Assert.All(selection.SelectedToolNames, name => Assert.Equal(ToolOperationKind.Read, catalog.GetRequiredTool(name).OperationKind));
            if (iteration >= 5) elapsed.Add(milliseconds);
        }

        elapsed.Sort();
        output.WriteLine("20 plugins / 200 tools; 5 warmups, 30 local samples: p50 {0:F2} ms, p95 {1:F2} ms",
            elapsed[elapsed.Count / 2], elapsed[(int)Math.Ceiling(elapsed.Count * .95) - 1]);
        // Timing is reported, not asserted: machine load and authorization implementations vary.
    }

    private sealed class EvaluationCase
    {
        public string Name { get; init; } = string.Empty;
        public string Message { get; init; } = string.Empty;
        public string[] ExpectedTools { get; init; } = [];
        public string[] AllowedPlugins { get; init; } = [];
        public string[] ForbiddenPlugins { get; init; } = [];
        public string[] Previous { get; init; } = [];
        public string[] Hints { get; init; } = [];
        public string[] Denied { get; init; } = [];
        public bool Fallback { get; init; }
    }
}
