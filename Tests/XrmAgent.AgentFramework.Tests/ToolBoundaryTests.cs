using System.Reflection;
using System.Text.Json;
using XrmAgent.AgentFramework.Options;
using XrmAgent.AgentFramework.Tools;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Exceptions;
using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Tests;

public sealed class ToolBoundaryTests
{
    [Fact]
    public void RuntimeAndPipelinePorts_AreOwnedByCore()
    {
        Assert.Equal(typeof(ToolDescriptor).Assembly, typeof(IToolExecutionPipeline).Assembly);
        Assert.Equal(typeof(ToolDescriptor).Assembly, typeof(IAssistantRuntime).Assembly);
        Assert.Equal(typeof(ToolDescriptor).Assembly, typeof(IAssistantTool).Assembly);
        Assert.NotEqual(typeof(ToolExecutionPipeline).Assembly, typeof(IToolExecutionPipeline).Assembly);
    }

    [Fact]
    public void ValidateAndCanonicalize_RejectsUnknownPropertiesAndSortsValidProperties()
    {
        var validator = new ToolArgumentValidator(new AgentOptions
        {
            MaxToolArgumentBytes = 1_000
        });
        var descriptor = CreateDescriptor(
            """{"type":"object","properties":{"a":{"type":"integer"},"b":{"type":"string"}},"required":["a"],"additionalProperties":false}""");

        using var validDocument = JsonDocument.Parse("""{"b":"value","a":1}""");
        var canonical = validator.ValidateAndCanonicalize(descriptor, validDocument.RootElement);

        Assert.Equal("""{"a":1,"b":"value"}""", canonical.GetRawText());

        using var invalidDocument = JsonDocument.Parse("""{"a":1,"extra":true}""");
        Assert.Throws<ToolValidationException>(
            () => validator.ValidateAndCanonicalize(descriptor, invalidDocument.RootElement));
    }

    [Fact]
    public void Sanitize_RemovesSensitiveFieldsRecursively()
    {
        var sanitizer = new ToolResultSanitizer(new AgentOptions
        {
            MaxToolResultBytes = 1_000
        });
        using var document = JsonDocument.Parse(
            """{"name":"safe","apiKey":"hidden","nested":{"connectionString":"hidden","value":2}}""");

        var result = sanitizer.Sanitize(new ToolResult(ToolResultStatus.Success, document.RootElement));

        Assert.Equal("""{"name":"safe","nested":{"value":2}}""", result.Data!.Value.GetRawText());
    }

    [Fact]
    public void Sanitize_ReplacesOversizedResultsWithASafeTruncationNotice()
    {
        var sanitizer = new ToolResultSanitizer(new AgentOptions
        {
            MaxToolResultBytes = 10
        });
        using var document = JsonDocument.Parse("""{"value":"this result is too large"}""");

        var result = sanitizer.Sanitize(new ToolResult(ToolResultStatus.Success, document.RootElement));

        Assert.True(result.IsTruncated);
        Assert.Equal(
            "The tool result exceeded the output limit. Use a continuation token or a narrower query.",
            result.Data!.Value.GetProperty("notice").GetString());
    }

    private static ToolDescriptor CreateDescriptor(string schema)
    {
        using var document = JsonDocument.Parse(schema);
        var method = typeof(ToolBoundaryTests).GetMethod(
            nameof(ExampleTool),
            BindingFlags.Static | BindingFlags.NonPublic)!;

        return new ToolDescriptor(
            "test_tool",
            "test_plugin",
            "Test tool",
            document.RootElement,
            typeof(ToolBoundaryTests),
            method,
            ToolOperationKind.Read,
            "Test.Read",
            requiresApproval: false,
            timeoutSeconds: 30);
    }

    private static Task<ToolResult> ExampleTool(int a, string? b, CancellationToken cancellationToken) =>
        Task.FromResult(new ToolResult(ToolResultStatus.Success));
}
